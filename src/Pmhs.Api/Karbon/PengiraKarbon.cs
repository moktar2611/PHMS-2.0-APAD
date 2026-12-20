using Dapper;
using Npgsql;
using Pmhs.Api.Bas;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Karbon;

/// <summary>Keys of the karbon.* parameters seeded by V0016.</summary>
public static class KunciParameterKarbon
{
    public const string JurangMaksSaat = "karbon.jurang_maks_saat";
    public const string LajuMaksKmj = "karbon.laju_maks_kmj";
    public const string HariKiraSemula = "karbon.hari_kira_semula";
    public const string SelangKiraMinit = "karbon.selang_kira_minit";
    public const string PenampanPeratus = "karbon.penampan_peratus";
    public const string HargaRujukanSenPerTan = "karbon.harga_rujukan_sen_per_tan";
    public const string PenerbitanAktif = "karbon.penerbitan_aktif";
    public const string PengesahBerbeza = "karbon.pengesah_berbeza";
}

/// <summary>
/// Daily distance and emission per registered vehicle (karbon.kira_harian in V0016), and the credit formula.
/// </summary>
public sealed class PengiraKarbon(NpgsqlDataSource db, TimeProvider masa)
{
    /// <summary>Recomputes the given Malaysian calendar days. Returns vehicle-days written.</summary>
    public async Task<int> KiraAsync(DateOnly dari, DateOnly hingga, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await KiraAsync(conn, null, dari, hingga, ct);
    }

    public static async Task<int> KiraAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, DateOnly dari, DateOnly hingga, CancellationToken ct)
    {
        var p = await ParameterSistem.BacaAsync(conn, ct, tx);
        var jurang = p.GetValueOrDefault(KunciParameterKarbon.JurangMaksSaat, 300);
        var laju = p.GetValueOrDefault(KunciParameterKarbon.LajuMaksKmj, 160);
        var n = 0;
        for (var d = dari; d <= hingga; d = d.AddDays(1))
        {
            n += await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT karbon.kira_harian(@d, @jurang, @laju)", new { d, jurang, laju }, tx, cancellationToken: ct, commandTimeout: 600));
        }
        return n;
    }

    /// <summary>The periodic job: today and the last karbon.hari_kira_semula days (late GPS data).</summary>
    public async Task<int> KiraTerkiniAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var hari = (await ParameterSistem.BacaAsync(conn, ct)).GetValueOrDefault(KunciParameterKarbon.HariKiraSemula, 3);
        var kini = HariIni();
        return await KiraAsync(conn, null, kini.AddDays(-hari), kini, ct);
    }

    public DateOnly HariIni() => PenilaiOperasi.TarikhTempatan(masa.GetUtcNow());

    /// <summary>
    /// Credit units (1 unit = 1 tonne CO2e) from a net saving in kg. The buffer share is withheld first; both are whole
    /// tonnes, rounded down, so a part tonne never becomes a credit. No saving (or more emission than baseline) gives none.
    /// </summary>
    public static (int Unit, int Penampan) KiraUnit(decimal kgPenjimatan, int penampanPeratus)
    {
        if (kgPenjimatan <= 0) return (0, 0);
        var p = Math.Clamp(penampanPeratus, 0, 100);
        var jumlah = (int)decimal.Floor(kgPenjimatan / 1000m);
        var unit = (int)decimal.Floor(kgPenjimatan * (100 - p) / 100m / 1000m);
        return (unit, jumlah - unit);
    }

    public static string NoSiri(DateOnly bulan, string syarikat, int n) =>
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"PMHS-KRB-{bulan:yyyyMM}-{syarikat}-{n:D6}");
}

/// <summary>Runs <see cref="PengiraKarbon.KiraTerkiniAsync"/> every karbon.selang_kira_minit. Off with Karbon:Aktif=false.</summary>
public sealed class PerkhidmatanKarbon(PengiraKarbon pengira, NpgsqlDataSource db, IConfiguration config, ILogger<PerkhidmatanKarbon> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("Karbon:Aktif", true)) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            var minit = 60;
            try
            {
                var n = await pengira.KiraTerkiniAsync(stoppingToken);
                log.LogInformation("Pelepasan karbon dikira: {N} kenderaan-hari", n);
                await using var conn = await db.OpenConnectionAsync(stoppingToken);
                minit = (await ParameterSistem.BacaAsync(conn, stoppingToken)).GetValueOrDefault(KunciParameterKarbon.SelangKiraMinit, 60);
            }
            catch (NpgsqlException e)
            {
                log.LogWarning(e, "Pengiraan pelepasan karbon berkala gagal");
            }
            await Task.Delay(TimeSpan.FromMinutes(Math.Max(minit, 1)), stoppingToken);
        }
    }
}
