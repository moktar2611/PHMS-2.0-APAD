using Dapper;
using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.Sistem;

namespace Pmhs.Api.PetiNotifikasi;

/// <summary>SMTP server for notification e-mails (deployment configuration, section "Emel"; not admin-editable).</summary>
public sealed class TetapanEmel
{
    public string Hos { get; set; } = "";
    public int Port { get; set; } = 587;

    /// <summary>StartTls (default), Ssl or Tiada (development only, refused elsewhere by KonfigurasiSelamat).</summary>
    public string Tls { get; set; } = "StartTls";

    public string? NamaPengguna { get; set; }
    public string? KataLaluan { get; set; }
    public string Daripada { get; set; } = "PMHS APAD <noreply@apad.gov.my>";

    public bool Dikonfigurasi => !string.IsNullOrWhiteSpace(Hos);
}

public static class KunciEmel
{
    public const string Aktif = "emel.aktif";
    public const string SelangSaat = "emel.selang_saat";
    public const string CubaanMaks = "emel.cubaan_maks";
    public const string MaksPenerima = "emel.maks_penerima";
}

/// <summary>Sends one message. An interface so tests can capture messages without an SMTP server.</summary>
public interface IPosEmel
{
    Task HantarAsync(MimeMessage mesej, CancellationToken ct);
}

public sealed class PosEmelSmtp(TetapanEmel tetapan) : IPosEmel
{
    public async Task HantarAsync(MimeMessage mesej, CancellationToken ct)
    {
        using var smtp = new SmtpClient { Timeout = 30_000 };
        var tls = tetapan.Tls.ToUpperInvariant() switch
        {
            "SSL" => SecureSocketOptions.SslOnConnect,
            "TIADA" => SecureSocketOptions.None,
            _ => SecureSocketOptions.StartTls,
        };
        await smtp.ConnectAsync(tetapan.Hos, tetapan.Port, tls, ct);
        if (!string.IsNullOrEmpty(tetapan.NamaPengguna)) await smtp.AuthenticateAsync(tetapan.NamaPengguna, tetapan.KataLaluan ?? "", ct);
        await smtp.SendAsync(new MailKit.SendRequest(mesej), ct);
        await smtp.DisconnectAsync(true, ct);
    }
}

public sealed record HasilEmel(int Notifikasi, int Diatur, int Dihantar, int Gagal);

