using System.Buffers;
using System.Text.Json;
using Dapper;
using MQTTnet;
using MQTTnet.Protocol;
using Npgsql;

namespace Pmhs.Api.Telematik;

public sealed class TetapanMqtt
{
    /// <summary>Broker host. Empty = MQTT ingestion off.</summary>
    public string? Hos { get; set; }
    public int Port { get; set; } = 1883;
    public bool Tls { get; set; }
    public string? NamaPengguna { get; set; }
    public string? KataLaluan { get; set; }
    /// <summary>MQTT client id. "{hos}" is replaced by the machine (pod) name: with several ingestion pods each needs its
    /// own id, or the broker disconnects one when the next connects.</summary>
    public string IdKlien { get; set; } = "pmhs-api";

    public string IdKlienSebenar => IdKlien.Replace("{hos}", Environment.MachineName, StringComparison.Ordinal);
    /// <summary>
    /// pmhs/telematik/{provider code}/{registration no}. With several API instances use an MQTT 5 shared subscription,
    /// e.g. "$share/pmhs-api/pmhs/telematik/+/+", so each message is processed once.
    /// </summary>
    public string Topik { get; set; } = "pmhs/telematik/+/+";
}

/// <summary>
/// MQTT ingestion. Providers publish GPS fixes (one KedudukanMasuk or an array, JSON) to
/// pmhs/telematik/{kod}/{no_pendaftaran}. The broker authenticates each provider and its ACL limits it to its own
/// pmhs/telematik/{kod}/# branch, so the topic identifies the provider. GUESS: broker-side ACL is the trust model;
/// the dev broker in docker-compose allows anonymous clients and must not be used in production.
/// </summary>
public sealed class PelangganMqtt(TetapanMqtt tetapan, NpgsqlDataSource db, ILogger<PelangganMqtt> log) : BackgroundService
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;
    private readonly Dictionary<string, (bool Aktif, DateTimeOffset Disemak)> _penyedia = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _kunci = new(1, 1);

    public long Diterima { get; private set; }
    public long Ditolak { get; private set; }
    public bool Melanggan { get; private set; }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (string.IsNullOrWhiteSpace(tetapan.Hos)) return;

        var kilang = new MqttClientFactory();
        using var klien = kilang.CreateMqttClient();
        klien.ApplicationMessageReceivedAsync += async e =>
        {
            try
            {
                await TerimaAsync(e.ApplicationMessage.Topic, e.ApplicationMessage.Payload.ToArray(), stoppingToken);
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                // Any failure rejects this one message only; the subscription keeps running.
                Ditolak++;
                log.LogWarning(ex, "Mesej MQTT ditolak pada {Topik}", e.ApplicationMessage.Topic);
            }
        };

        var pilihan = new MqttClientOptionsBuilder()
            .WithTcpServer(tetapan.Hos, tetapan.Port)
            .WithClientId(tetapan.IdKlienSebenar)
            .WithProtocolVersion(MQTTnet.Formatter.MqttProtocolVersion.V500)
            .WithCleanStart(false)
            .WithSessionExpiryInterval(3600);
        if (!string.IsNullOrEmpty(tetapan.NamaPengguna)) pilihan.WithCredentials(tetapan.NamaPengguna, tetapan.KataLaluan);
        if (tetapan.Tls) pilihan.WithTlsOptions(o => o.UseTls());

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!klien.IsConnected)
                {
                    Melanggan = false;
                    await klien.ConnectAsync(pilihan.Build(), stoppingToken);
                    await klien.SubscribeAsync(kilang.CreateSubscribeOptionsBuilder()
                        .WithTopicFilter(f => f.WithTopic(tetapan.Topik).WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce))
                        .Build(), stoppingToken);
                    Melanggan = true;
                    log.LogInformation("MQTT melanggan {Topik} di {Hos}:{Port}", tetapan.Topik, tetapan.Hos, tetapan.Port);
                }
            }
            catch (Exception e) when (!stoppingToken.IsCancellationRequested)
            {
                log.LogWarning("Sambungan MQTT gagal ({Mesej}); cuba semula dalam 5 saat", e.Message);
            }
            await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken).ContinueWith(_ => { }, TaskScheduler.Default);
        }
    }

    /// <summary>Parses and processes one message. Public for tests.</summary>
    public async Task<HasilKedudukan?> TerimaAsync(string topik, byte[] muatan, CancellationToken ct)
    {
        var bahagian = topik.Split('/');
        if (bahagian.Length != 4 || bahagian[0] != "pmhs" || bahagian[1] != "telematik")
        {
            Ditolak++;
            return null;
        }
        var kod = bahagian[2];
        var noTopik = bahagian[3];

        var json = JsonDocument.Parse(muatan).RootElement;
        var rekod = json.ValueKind == JsonValueKind.Array
            ? json.Deserialize<KedudukanMasuk[]>(Json) ?? []
            : [json.Deserialize<KedudukanMasuk>(Json) ?? throw new JsonException("Muatan kosong")];
        if (rekod.Length is 0 or > 1000) throw new InvalidOperationException("Hantar antara 1 dan 1000 rekod setiap mesej.");

        await using var conn = await db.OpenConnectionAsync(ct);
        if (!await PenyediaAktifAsync(conn, kod, ct))
        {
            Ditolak++;
            log.LogWarning("Mesej MQTT daripada penyedia tidak berdaftar atau tidak aktif: {Kod}", kod);
            return null;
        }

        // The topic names the vehicle; a missing company is taken from the vehicle register.
        var syarikat = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT syarikat_id FROM teras.kenderaan WHERE no_pendaftaran = @No",
            new { No = Pentadbiran.RujukanEndpoints.NormalkanNoPendaftaran(noTopik) }, cancellationToken: ct));
        var kini = DateTimeOffset.UtcNow;
        var sah = new List<KedudukanMasuk>();
        foreach (var r in rekod)
        {
            var k = r with
            {
                NoPendaftaran = noTopik, // the topic wins, so a provider cannot write to another branch's vehicle
                SyarikatId = string.IsNullOrWhiteSpace(r.SyarikatId) ? syarikat ?? "" : r.SyarikatId,
            };
            if (PemprosesTelematik.Sahkan(k, kini).Count == 0) sah.Add(PemprosesTelematik.Normalkan(k));
            else Ditolak++;
        }

        await using var tx = await conn.BeginTransactionAsync(ct);
        var hasil = await PemprosesTelematik.ProsesKedudukanAsync(conn, tx, kod, sah, ct);
        await tx.CommitAsync(ct);
        Diterima += hasil.Diterima;
        return hasil;
    }

    private async Task<bool> PenyediaAktifAsync(NpgsqlConnection conn, string kod, CancellationToken ct)
    {
        await _kunci.WaitAsync(ct);
        try
        {
            if (_penyedia.TryGetValue(kod, out var c) && DateTimeOffset.UtcNow - c.Disemak < TimeSpan.FromMinutes(1)) return c.Aktif;
            var aktif = await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT EXISTS (SELECT 1 FROM telematik.penyedia WHERE kod = @kod AND aktif)", new { kod }, cancellationToken: ct));
            _penyedia[kod] = (aktif, DateTimeOffset.UtcNow);
            return aktif;
        }
        finally
        {
            _kunci.Release();
        }
    }

    public override void Dispose()
    {
        _kunci.Dispose();
        base.Dispose();
    }
}
