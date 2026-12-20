using System.Security.Cryptography;
using Dapper;
using Npgsql;
using Pmhs.Api.Integrasi;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Pemandu;

public static class KunciParameterPdp
{
    public const string CajCarianSen = "pdp.caj_carian_sen";
    public const string JamLihatSemulaPercuma = "pdp.jam_lihat_semula_percuma";
    public const string HadUmurDataAgensiJam = "pdp.had_umur_data_agensi_jam";
    public const string TetingkapPrestasiHari = "pdp.tetingkap_prestasi_hari";
    public const string PemberatLaju = "pdp.pemberat_laju";
    public const string PemberatKasar = "pdp.pemberat_kasar";
    public const string PemberatKeletihan = "pdp.pemberat_keletihan";
    public const string PemberatHentaman = "pdp.pemberat_hentaman";
    public const string PemberatAduan = "pdp.pemberat_aduan";
    public const string PemberatSaman = "pdp.pemberat_saman";
    public const string SkorRisikoSederhana = "pdp.skor_risiko_sederhana";
    public const string SkorRisikoTinggi = "pdp.skor_risiko_tinggi";
}

/// <summary>
/// Driver score. GUESS (APAD to confirm): 100 minus weighted events in the window, floored at 0. Alerts count only
/// while the driver was assigned to the vehicle. Risk: RENDAH at or above skor_risiko_sederhana, TINGGI below
/// skor_risiko_tinggi, SEDERHANA in between.
/// </summary>
public static class SkorPrestasi
{
    public static readonly IReadOnlySet<string> JenisLaju = new HashSet<string>(StringComparer.Ordinal) { "LAJU_BERLEBIHAN" };
    public static readonly IReadOnlySet<string> JenisKasar = new HashSet<string>(StringComparer.Ordinal) { "BREK_KASAR", "PECUTAN_KASAR", "BELOKAN_KASAR" };
    public static readonly IReadOnlySet<string> JenisKeletihan = new HashSet<string>(StringComparer.Ordinal) { "KELETIHAN", "KELETIHAN_HARIAN", "KELETIHAN_PEMANDU" };
    public static readonly IReadOnlySet<string> JenisHentaman = new HashSet<string>(StringComparer.Ordinal) { "HENTAMAN", "HENTAMAN_DISYAKI" };

    public static (int Skor, string Kategori) Kira(IReadOnlyDictionary<string, int> amaran, int aduanBerasas, int samanBelumSelesai,
        IReadOnlyDictionary<string, int> p)
    {
        int Jumlah(IReadOnlySet<string> jenis) => amaran.Where(a => jenis.Contains(a.Key)).Sum(a => a.Value);
        int P(string k, int lalai) => p.TryGetValue(k, out var v) ? v : lalai;

        var tolak =
            Jumlah(JenisLaju) * P(KunciParameterPdp.PemberatLaju, 2)
            + Jumlah(JenisKasar) * P(KunciParameterPdp.PemberatKasar, 1)
            + Jumlah(JenisKeletihan) * P(KunciParameterPdp.PemberatKeletihan, 3)
            + Jumlah(JenisHentaman) * P(KunciParameterPdp.PemberatHentaman, 10)
            + aduanBerasas * P(KunciParameterPdp.PemberatAduan, 5)
            + samanBelumSelesai * P(KunciParameterPdp.PemberatSaman, 3);
        var skor = Math.Max(0, 100 - tolak);
        var kategori = skor < P(KunciParameterPdp.SkorRisikoTinggi, 60) ? "TINGGI"
            : skor < P(KunciParameterPdp.SkorRisikoSederhana, 80) ? "SEDERHANA"
            : "RENDAH";
        return (skor, kategori);
    }

    public static int Hentaman(IReadOnlyDictionary<string, int> amaran) => amaran.Where(a => JenisHentaman.Contains(a.Key)).Sum(a => a.Value);
}

/// <summary>Shared driver queries: agency refresh, licence/screening status, performance summary.</summary>
public sealed class RepositoriPemandu(NpgsqlDataSource db, PencatatIntegrasi integrasi, IMySikap mySikap, IPdrm pdrm, IAadk aadk)
{
    /// <summary>"900101145678" becomes "******-**-5678".</summary>
    public static string TopengKp(string noKp) => noKp.Length == 12 ? $"******-**-{noKp[^4..]}" : "************";

    /// <summary>Accepts "900101-14-5678" or "900101145678"; returns 12 digits or null.</summary>
    public static string? NormalkanKp(string? noKp)
    {
        var d = new string((noKp ?? "").Where(char.IsAsciiDigit).ToArray());
        return d.Length == 12 ? d : null;
    }

