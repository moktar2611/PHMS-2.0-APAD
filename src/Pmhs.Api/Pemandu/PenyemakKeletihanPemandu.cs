using System.Globalization;
using System.Text.Json;
using Dapper;
using Npgsql;
using Pmhs.Api.Bas;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.Sistem;

namespace Pmhs.Api.Pemandu;

public static class KunciKeletihanPemandu
{
    public const string Aktif = "keletihan.semak_pemandu";
    public const string HadHarianMinit = "keletihan.had_memandu_harian_minit";
    public const string SelangSaat = "keletihan.selang_semakan_pemandu_saat";
    public const string JenisHarian = "KELETIHAN_HARIAN";
    public const string JenisBerterusan = "KELETIHAN_PEMANDU";
}

/// <summary>One minute in which a driver's assigned vehicle was moving.</summary>
public sealed record MinitMemandu(DateTimeOffset Minit, string NoPendaftaran);

/// <summary>A stretch of driving with no rest of the minimum length; short stops (traffic lights, a quick drop-off) belong to it.</summary>
public sealed record TempohMemandu(DateTimeOffset Mula, DateTimeOffset Tamat, IReadOnlyList<string> Kenderaan)
{
    public int Minit => (int)(Tamat - Mula).TotalMinutes + 1;
}

/// <summary>
/// Driver-level fatigue. The telematics engine checks each vehicle on its own, so a driver who swaps buses half way
/// through a shift, or drives several vehicles in a day, is never caught there. This job joins every vehicle a driver
/// was assigned to (pemandu.penugasan) and checks the last 24 hours: total driving time against
/// keletihan.had_memandu_harian_minit, and non-stop driving across a vehicle swap against
/// keletihan.had_memandu_berterusan_minit (the same limit and rest as the per-vehicle check).
/// </summary>
public sealed class PenyemakKeletihanPemandu(NpgsqlDataSource db, ILogger<PenyemakKeletihanPemandu> log)
{
    /// <summary>Splits moving minutes into driving stretches: a gap of <paramref name="rehatMinit"/> or more is a rest.</summary>
    public static List<TempohMemandu> Tempoh(IReadOnlyList<MinitMemandu> minit, int rehatMinit)
    {
        var hasil = new List<TempohMemandu>();
        var mula = 0;
        for (var i = 1; i <= minit.Count; i++)
        {
            if (i < minit.Count && (minit[i].Minit - minit[i - 1].Minit).TotalMinutes < rehatMinit) continue;
            if (minit.Count > 0)
            {
                var bahagian = minit.Skip(mula).Take(i - mula).ToList();
                hasil.Add(new TempohMemandu(bahagian[0].Minit, bahagian[^1].Minit,
                    bahagian.Select(m => m.NoPendaftaran).Distinct(StringComparer.Ordinal).ToList()));
            }
            mula = i;
        }
        return hasil;
    }