/// <summary>
/// E-mail channel for notifications (proposal 3.3: "notifikasi &amp; amaran pelbagai saluran (e-mel dan aplikasi mudah alih)").
/// <list type="number">
/// <item>New notifications whose rule has "E-mel" ticked get their recipients worked out once: Keycloak users holding a
/// recipient role, enabled, with an e-mail address. Officer roles receive every company's events; an operator only its
/// own company's (or a broadcast to all operators). Drivers use the app, not e-mail.</item>
/// <item>Queued messages in notifikasi.emel_keluar are sent, retried up to emel.cubaan_maks times.</item>
/// </list>
/// The same rules as the bell decide who receives what, so e-mail never shows anyone more than the portal would.
/// </summary>
public sealed class PenghantarEmel(
    NpgsqlDataSource db, IPengurusanPengguna idp, IPosEmel pos, TetapanEmel tetapan, IConfiguration config, ILogger<PenghantarEmel> log)
{
    // Property-style: Dapper cannot pass text[] or smallint columns to a positional record's constructor.
    private sealed class Calon
    {
        public long Id { get; init; }
        public string Jenis { get; init; } = "";
        public string Tajuk { get; init; } = "";
        public string Isi { get; init; } = "";
        public string Tahap { get; init; } = "";
        public string? PautanPegawai { get; init; }
        public string? PautanPengendali { get; init; }
        public string[] Peranan { get; init; } = [];
        public string? SyarikatId { get; init; }
    }

    private sealed class Keluar
    {
        public long Id { get; init; }
        public long NotifikasiId { get; init; }
        public string Penerima { get; init; } = "";
        public string? NamaPenerima { get; init; }
        public string Peranan { get; init; } = "";
        public int Cubaan { get; init; }
        public string Tajuk { get; init; } = "";
        public string Isi { get; init; } = "";
        public string Tahap { get; init; } = "";
        public string? PautanPegawai { get; init; }
        public string? PautanPengendali { get; init; }
    }

    public async Task<HasilEmel> JalankanAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var t = await ParameterSistem.BacaTetapanAsync(conn, ct);
        if (t.Integer(KunciEmel.Aktif, 1) != 1) return new HasilEmel(0, 0, 0, 0);

        // One replica at a time; the others skip this round.
        if (!await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT pg_try_advisory_lock(hashtext('pmhs-emel'))", cancellationToken: ct))) return new HasilEmel(0, 0, 0, 0);
        try
        {
            var (n, diatur) = await AturAsync(conn, t.Integer(KunciEmel.MaksPenerima, 200), ct);
            var (hantar, gagal) = await HantarAsync(conn, t.Integer(KunciEmel.CubaanMaks, 5), ct);
            return new HasilEmel(n, diatur, hantar, gagal);
        }
        finally
        {
            await conn.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_unlock(hashtext('pmhs-emel'))", cancellationToken: CancellationToken.None));
        }
    }

    private async Task<(int Notifikasi, int Diatur)> AturAsync(NpgsqlConnection conn, int maksPenerima, CancellationToken ct)
    {
        // Only recent notifications: switching e-mail on must not mail out a backlog.
        var calon = (await conn.QueryAsync<Calon>(new CommandDefinition("""
            SELECT n.id AS Id, n.jenis AS Jenis, n.tajuk AS Tajuk, n.isi AS Isi, n.tahap AS Tahap, n.pautan_pegawai AS PautanPegawai,
                   n.pautan_pengendali AS PautanPengendali, n.peranan AS Peranan, n.syarikat_id AS SyarikatId
            FROM notifikasi.notifikasi n
            JOIN notifikasi.jenis j ON j.kod = n.jenis
            WHERE j.emel AND n.dicipta_pada > now() - interval '1 day'
              AND NOT EXISTS (SELECT 1 FROM notifikasi.emel_proses p WHERE p.notifikasi_id = n.id)
            ORDER BY n.id
            LIMIT 200
            """, cancellationToken: ct))).ToList();
        if (calon.Count == 0) return (0, 0);

        var cache = new Dictionary<string, IReadOnlyList<Pengguna>>(StringComparer.Ordinal);
        // Users who turned e-mail off for a type (Tetapan notifikasi saya). KRITIKAL is checked per notification below.
        var wajib = (await ParameterSistem.BacaTetapanAsync(conn, ct)).Integer(NotifikasiEndpoints.KunciKritikalWajib, 1) == 1;
        var senyap = (await conn.QueryAsync<(string Pengguna, string Jenis)>(new CommandDefinition(
            "SELECT pengguna, jenis FROM notifikasi.keutamaan WHERE NOT emel", cancellationToken: ct))).ToHashSet();
        var diatur = 0;
        foreach (var c in calon)
        {
            var penerima = new Dictionary<string, (string? Nama, string Peranan)>(StringComparer.OrdinalIgnoreCase);
            foreach (var peranan in c.Peranan.Where(p => p != Peranan.Pemandu))
            {
                if (!cache.TryGetValue(peranan, out var pengguna)) cache[peranan] = pengguna = await idp.PenggunaPerananAsync(peranan, ct);
                var semuaSyarikat = Peranan.CapaianSemuaSyarikat.Contains(peranan);
                foreach (var u in pengguna)
                {
                    if (!u.Aktif || string.IsNullOrWhiteSpace(u.Emel)) continue;
                    if (senyap.Contains((u.Id, c.Jenis)) && !(wajib && c.Tahap == "KRITIKAL")) continue;
                    if (!semuaSyarikat && c.SyarikatId is not null && u.SyarikatId != c.SyarikatId) continue;
                    if (!semuaSyarikat && u.SyarikatId is null) continue;
                    penerima.TryAdd(u.Emel.Trim(), ($"{u.NamaPertama} {u.NamaAkhir}".Trim(), peranan));
                }
            }
            if (penerima.Count > maksPenerima)
            {
                log.LogWarning("Notifikasi {Id}: {N} penerima melebihi emel.maks_penerima {Maks}; e-mel tidak dihantar", c.Id, penerima.Count, maksPenerima);
                penerima.Clear();
            }

            await using var tx = await conn.BeginTransactionAsync(ct);
            foreach (var (emel, (nama, peranan)) in penerima)
            {
                diatur += await conn.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO notifikasi.emel_keluar (notifikasi_id, penerima, nama_penerima, peranan)
                    VALUES (@id, @emel, NULLIF(@nama, ''), @peranan) ON CONFLICT DO NOTHING
                    """, new { id = c.Id, emel, nama, peranan }, tx, cancellationToken: ct));
            }
            await conn.ExecuteAsync(new CommandDefinition(
                "INSERT INTO notifikasi.emel_proses (notifikasi_id, bil_penerima) VALUES (@id, @n) ON CONFLICT DO NOTHING",
                new { id = c.Id, n = penerima.Count }, tx, cancellationToken: ct));
            await tx.CommitAsync(ct);
        }
        return (calon.Count, diatur);
    }

    private async Task<(int Dihantar, int Gagal)> HantarAsync(NpgsqlConnection conn, int cubaanMaks, CancellationToken ct)
    {
        var keluar = await conn.QueryAsync<Keluar>(new CommandDefinition("""
            SELECT k.id AS Id, k.notifikasi_id AS NotifikasiId, k.penerima AS Penerima, k.nama_penerima AS NamaPenerima,
                   k.peranan AS Peranan, k.cubaan::int AS Cubaan, n.tajuk AS Tajuk, n.isi AS Isi, n.tahap AS Tahap,
                   n.pautan_pegawai AS PautanPegawai, n.pautan_pengendali AS PautanPengendali
            FROM notifikasi.emel_keluar k
            JOIN notifikasi.notifikasi n ON n.id = k.notifikasi_id
            WHERE k.status = 'MENUNGGU'
            ORDER BY k.id
            LIMIT 100
            """, cancellationToken: ct));

        var portal = (config["PortalAwam:UrlAsas"] ?? "http://localhost:5200").TrimEnd('/');
        int dihantar = 0, gagal = 0;
        foreach (var k in keluar)
        {
            string? ralat = null;
            try
            {
                await pos.HantarAsync(BinaMesej(k, portal), ct);
            }
            catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                ralat = $"{e.GetType().Name}: {e.Message}";
                if (ralat.Length > 500) ralat = ralat[..500];
                log.LogWarning("E-mel notifikasi {Id} kepada {Penerima} gagal: {Ralat}", k.NotifikasiId, k.Penerima, ralat);
            }
            MetrikPmhs.EmelDihantar(ralat is null);
            if (ralat is null) dihantar++;
            else if (k.Cubaan + 1 >= cubaanMaks) gagal++;

            await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE notifikasi.emel_keluar
                SET cubaan = cubaan + 1,
                    status = CASE WHEN @ralat IS NULL THEN 'DIHANTAR' WHEN cubaan + 1 >= @maks THEN 'GAGAL' ELSE 'MENUNGGU' END,
                    ralat = @ralat,
                    dihantar_pada = CASE WHEN @ralat IS NULL THEN now() END
                WHERE id = @id
                """, new { id = k.Id, ralat, maks = cubaanMaks }, cancellationToken: ct));
        }
        return (dihantar, gagal);
    }

    private MimeMessage BinaMesej(Keluar k, string portal)
    {
        var m = new MimeMessage();
        m.From.Add(MailboxAddress.Parse(tetapan.Daripada));
        m.To.Add(new MailboxAddress(k.NamaPenerima ?? k.Penerima, k.Penerima));
        m.Subject = $"[PMHS{(k.Tahap is "TINGGI" or "KRITIKAL" ? " " + k.Tahap : "")}] {k.Tajuk}";

        var pautan = k.Peranan == Peranan.PengendaliSyarikat ? k.PautanPengendali : k.PautanPegawai;
        var url = string.IsNullOrWhiteSpace(pautan) ? $"{portal}/notifikasi" : $"{portal}/{pautan.TrimStart('/')}";
        var teks = $"{k.Tajuk}\n\n{k.Isi}\n\nButiran: {url}\n\n--\nE-mel ini dijana oleh PMHS 2.0, Agensi Pengangkutan Awam Darat (APAD). Jangan balas e-mel ini.";
        var html = $"""
            <div style="font-family:Arial,sans-serif;font-size:14px;color:#1b1b1b">
            <p style="font-size:16px;font-weight:bold">{Enc(k.Tajuk)}</p>
            <p>{Enc(k.Isi).Replace("\n", "<br>", StringComparison.Ordinal)}</p>
            <p><a href="{Enc(url)}">Lihat dalam PMHS</a></p>
            <hr><p style="font-size:12px;color:#666">E-mel ini dijana oleh PMHS 2.0, Agensi Pengangkutan Awam Darat (APAD). Jangan balas e-mel ini.</p>
            </div>
            """;
        m.Body = new BodyBuilder { TextBody = teks, HtmlBody = html }.ToMessageBody();
        return m;
    }

    private static string Enc(string s) => System.Net.WebUtility.HtmlEncode(s);
}