    /// <summary>22-character URL-safe random token (128 bits) for the QR card.</summary>
    public static string KodQrBaharu() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(16)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    /// <summary>
    /// Asks MySIKAP, PDRM and AADK and replaces that source's rows. Each agency is independent: one failing keeps its
    /// old rows and is listed in AgensiGagal. agensi_disemak_pada moves only when all three answered.
    /// </summary>
    public async Task<HasilSegerak> SegarkanAgensiAsync(Guid id, string noKp, CancellationToken ct)
    {
        var gagal = new List<string>();

        IReadOnlyList<LesenAgensi>? lesen = null;
        IReadOnlyList<RekodAgensi>? saman = null, saringan = null;
        try { lesen = await integrasi.PanggilAsync(mySikap.Kod, "SEMAK_LESEN", id, c => mySikap.SemakLesenAsync(noKp, c), ct); }
        catch (AgensiTidakTersediaException) { gagal.Add(mySikap.Kod); }
        try { saman = await integrasi.PanggilAsync(pdrm.Kod, "SEMAK_SAMAN", id, c => pdrm.SemakSamanAsync(noKp, c), ct); }
        catch (AgensiTidakTersediaException) { gagal.Add(pdrm.Kod); }
        try { saringan = await integrasi.PanggilAsync(aadk.Kod, "SEMAK_SARINGAN", id, c => aadk.SemakSaringanAsync(noKp, c), ct); }
        catch (AgensiTidakTersediaException) { gagal.Add(aadk.Kod); }

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        if (lesen is not null)
        {
            await conn.ExecuteAsync(new CommandDefinition("DELETE FROM pemandu.lesen WHERE pemandu_id = @id AND sumber = 'MYSIKAP'", new { id }, tx, cancellationToken: ct));
            foreach (var l in lesen.DistinctBy(l => (l.Jenis, l.Kelas)))
            {
                await conn.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO pemandu.lesen (pemandu_id, jenis, kelas, tarikh_luput, status, sumber)
                    VALUES (@id, @Jenis, @Kelas, @TarikhLuput, @Status, 'MYSIKAP')
                    """, new { id, l.Jenis, l.Kelas, l.TarikhLuput, l.Status }, tx, cancellationToken: ct));
            }
        }
        async Task GantiRekod(string jenis, string sumber, IReadOnlyList<RekodAgensi> rows)
        {
            await conn.ExecuteAsync(new CommandDefinition("DELETE FROM pemandu.rekod WHERE pemandu_id = @id AND sumber = @sumber",
                new { id, sumber }, tx, cancellationToken: ct));
            foreach (var r in rows)
            {
                await conn.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO pemandu.rekod (pemandu_id, jenis, sumber, tarikh, rujukan, keputusan, keterangan)
                    VALUES (@id, @jenis, @sumber, @Tarikh, @Rujukan, @Keputusan, @Keterangan)
                    """, new { id, jenis, sumber, r.Tarikh, r.Rujukan, r.Keputusan, r.Keterangan }, tx, cancellationToken: ct));
            }
        }
        if (saman is not null) await GantiRekod("SAMAN", "PDRM", saman);
        if (saringan is not null) await GantiRekod("SARINGAN", "AADK", saringan);

        var disemak = await conn.ExecuteScalarAsync<DateTimeOffset?>(new CommandDefinition("""
            UPDATE pemandu.pemandu SET agensi_disemak_pada = CASE WHEN @semua THEN now() ELSE agensi_disemak_pada END
            WHERE id = @id RETURNING agensi_disemak_pada
            """, new { id, semua = gagal.Count == 0 }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return new HasilSegerak(disemak, gagal);
    }

    /// <summary>Refreshes when the stored agency data is older than pdp.had_umur_data_agensi_jam (or never fetched).</summary>
    public async Task<IReadOnlyList<string>> SegarkanJikaLamaAsync(Guid id, string noKp, DateTimeOffset? disemakPada,
        IReadOnlyDictionary<string, int> p, CancellationToken ct)
    {
        var had = TimeSpan.FromHours(p.GetValueOrDefault(KunciParameterPdp.HadUmurDataAgensiJam, 24));
        if (disemakPada is { } t && DateTimeOffset.UtcNow - t < had) return [];
        return (await SegarkanAgensiAsync(id, noKp, ct)).AgensiGagal;
    }

    public static async Task<IReadOnlyList<Lesen>> LesenAsync(NpgsqlConnection conn, Guid id, CancellationToken ct) =>
        (await conn.QueryAsync<Lesen>(new CommandDefinition("""
            SELECT jenis AS Jenis, kelas AS Kelas, tarikh_luput AS TarikhLuput, status AS Status, sumber AS Sumber, dikemas_kini_pada AS DikemasKiniPada
            FROM pemandu.lesen WHERE pemandu_id = @id ORDER BY jenis, kelas
            """, new { id }, cancellationToken: ct))).ToList();

    public static StatusLesen? TerbaikJenis(IEnumerable<Lesen> lesen, string jenis) =>
        lesen.Where(l => l.Jenis == jenis)
            .OrderByDescending(l => l.Status == "SAH")
            .ThenByDescending(l => l.TarikhLuput ?? DateOnly.MinValue)
            .Select(l => new StatusLesen(l.Status == "SAH" && l.TarikhLuput is { } t && t < HariIniMyt() ? "TAMAT" : l.Status, l.TarikhLuput))
            .FirstOrDefault();

    public static DateOnly HariIniMyt() => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(8));

    public async Task<Prestasi> PrestasiAsync(NpgsqlConnection conn, Guid id, IReadOnlyDictionary<string, int> p, CancellationToken ct)
    {
        var hari = p.GetValueOrDefault(KunciParameterPdp.TetingkapPrestasiHari, 90);
        var amaran = (await conn.QueryAsync<(string Jenis, int Bilangan)>(new CommandDefinition("""
            SELECT a.jenis, count(*)::int
            FROM pemandu.penugasan t
            JOIN telematik.amaran a ON a.no_pendaftaran = t.no_pendaftaran
                                   AND a.masa >= t.mula AND (t.tamat IS NULL OR a.masa < t.tamat)
            WHERE t.pemandu_id = @id AND a.masa >= now() - make_interval(days => @hari)
            GROUP BY a.jenis
            """, new { id, hari }, cancellationToken: ct))).ToDictionary(r => r.Jenis, r => r.Bilangan, StringComparer.Ordinal);
        var (aduan, saman) = await conn.QuerySingleAsync<(int, int)>(new CommandDefinition("""
            SELECT (SELECT count(*)::int FROM pemandu.aduan
                    WHERE pemandu_id = @id AND berasas AND dicipta_pada >= now() - make_interval(days => @hari)),
                   (SELECT count(*)::int FROM pemandu.rekod WHERE pemandu_id = @id AND jenis = 'SAMAN' AND keputusan = 'BELUM_SELESAI')
            """, new { id, hari }, cancellationToken: ct));
        var (skor, kategori) = SkorPrestasi.Kira(amaran, aduan, saman, p);
        return new Prestasi(skor, kategori, hari, amaran, aduan, saman, SkorPrestasi.Hentaman(amaran));
    }

    private sealed record BarisAsas(Guid Id, string NoKp, string Nama, string? SyarikatId, string? NamaSyarikat, string Status, DateTimeOffset? AgensiDisemakPada);

    public async Task<RingkasanPemandu?> RingkasanAsync(NpgsqlConnection conn, Guid id, IReadOnlyDictionary<string, int> p,
        IReadOnlyList<string> agensiGagal, CancellationToken ct)
    {
        var b = await conn.QuerySingleOrDefaultAsync<BarisAsas>(new CommandDefinition("""
            SELECT d.id AS Id, pemandu.kp_buka(d.no_kp_sulit) AS NoKp, d.nama AS Nama, d.syarikat_id AS SyarikatId, s.nama AS NamaSyarikat, d.status AS Status,
                   d.agensi_disemak_pada AS AgensiDisemakPada
            FROM pemandu.pemandu d LEFT JOIN teras.syarikat s ON s.id = d.syarikat_id
            WHERE d.id = @id
            """, new { id }, cancellationToken: ct));
        if (b is null) return null;
        var lesen = await LesenAsync(conn, id, ct);
        var saringan = await conn.QuerySingleOrDefaultAsync<(string Keputusan, DateOnly Tarikh)?>(new CommandDefinition("""
            SELECT keputusan, tarikh FROM pemandu.rekod WHERE pemandu_id = @id AND jenis = 'SARINGAN' ORDER BY tarikh DESC, id DESC LIMIT 1
            """, new { id }, cancellationToken: ct));
        var prestasi = await PrestasiAsync(conn, id, p, ct);
        return new RingkasanPemandu(b.Id, b.Nama, TopengKp(b.NoKp), b.SyarikatId, b.NamaSyarikat, b.Status,
            TerbaikJenis(lesen, "PSV"), TerbaikJenis(lesen, "GDL"), saringan?.Keputusan ?? "TIADA_REKOD", saringan?.Tarikh,
            prestasi, b.AgensiDisemakPada, agensiGagal);
    }

    public static Task<IReadOnlyDictionary<string, int>> ParameterAsync(NpgsqlConnection conn, CancellationToken ct) => ParameterSistem.BacaAsync(conn, ct);
}
