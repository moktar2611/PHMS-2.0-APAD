using Dapper;
using Npgsql;
using Pmhs.Api.Bas;
using Pmhs.Api.Pemandu;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.AplikasiPemandu;

/// <summary>
/// Periodic driver-app rules: reward points for the previous day (s.8.5 viii) and alerts for bus trips started without the daily
/// checklists. Both are idempotent (unique keys), so the job can rerun at any time.
/// </summary>
public sealed class PenilaiAplikasi(NpgsqlDataSource db, IServiceScopeFactory skop)
{
    /// <summary>
    /// Points for <paramref name="tarikh"/>: a day on duty with no driving alert (types in code list jenis_amaran_ganjaran) and each
    /// on-time bus trip. Drivers whose performance score is below apl.skor_minimum_ganjaran get none. Returns rows written.
    /// GUESS: point values and rules; APAD to confirm, and to decide what points can be redeemed for.
    /// </summary>
    public async Task<int> KiraMataHarianAsync(DateOnly tarikh, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var t = await ParameterSistem.BacaTetapanAsync(conn, ct);
        var mataHari = t.Integer("apl.mata_hari_tanpa_amaran", 10);
        var mataTepat = t.Integer("apl.mata_perjalanan_tepat", 2);
        var skorMin = t.Integer("apl.skor_minimum_ganjaran", 60);
        var jenis = (await KodRujukanEndpoints.SenaraiAsync(conn, "jenis_amaran_ganjaran", true, ct)).Select(k => k.Kod).ToArray();
        var mula = new DateTimeOffset(tarikh.ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(8));
        var akhir = mula.AddDays(1);

        // Drivers on duty that day: an assignment overlapping the day, or a bus trip.
        var pemandu = (await conn.QueryAsync<(Guid Id, int Amaran, int Tepat)>(new CommandDefinition("""
            WITH bertugas AS (
                SELECT DISTINCT pemandu_id FROM pemandu.penugasan WHERE mula < @akhir AND (tamat IS NULL OR tamat > @mula)
                UNION
                SELECT DISTINCT pemandu_id FROM bas.perjalanan WHERE tarikh = @tarikh AND pemandu_id IS NOT NULL AND status IN ('BERJALAN', 'SELESAI')
            )
            SELECT b.pemandu_id,
                   (SELECT count(*)::int FROM pemandu.penugasan p JOIN telematik.amaran a ON a.no_pendaftaran = p.no_pendaftaran
                    WHERE p.pemandu_id = b.pemandu_id AND a.masa >= greatest(p.mula, @mula) AND a.masa < least(COALESCE(p.tamat, @akhir), @akhir)
                      AND a.jenis = ANY (@jenis)),
                   (SELECT count(*)::int FROM bas.perjalanan x WHERE x.pemandu_id = b.pemandu_id AND x.tarikh = @tarikh AND x.tepat_masa)
            FROM bertugas b JOIN pemandu.pemandu d ON d.id = b.pemandu_id WHERE d.status = 'AKTIF'
            """, new { mula = mula.UtcDateTime, akhir = akhir.UtcDateTime, tarikh, jenis }, cancellationToken: ct))).ToList();

        var p = await RepositoriPemandu.ParameterAsync(conn, ct);
        using var s = skop.CreateScope();
        var repo = s.ServiceProvider.GetRequiredService<RepositoriPemandu>();
        var ditulis = 0;
        foreach (var d in pemandu)
        {
            if (skorMin > 0 && (await repo.PrestasiAsync(conn, d.Id, p, ct)).Skor < skorMin) continue;
            if (d.Amaran == 0 && mataHari > 0)
            {
                ditulis += await conn.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO apl.mata_ganjaran (pemandu_id, tarikh, sebab, mata) VALUES (@Id, @tarikh, 'HARI_TANPA_AMARAN', @mataHari)
                    ON CONFLICT DO NOTHING
                    """, new { d.Id, tarikh, mataHari }, cancellationToken: ct));
            }
            if (d.Tepat > 0 && mataTepat > 0)
            {
                ditulis += await conn.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO apl.mata_ganjaran (pemandu_id, tarikh, sebab, mata, butiran)
                    VALUES (@Id, @tarikh, 'PERJALANAN_TEPAT', @mata, @butiran)
                    ON CONFLICT DO NOTHING
                    """, new { d.Id, tarikh, mata = d.Tepat * mataTepat, butiran = $"{d.Tepat} perjalanan tepat masa" }, cancellationToken: ct));
            }
        }
        return ditulis;
    }

    /// <summary>
    /// One alert per driver per day when a bus trip started today but the driver has not passed both checklists before departure.
    /// Off with apl.amaran_tanpa_semakan.
    /// </summary>
    public async Task<int> SemakTanpaSemakanAsync(DateTimeOffset kini, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var t = await ParameterSistem.BacaTetapanAsync(conn, ct);
        if (!t.Ya("apl.amaran_tanpa_semakan", true)) return 0;
        var tarikh = PenilaiOperasi.TarikhTempatan(kini);
        var tahap = AplikasiPemanduEndpoints.Tahap(t.Integer("apl.tahap_tanpa_semakan", 2));
        var calon = await conn.QueryAsync<(Guid Pemandu, string Nama, string No, string Syarikat, DateTime Bertolak, string Laluan)>(new CommandDefinition("""
            SELECT DISTINCT ON (p.pemandu_id) p.pemandu_id, d.nama, p.no_pendaftaran, p.syarikat_id, p.sebenar_bertolak, l.kod
            FROM bas.perjalanan p JOIN pemandu.pemandu d ON d.id = p.pemandu_id JOIN bas.laluan l ON l.id = p.laluan_id
            WHERE p.tarikh = @tarikh AND p.pemandu_id IS NOT NULL AND p.no_pendaftaran IS NOT NULL AND p.sebenar_bertolak IS NOT NULL
              AND (SELECT count(DISTINCT s.jenis) FROM apl.semakan_harian s
                   WHERE s.pemandu_id = p.pemandu_id AND s.tarikh = @tarikh AND s.lulus AND s.masa_klien <= p.sebenar_bertolak) < 2
            ORDER BY p.pemandu_id, p.sebenar_bertolak
            """, new { tarikh }, cancellationToken: ct));
        var n = 0;
        foreach (var c in calon)
        {
            await using var tx = await conn.BeginTransactionAsync(ct);
            var id = await AplikasiPemanduEndpoints.SimpanAmaranAsync(conn, tx, c.No, c.Syarikat, DataMasa(c.Bertolak), JenisAmaran2.TanpaSemakanHarian, tahap,
                $"Pemandu {c.Nama} memulakan perjalanan laluan {c.Laluan} tanpa senarai semak harian lengkap", null, null,
                new { pemandu = c.Nama, laluan = c.Laluan }, $"TANPA_SEMAKAN:{c.Pemandu:N}:{tarikh:yyyyMMdd}", null, ct);
            await tx.CommitAsync(ct);
            if (id is not null) n++;
        }
        return n;
    }

    private static DateTimeOffset DataMasa(DateTime d) => new(DateTime.SpecifyKind(d, DateTimeKind.Utc));
}

public sealed class PerkhidmatanAplikasi(PenilaiAplikasi penilai, IConfiguration config, TimeProvider masa, ILogger<PerkhidmatanAplikasi> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("AplikasiPemandu:Aktif", true)) return;
        using var pemasa = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(1, config.GetValue("AplikasiPemandu:SelangMinit", 10))));
        do
        {
            try
            {
                var kini = masa.GetUtcNow();
                var amaran = await penilai.SemakTanpaSemakanAsync(kini, stoppingToken);
                var mata = await penilai.KiraMataHarianAsync(PenilaiOperasi.TarikhTempatan(kini).AddDays(-1), stoppingToken);
                if (amaran + mata > 0) log.LogInformation("Aplikasi pemandu: {Amaran} amaran tanpa semakan, {Mata} rekod mata ganjaran", amaran, mata);
            }
            catch (NpgsqlException e)
            {
                log.LogWarning(e, "Pusingan aplikasi pemandu gagal");
            }
        }
        while (await pemasa.WaitForNextTickAsync(stoppingToken));
    }
}