    public async Task<int> JalankanAsync(DateTimeOffset kini, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var p = await ParameterSistem.BacaTetapanAsync(conn, ct);
        if (p.Integer(KunciKeletihanPemandu.Aktif, 1) != 1) return 0;
        var hadHarian = Math.Max(60, p.Integer(KunciKeletihanPemandu.HadHarianMinit, 600));
        var hadBerterusan = Math.Max(30, p.Integer(KunciParameter.HadMemanduBerterusanMinit, 240));
        var rehat = Math.Max(5, p.Integer(KunciParameter.RehatMinimumMinit, 30));
        var laju = Math.Max(1, p.Integer(KunciParameter.LajuBergerakKmj, 5));
        var dari = kini.AddHours(-24);

        var baris = await conn.QueryAsync<(Guid PemanduId, DateTime Minit, string No)>(new CommandDefinition("""
            SELECT t.pemandu_id, date_trunc('minute', k.masa) AS minit, max(k.no_pendaftaran) AS no
            FROM pemandu.penugasan t
            JOIN telematik.kedudukan k ON k.no_pendaftaran = t.no_pendaftaran AND k.masa >= t.mula AND (t.tamat IS NULL OR k.masa < t.tamat)
            WHERE (t.tamat IS NULL OR t.tamat > @dari) AND k.masa >= @dari AND k.masa <= @kini AND k.kelajuan_kmj >= @laju
            GROUP BY 1, 2
            ORDER BY 1, 2
            """, new { dari = dari.UtcDateTime, kini = kini.UtcDateTime, laju }, cancellationToken: ct, commandTimeout: 120));

        var dicipta = 0;
        foreach (var g in baris.GroupBy(b => b.PemanduId))
        {
            var minit = g.Select(b => new MinitMemandu(new DateTimeOffset(DateTime.SpecifyKind(b.Minit, DateTimeKind.Utc)), b.No)).ToList();
            var tempoh = Tempoh(minit, rehat);
            var jumlah = tempoh.Sum(t => t.Minit);
            var akhir = tempoh[^1];
            var masihMemandu = (kini - akhir.Tamat).TotalMinutes < rehat;

            if (jumlah >= hadHarian)
            {
                var tarikh = PenilaiOperasi.TarikhTempatan(kini).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                dicipta += await CiptaAsync(conn, g.Key, akhir, KunciKeletihanPemandu.JenisHarian, $"{g.Key}:{tarikh}", jumlah, hadHarian,
                    n => $"{n} memandu {jumlah / 60} jam {jumlah % 60} minit dalam 24 jam terakhir (had {hadHarian / 60} jam {hadHarian % 60} minit)",
                    new { pemanduId = g.Key, minit = jumlah, kenderaan = tempoh.SelectMany(t => t.Kenderaan).Distinct().ToArray() }, ct);
            }

            // Non-stop across vehicles only: a stretch in one vehicle is already caught by the telematics engine.
            if (masihMemandu && akhir.Minit >= hadBerterusan && akhir.Kenderaan.Count >= 2)
            {
                dicipta += await CiptaAsync(conn, g.Key, akhir, KunciKeletihanPemandu.JenisBerterusan,
                    $"{g.Key}:{akhir.Mula.UtcDateTime.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture)}", akhir.Minit, hadBerterusan,
                    n => $"{n} memandu berterusan {akhir.Minit / 60} jam {akhir.Minit % 60} minit tanpa rehat {rehat} minit merentas {akhir.Kenderaan.Count} kenderaan ({string.Join(", ", akhir.Kenderaan)})",
                    new { pemanduId = g.Key, memanduSejak = akhir.Mula, kenderaan = akhir.Kenderaan }, ct);
            }
        }
        if (dicipta > 0) log.LogInformation("Keletihan pemandu: {Bil} amaran baharu", dicipta);
        return dicipta;
    }

    /// <summary>Raises the alert on the vehicle the driver is (or was last) in; once per reference, so re-runs add nothing.</summary>
    private static async Task<int> CiptaAsync(NpgsqlConnection conn, Guid pemanduId, TempohMemandu akhir, string jenis, string rujukan,
        int nilai, int had, Func<string, string> mesej, object butiran, CancellationToken ct)
    {
        var no = akhir.Kenderaan[^1];
        var nama = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT nama FROM pemandu.pemandu WHERE id = @pemanduId", new { pemanduId }, cancellationToken: ct)) ?? "Pemandu";
        return await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO telematik.amaran (masa, no_pendaftaran, syarikat_id, jenis, tahap, mesej, lokasi, nilai, had, sumber, rujukan_sumber, butiran)
            SELECT @masa, k.no_pendaftaran, k.syarikat_id, @jenis, 'TINGGI', @mesej,
                   (SELECT d.lokasi FROM telematik.kedudukan d WHERE d.no_pendaftaran = k.no_pendaftaran AND d.masa <= @masa ORDER BY d.masa DESC LIMIT 1),
                   @nilai, @had, 'PMHS', @rujukan, @butiran::jsonb
            FROM teras.kenderaan k WHERE k.no_pendaftaran = @no
            ON CONFLICT (sumber, rujukan_sumber) WHERE rujukan_sumber IS NOT NULL DO NOTHING
            """, new
        {
            masa = akhir.Tamat.UtcDateTime,
            no,
            jenis,
            mesej = mesej(nama),
            nilai = (float)nilai,
            had = (float)had,
            rujukan = $"{jenis}:{rujukan}",
            butiran = JsonSerializer.Serialize(butiran)
        }, cancellationToken: ct));
    }
}

public sealed class PerkhidmatanKeletihanPemandu(IServiceScopeFactory skop, NpgsqlDataSource db, PencatatKerja kerja, TimeProvider masa) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var saat = 300;
            await kerja.JalankanAsync("KELETIHAN_PEMANDU", async ct =>
            {
                using var s = skop.CreateScope();
                await s.ServiceProvider.GetRequiredService<PenyemakKeletihanPemandu>().JalankanAsync(masa.GetUtcNow(), ct);
                await using var conn = await db.OpenConnectionAsync(ct);
                saat = (await ParameterSistem.BacaTetapanAsync(conn, ct)).Integer(KunciKeletihanPemandu.SelangSaat, 300);
            }, stoppingToken);
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(60, saat)), stoppingToken);
        }
    }
}