/// <summary>Runs <see cref="PenghantarEmel"/> every emel.selang_saat. Not started when no SMTP server is configured.</summary>
public sealed class PerkhidmatanEmel(IServiceScopeFactory skop, TetapanEmel tetapan, NpgsqlDataSource db, PencatatKerja kerja, ILogger<PerkhidmatanEmel> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!tetapan.Dikonfigurasi)
        {
            log.LogInformation("Notifikasi e-mel tidak aktif: Emel:Hos tidak ditetapkan.");
            return;
        }
        while (!stoppingToken.IsCancellationRequested)
        {
            var saat = 60;
            await kerja.JalankanAsync("EMEL_NOTIFIKASI", async ct =>
            {
                using var s = skop.CreateScope();
                var h = await s.ServiceProvider.GetRequiredService<PenghantarEmel>().JalankanAsync(ct);
                if (h.Dihantar + h.Gagal > 0) log.LogInformation("E-mel notifikasi: {Hantar} dihantar, {Gagal} gagal", h.Dihantar, h.Gagal);
                await using var conn = await db.OpenConnectionAsync(ct);
                saat = (await ParameterSistem.BacaTetapanAsync(conn, ct)).Integer(KunciEmel.SelangSaat, 60);
            }, stoppingToken);
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(15, saat)), stoppingToken);
        }
    }
}
