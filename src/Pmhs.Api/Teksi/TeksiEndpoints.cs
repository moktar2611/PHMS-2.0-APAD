using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Dapper;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Bas;
using Pmhs.Api.PapanPemuka;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.Telematik;

namespace Pmhs.Api.Teksi;

/// <summary>A hire as a taxi meter reports it through the telematics provider (POST /api/teksi/perjalanan).</summary>
public sealed record PerjalananMeterMasuk(
    string Rujukan, string NoPendaftaran, DateTimeOffset Mula, DateTimeOffset Tamat,
    double LatitudMula, double LongitudMula, double LatitudTamat, double LongitudTamat,
    decimal JarakKm, int? TambangSen, int? MasaMenungguSaat = null, string? KaedahBayaran = null, string? NoKpPemandu = null);

/// <summary>A taxi / hire-car permit category (master data, group TEKSI).</summary>
public sealed record KategoriTeksi(string Kod, string Nama, string ModKod);

public sealed record KenderaanTeksi
{
    public string NoPendaftaran { get; init; } = "";
    public string Kategori { get; init; } = "";
    public string SyarikatId { get; init; } = "";
    public string? NamaSyarikat { get; init; }
    public Guid? PemanduId { get; init; }
    public string? NamaPemandu { get; init; }
    public string? StatusPsv { get; init; }
    public DateOnly? PsvLuput { get; init; }
    public double? Latitud { get; init; }
    public double? Longitud { get; init; }
    public double? KelajuanKmj { get; init; }
    public DateTimeOffset? MasaKedudukan { get; init; }
    public string StatusGps { get; init; } = "";
    public string? NegeriKod { get; init; }
    public string? Negeri { get; init; }
    public string? Daerah { get; init; }
    public string? NoPermit { get; init; }
    public DateOnly? PermitLuput { get; init; }
    public string StatusPermit { get; init; } = "";
    public DateOnly? PuspakomLuput { get; init; }
    public string StatusPuspakom { get; init; } = "";
    public int PerjalananHariIni { get; init; }
    public decimal KmHariIni { get; init; }
    public long TambangHariIniSen { get; init; }
    public int AmaranHariIni { get; init; }
    public string? AmaranTerakhirJenis { get; init; }
    public string? AmaranTerakhirMesej { get; init; }
    public long? AmaranTerakhirId { get; init; }
}

public sealed record RingkasanTeksi(int Jumlah, int Teksi, int KeretaSewa, int GpsAktif, double? PeratusGpsAktif, int PsvSah,
    int PerjalananHariIni, long TambangHariIniSen, int AmaranHariIni, int KenderaanBeramaran);

public sealed record PerjalananSewa
{
    public long Id { get; init; }
    public string Modul { get; init; } = "";
    public string Sumber { get; init; } = "";
    public string Rujukan { get; init; } = "";
    public string NoPendaftaran { get; init; } = "";
    public string SyarikatId { get; init; } = "";
    public string? NamaSyarikat { get; init; }
    public string? Kategori { get; init; }
    public Guid? PemanduId { get; init; }
    public string? NamaPemandu { get; init; }
    public DateTimeOffset Mula { get; init; }
    public DateTimeOffset Tamat { get; init; }
    public decimal JarakDilaporKm { get; init; }
    public decimal? JarakGpsKm { get; init; }
    public int? TambangSen { get; init; }
    public int? TambangJangkaanSen { get; init; }
    public string? KaedahBayaran { get; init; }
    public int? BilanganPenumpang { get; init; }
    public string? NegeriMula { get; init; }
    public string? DaerahMula { get; init; }
    public string? NegeriTamat { get; init; }
    public string? DaerahTamat { get; init; }
    public bool AdaLaluan { get; init; }
    public bool TambangBerlebihan { get; init; }
    public bool JarakTidakSepadan { get; init; }
    public bool PemanduTidakSah { get; init; }
    public bool EvpTidakSah { get; init; }
}

public sealed record RingkasanPerjalanan(int Perjalanan, decimal Km, long TambangSen, int Kenderaan, int Pemandu,
    int TambangBerlebihan, int JarakTidakSepadan, int PemanduTidakSah, int EvpTidakSah);

public sealed record TarifTeksi
{
    public int Id { get; init; }
    public string KategoriPermit { get; init; } = "";
    public string? NamaKategori { get; init; }
    public string? NegeriKod { get; init; }
    public string? Negeri { get; init; }
    public int TambangPermulaanSen { get; init; }
    public decimal KmTermasuk { get; init; }
    public int SenPerKm { get; init; }
    public int SenPerMinitMenunggu { get; init; }
    public int SurcajMalamPeratus { get; init; }
    public DateOnly SahDari { get; init; }
    public string DikemasKiniOleh { get; init; } = "";
    public DateTimeOffset DikemasKiniPada { get; init; }
    public string? Catatan { get; init; }

    /// <summary>SEMASA (in force today), AKAN_DATANG (starts later) or LAMA (replaced by a newer version).</summary>
    public string Status { get; init; } = "";
}

public sealed record TarifMasuk(string KategoriPermit, string? NegeriKod, int TambangPermulaanSen, decimal KmTermasuk, int SenPerKm,
    int SenPerMinitMenunggu, int SurcajMalamPeratus, DateOnly? SahDari, string? Catatan = null);

public sealed record Kawasan(string Kod, string Jenis, string Nama, string? NegeriKod, double LuasKm2, string Sumber, DateTimeOffset DikemasKiniPada);

public sealed record LaporanKawasanBaris
{
    public string? Kod { get; init; }
    public string Nama { get; init; } = "";
    public int Perjalanan { get; init; }
    public decimal Km { get; init; }
    public long TambangSen { get; init; }
    public int Kenderaan { get; init; }
    public int PerjalananBerbendera { get; init; }
    public long TitikGps { get; init; }
    public int KenderaanAktifKini { get; init; }
}

public sealed record NotifikasiTeksi
{
    public long Id { get; init; }
    public string Modul { get; init; } = "";
    public string NoPendaftaran { get; init; } = "";
    public string SyarikatId { get; init; } = "";
    public string? NamaSyarikat { get; init; }
    public string Mesej { get; init; } = "";
    public long? AmaranId { get; init; }
    public long? PerjalananId { get; init; }
    public string DihantarOleh { get; init; } = "";
    public DateTimeOffset DihantarPada { get; init; }
    public string? DiakuiOleh { get; init; }
    public DateTimeOffset? DiakuiPada { get; init; }
}

public sealed record NotifikasiTeksiMasuk(string NoPendaftaran, string Mesej, long? AmaranId = null, long? PerjalananId = null);

/// <summary>
/// Mod Teksi &amp; Kereta Sewa (SF-TEK): meter trips from telematics providers with tariff and GPS distance checks, the
/// taxi / hire car repository, trip lists for both TEK and EH, tariffs, the state / district report ("rekod GPS
/// mengikut daerah/negeri") and notices to operators. Overspeed, harsh driving, fatigue and zone alerts come from the
/// Telematik Berpusat trigger engine like every other mode.
/// </summary>
public static class TeksiEndpoints
{
    /// <summary>Taxi and hire car vehicles: their permit class, or a taxi / hire car mode with no class yet.</summary>
    internal const string SyaratTeksi = """
        (k.kategori_permit IN (SELECT kod FROM teras.kategori_permit WHERE kumpulan = 'TEKSI') OR (k.kategori_permit IS NULL AND k.mod_kod IN ('TEKSI', 'KERETA_SEWA')))
        """;

    public static IEndpointRouteBuilder MapTeksi(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/teksi").WithTags("Mod Teksi & Kereta Sewa");
        g.MapPost("/perjalanan", TerimaMeter).RequireAuthorization(Polisi.HantarTelematik);

        var baca = g.MapGroup("").RequireAuthorization(Polisi.PemantauanTelematik);
        baca.MapGet("/kenderaan", SenaraiKenderaan);
        baca.MapGet("/perjalanan", SenaraiPerjalanan);
        baca.MapGet("/tarif", SenaraiTarif);
        baca.MapGet("/tarif/kira", KiraTambang);
        baca.MapGet("/kategori", SenaraiKategori);
        baca.MapGet("/kawasan", SenaraiKawasan);
        baca.MapGet("/kawasan/laporan", LaporanKawasan);
        baca.MapGet("/notifikasi", SenaraiNotifikasi);

        var urus = g.MapGroup("").RequireAuthorization(Polisi.UrusTeksi);
        urus.MapPut("/tarif", SimpanTarif);
        urus.MapDelete("/tarif/{id:int}", PadamTarif);
        urus.MapPost("/notifikasi", HantarNotifikasi);

        g.MapPost("/notifikasi/{id:long}/akui", AkuiNotifikasi).RequireAuthorization(Polisi.Pengendali);
        return app;
    }

    /// <summary>States and districts: GeoJSON import and delete (Modul Pentadbiran).</summary>
    public static RouteGroupBuilder MapPentadbiranKawasan(this RouteGroupBuilder admin)
    {
        admin.MapPut("/kawasan", ImportKawasan);
        admin.MapDelete("/kawasan/{kod}", PadamKawasan);
        return admin;
    }

    // ------------------------------------------------------------------ meter intake

    private static async Task<IResult> TerimaMeter(List<PerjalananMeterMasuk> masuk, ClaimsPrincipal user, NpgsqlDataSource db, TimeProvider masa, CancellationToken ct)
    {
        if (masuk is not { Count: > 0 and <= PemprosesPerjalanan.MaksItem })
            return BasEndpoints.Ralat("perjalanan", $"Hantar 1 hingga {PemprosesPerjalanan.MaksItem} perjalanan.");
        var kini = masa.GetUtcNow();
        var senarai = new List<(int, PerjalananMasuk)>();
        var ralat = new List<RalatItem>();
        var (kaedahSah, semak) = await PemprosesPerjalanan.SemakanMasukAsync(db, ct);
        foreach (var (m, i) in masuk.Select((m, i) => (m, i)))
        {
            var p = PemprosesPerjalanan.Normalkan(new PerjalananMasuk(m.Rujukan, m.NoPendaftaran, m.Mula, m.Tamat, m.LatitudMula, m.LongitudMula,
                m.LatitudTamat, m.LongitudTamat, m.JarakKm, m.TambangSen, m.MasaMenungguSaat, m.KaedahBayaran, m.NoKpPemandu));
            var r = PemprosesPerjalanan.Sahkan(p, kini, kaedahSah, semak);
            if (r.Count > 0) ralat.Add(new RalatItem(i, m.Rujukan, r)); else senarai.Add((i, p));
        }
        await using var conn = await db.OpenConnectionAsync(ct);
        var sumber = await PemprosesTelematik.SumberAsync(conn, user.FindFirstValue("azp") ?? user.FindFirstValue("client_id"), ct);
        // Taxi and hire-car permit categories are master data (Pentadbiran > Rujukan, group TEKSI).
        var kodTeksi = (await conn.QueryAsync<string>(new CommandDefinition(
            "SELECT kod FROM teras.kategori_permit WHERE kumpulan = 'TEKSI'", cancellationToken: ct))).ToHashSet();
        await using var tx = await conn.BeginTransactionAsync(ct);
        var h = await PemprosesPerjalanan.SimpanAsync(conn, tx, "TEK", sumber, senarai,
            (_, mod, kat) => mod is "TEKSI" or "KERETA_SEWA" || (kat is not null && kodTeksi.Contains(kat))
                ? null : "Kenderaan ini bukan teksi atau kereta sewa.", kini, ct);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(h with { Ditolak = h.Ditolak + ralat.Count, Ralat = [.. ralat, .. h.Ralat] });
    }

    // ------------------------------------------------------------------ repository

    private static async Task<IResult> SenaraiKenderaan(string? syarikat, string? kategori, string? negeri, string? gps, bool? amaran, string? carian,
        ClaimsPrincipal user, NpgsqlDataSource db, TimeProvider masa, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, syarikat, out var skop)) return TypedResults.Forbid();
        await using var conn = await db.OpenConnectionAsync(ct);
        var p = await ParameterSistem.BacaAsync(conn, ct);
        var minitAktif = p.GetValueOrDefault(KunciParameter.MinitAktif, 15);
        var hariAmaran = p.GetValueOrDefault(KunciParameterBas.HariAmaranTamat, 30);
        var kini = masa.GetUtcNow();
        var hari = PenilaiOperasi.TarikhTempatan(kini);
        var mulaHari = new DateTimeOffset(hari.ToDateTime(TimeOnly.MinValue), PenilaiOperasi.OffsetMalaysia);

        var semua = (await conn.QueryAsync<KenderaanTeksi>(new CommandDefinition($"""
            WITH k AS (
                SELECT k.* FROM teras.kenderaan k
                WHERE k.aktif AND {SyaratTeksi} AND (@Skop::text IS NULL OR k.syarikat_id = @Skop)
            ), terkini AS (
                SELECT DISTINCT ON (d.no_pendaftaran) d.no_pendaftaran, d.masa, ST_Y(d.lokasi::geometry) AS lat, ST_X(d.lokasi::geometry) AS lon, d.kelajuan_kmj
                FROM telematik.kedudukan d JOIN k ON k.no_pendaftaran = d.no_pendaftaran
                WHERE d.masa > @Kini - INTERVAL '1 day' AND d.masa <= @Kini + INTERVAL '5 minutes'
                ORDER BY d.no_pendaftaran, d.masa DESC
            ), trip AS (
                SELECT no_pendaftaran, count(*)::int AS n, sum(jarak_dilapor_km) AS km, sum(COALESCE(tambang_sen, 0))::bigint AS sen
                FROM teksi.perjalanan WHERE mula >= @MulaHari AND no_pendaftaran IN (SELECT no_pendaftaran FROM k) GROUP BY no_pendaftaran
            )
            SELECT k.no_pendaftaran AS NoPendaftaran,
                   COALESCE(k.kategori_permit, CASE WHEN k.mod_kod = 'KERETA_SEWA' THEN 'KS' ELSE 'TB' END) AS Kategori,
                   k.syarikat_id AS SyarikatId, s.nama AS NamaSyarikat,
                   pm.id AS PemanduId, pm.nama AS NamaPemandu, psv.status AS StatusPsv, psv.tarikh_luput AS PsvLuput,
                   tk.lat AS Latitud, tk.lon AS Longitud, tk.kelajuan_kmj::float8 AS KelajuanKmj, tk.masa AS MasaKedudukan,
                   CASE WHEN tk.masa IS NULL THEN 'TIADA' WHEN tk.masa > @Kini - make_interval(mins => @MinitAktif) THEN 'AKTIF' ELSE 'TIDAK_AKTIF' END AS StatusGps,
                   kw.negeri_kod AS NegeriKod, n.nama AS Negeri, dr.nama AS Daerah,
                   k.no_permit AS NoPermit, k.permit_luput AS PermitLuput,
                   CASE WHEN k.permit_luput IS NULL THEN 'TIADA_REKOD' WHEN k.permit_luput < @Hari THEN 'TAMAT'
                        WHEN k.permit_luput < @Hari + @HariAmaran THEN 'HAMPIR_TAMAT' ELSE 'SAH' END AS StatusPermit,
                   k.puspakom_luput AS PuspakomLuput,
                   CASE WHEN k.puspakom_keputusan = 'GAGAL' THEN 'GAGAL' WHEN k.puspakom_luput IS NULL THEN 'TIADA_REKOD'
                        WHEN k.puspakom_luput < @Hari THEN 'TAMAT' WHEN k.puspakom_luput < @Hari + @HariAmaran THEN 'HAMPIR_TAMAT' ELSE 'SAH' END AS StatusPuspakom,
                   COALESCE(trip.n, 0) AS PerjalananHariIni, COALESCE(trip.km, 0) AS KmHariIni, COALESCE(trip.sen, 0) AS TambangHariIniSen,
                   COALESCE(a.bilangan, 0) AS AmaranHariIni, a.jenis AS AmaranTerakhirJenis, a.mesej AS AmaranTerakhirMesej, a.id AS AmaranTerakhirId
            FROM k
            JOIN teras.syarikat s ON s.id = k.syarikat_id
            LEFT JOIN pemandu.penugasan pg ON pg.no_pendaftaran = k.no_pendaftaran AND pg.tamat IS NULL
            LEFT JOIN pemandu.pemandu pm ON pm.id = pg.pemandu_id
            LEFT JOIN LATERAL (SELECT l.status, l.tarikh_luput FROM pemandu.lesen l WHERE l.pemandu_id = pm.id AND l.jenis = 'PSV'
                               ORDER BY l.tarikh_luput DESC NULLS LAST LIMIT 1) psv ON true
            LEFT JOIN terkini tk ON tk.no_pendaftaran = k.no_pendaftaran
            LEFT JOIN LATERAL (SELECT * FROM teras.kawasan_bagi(tk.lon, tk.lat) WHERE tk.lon IS NOT NULL) kw ON true
            LEFT JOIN teras.kawasan n ON n.kod = kw.negeri_kod
            LEFT JOIN teras.kawasan dr ON dr.kod = kw.daerah_kod
            LEFT JOIN trip ON trip.no_pendaftaran = k.no_pendaftaran
            LEFT JOIN LATERAL (SELECT x.id, x.jenis, x.mesej, count(*) OVER ()::int AS bilangan FROM telematik.amaran x
                               WHERE x.no_pendaftaran = k.no_pendaftaran AND x.masa >= @MulaHari
                               ORDER BY x.masa DESC LIMIT 1) a ON true
            ORDER BY COALESCE(a.bilangan, 0) DESC, k.no_pendaftaran
            LIMIT 5000
            """, new { Skop = skop, Kini = kini.UtcDateTime, Hari = hari, HariAmaran = hariAmaran, MinitAktif = minitAktif, MulaHari = mulaHari.UtcDateTime },
            cancellationToken: ct))).ToList();

        var gpsAktif = semua.Count(k => k.StatusGps == "AKTIF");
        var modKategori = (await conn.QueryAsync<(string Kod, string Mod)>(new CommandDefinition(
            "SELECT kod, mod_kod FROM teras.kategori_permit WHERE kumpulan = 'TEKSI'", cancellationToken: ct))).ToDictionary(x => x.Kod, x => x.Mod);
        var keretaSewa = semua.Count(k => modKategori.GetValueOrDefault(k.Kategori) == "KERETA_SEWA");
        var ringkasan = new RingkasanTeksi(semua.Count, semua.Count - keretaSewa, keretaSewa,
            gpsAktif, semua.Count == 0 ? null : Math.Round(100.0 * gpsAktif / semua.Count, 1), semua.Count(k => k.StatusPsv == "SAH"),
            semua.Sum(k => k.PerjalananHariIni), semua.Sum(k => k.TambangHariIniSen), semua.Sum(k => k.AmaranHariIni), semua.Count(k => k.AmaranHariIni > 0));

        var c = RujukanEndpoints.Kosong(carian)?.ToUpperInvariant();
        var tapis = semua.Where(k =>
            (RujukanEndpoints.Kosong(kategori) is not { } kt || k.Kategori.Equals(kt, StringComparison.OrdinalIgnoreCase))
            && (RujukanEndpoints.Kosong(negeri) is not { } ng || string.Equals(k.NegeriKod, ng, StringComparison.OrdinalIgnoreCase))
            && (RujukanEndpoints.Kosong(gps) is not { } gp || k.StatusGps.Equals(gp, StringComparison.OrdinalIgnoreCase))
            && (amaran != true || k.AmaranHariIni > 0)
            && (c is null || k.NoPendaftaran.Contains(c, StringComparison.Ordinal) || k.SyarikatId.Contains(c, StringComparison.Ordinal)
                || (k.NamaSyarikat?.Contains(c, StringComparison.OrdinalIgnoreCase) ?? false) || (k.NamaPemandu?.Contains(c, StringComparison.OrdinalIgnoreCase) ?? false)))
            .ToList();
        return TypedResults.Ok(new { ringkasan, kenderaan = tapis });
    }

    // ------------------------------------------------------------------ trips (TEK and EH)

    private static bool JulatTarikh(DateOnly? dari, DateOnly? hingga, DateOnly hariIni, int maksHari, out DateOnly d, out DateOnly h)
    {
        h = hingga ?? hariIni;
        d = dari ?? h;
        return d <= h && h.DayNumber - d.DayNumber < maksHari;
    }

    private static async Task<IResult> SenaraiPerjalanan(string? modul, DateOnly? dari, DateOnly? hingga, string? syarikat, string? no, string? negeri,
        string? daerah, string? bendera, Guid? pemandu, ClaimsPrincipal user, NpgsqlDataSource db, TimeProvider masa, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, syarikat, out var skop)) return TypedResults.Forbid();
        var m = (RujukanEndpoints.Kosong(modul) ?? "TEK").ToUpperInvariant();
        if (m is not ("TEK" or "EH")) return BasEndpoints.Ralat("modul", "Modul mesti TEK atau EH.");
        var maksHari = await HariMaksLaporanAsync(db, ct);
        if (!JulatTarikh(dari, hingga, PenilaiOperasi.TarikhTempatan(masa.GetUtcNow()), maksHari, out var d, out var h))
            return BasEndpoints.Ralat("dari", $"Julat tarikh tidak sah (maksimum {maksHari} hari).");
        var b = RujukanEndpoints.Kosong(bendera)?.ToUpperInvariant();
        if (b is not (null or "TAMBANG" or "JARAK" or "PEMANDU" or "EVP" or "SEMUA")) return BasEndpoints.Ralat("bendera", "Bendera tidak sah.");

        // For EH an operator sees the trips made on its own platform; vehicles may belong to another platform.
        await using var conn = await db.OpenConnectionAsync(ct);
        var param = new
        {
            Modul = m,
            Dari = new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), PenilaiOperasi.OffsetMalaysia).UtcDateTime,
            Hingga = new DateTimeOffset(h.AddDays(1).ToDateTime(TimeOnly.MinValue), PenilaiOperasi.OffsetMalaysia).UtcDateTime,
            Skop = skop,
            No = RujukanEndpoints.Kosong(no) is { } x ? RujukanEndpoints.NormalkanNoPendaftaran(x) : null,
            Negeri = RujukanEndpoints.Kosong(negeri)?.ToUpperInvariant(),
            Daerah = RujukanEndpoints.Kosong(daerah)?.ToUpperInvariant(),
            Bendera = b,
            Pemandu = pemandu,
        };
        const string Tapis = """
            p.modul = @Modul AND p.mula >= @Dari AND p.mula < @Hingga
              AND (@Skop::text IS NULL OR p.syarikat_id = @Skop OR (p.modul = 'EH' AND p.sumber IN (SELECT klien_id FROM ehailing.platform WHERE syarikat_id = @Skop)))
              AND (@No::text IS NULL OR p.no_pendaftaran = @No)
              AND (@Negeri::text IS NULL OR p.negeri_mula = @Negeri OR p.negeri_tamat = @Negeri)
              AND (@Daerah::text IS NULL OR p.daerah_mula = @Daerah OR p.daerah_tamat = @Daerah)
              AND (@Pemandu::uuid IS NULL OR p.pemandu_id = @Pemandu)
              AND (@Bendera::text IS NULL
                   OR (@Bendera = 'TAMBANG' AND p.tambang_berlebihan) OR (@Bendera = 'JARAK' AND p.jarak_tidak_sepadan)
                   OR (@Bendera = 'PEMANDU' AND p.pemandu_tidak_sah) OR (@Bendera = 'EVP' AND p.evp_tidak_sah)
                   OR (@Bendera = 'SEMUA' AND (p.tambang_berlebihan OR p.jarak_tidak_sepadan OR p.pemandu_tidak_sah OR p.evp_tidak_sah)))
            """;
        var ringkasan = await conn.QuerySingleAsync<RingkasanPerjalanan>(new CommandDefinition($"""
            SELECT count(*)::int AS Perjalanan, COALESCE(sum(p.jarak_dilapor_km), 0) AS Km, COALESCE(sum(p.tambang_sen), 0)::bigint AS TambangSen,
                   count(DISTINCT p.no_pendaftaran)::int AS Kenderaan, count(DISTINCT p.pemandu_id)::int AS Pemandu,
                   count(*) FILTER (WHERE p.tambang_berlebihan)::int AS TambangBerlebihan, count(*) FILTER (WHERE p.jarak_tidak_sepadan)::int AS JarakTidakSepadan,
                   count(*) FILTER (WHERE p.pemandu_tidak_sah)::int AS PemanduTidakSah, count(*) FILTER (WHERE p.evp_tidak_sah)::int AS EvpTidakSah
            FROM teksi.perjalanan p WHERE {Tapis}
            """, param, cancellationToken: ct));
        var baris = await conn.QueryAsync<PerjalananSewa>(new CommandDefinition($"""
            SELECT p.id AS Id, p.modul AS Modul, p.sumber AS Sumber, p.rujukan_sumber AS Rujukan, p.no_pendaftaran AS NoPendaftaran,
                   p.syarikat_id AS SyarikatId, s.nama AS NamaSyarikat, p.kategori_permit AS Kategori, p.pemandu_id AS PemanduId, pm.nama AS NamaPemandu,
                   p.mula AS Mula, p.tamat AS Tamat, p.jarak_dilapor_km AS JarakDilaporKm, p.jarak_gps_km AS JarakGpsKm, p.tambang_sen AS TambangSen,
                   p.tambang_jangkaan_sen AS TambangJangkaanSen, p.kaedah_bayaran AS KaedahBayaran, p.bilangan_penumpang AS BilanganPenumpang,
                   nm.nama AS NegeriMula, dm.nama AS DaerahMula, nt.nama AS NegeriTamat, dt.nama AS DaerahTamat, (p.laluan IS NOT NULL) AS AdaLaluan,
                   p.tambang_berlebihan AS TambangBerlebihan, p.jarak_tidak_sepadan AS JarakTidakSepadan,
                   p.pemandu_tidak_sah AS PemanduTidakSah, p.evp_tidak_sah AS EvpTidakSah
            FROM teksi.perjalanan p
            JOIN teras.syarikat s ON s.id = p.syarikat_id
            LEFT JOIN pemandu.pemandu pm ON pm.id = p.pemandu_id
            LEFT JOIN teras.kawasan nm ON nm.kod = p.negeri_mula
            LEFT JOIN teras.kawasan dm ON dm.kod = p.daerah_mula
            LEFT JOIN teras.kawasan nt ON nt.kod = p.negeri_tamat
            LEFT JOIN teras.kawasan dt ON dt.kod = p.daerah_tamat
            WHERE {Tapis}
            ORDER BY p.mula DESC LIMIT 1000
            """, param, cancellationToken: ct));
        return TypedResults.Ok(new { ringkasan, perjalanan = baris });
    }

    // ------------------------------------------------------------------ tariffs

    private static async Task<IResult> SenaraiTarif(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<TarifTeksi>(new CommandDefinition("""
            SELECT t.id AS Id, t.kategori_permit AS KategoriPermit, kp.nama AS NamaKategori, t.negeri_kod AS NegeriKod, n.nama AS Negeri,
                   t.tambang_permulaan_sen AS TambangPermulaanSen, t.km_termasuk AS KmTermasuk, t.sen_per_km AS SenPerKm,
                   t.sen_per_minit_menunggu AS SenPerMinitMenunggu, t.surcaj_malam_peratus::int AS SurcajMalamPeratus, t.sah_dari AS SahDari,
                   t.dikemas_kini_oleh AS DikemasKiniOleh, t.dikemas_kini_pada AS DikemasKiniPada, t.catatan AS Catatan,
                   CASE WHEN t.sah_dari > (now() AT TIME ZONE 'Asia/Kuala_Lumpur')::date THEN 'AKAN_DATANG'
                        WHEN EXISTS (SELECT 1 FROM teksi.tarif_semasa s WHERE s.id = t.id) THEN 'SEMASA' ELSE 'LAMA' END AS Status
            FROM teksi.tarif t JOIN teras.kategori_permit kp ON kp.kod = t.kategori_permit LEFT JOIN teras.kawasan n ON n.kod = t.negeri_kod
            ORDER BY t.kategori_permit, t.negeri_kod NULLS FIRST, t.sah_dari DESC
            """, cancellationToken: ct)));
    }

    /// <summary>Fare estimate for the tariff screen and complaint handling: what the meter should have shown.</summary>
    private static async Task<int> HariMaksLaporanAsync(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return Math.Max(1, (await ParameterSistem.BacaAsync(conn, ct)).GetValueOrDefault(KunciParameterTek.HariMaksLaporan, 31));
    }

    private static async Task<List<KategoriTeksi>> SenaraiKategori(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<KategoriTeksi>(new CommandDefinition(
            "SELECT kod AS Kod, nama AS Nama, mod_kod AS ModKod FROM teras.kategori_permit WHERE kumpulan = 'TEKSI' ORDER BY kod",
            cancellationToken: ct))).ToList();
    }

    private static async Task<IResult> KiraTambang(string kategori, decimal km, int? minitMenunggu, DateTimeOffset? masa, string? negeri,
        NpgsqlDataSource db, TimeProvider jam, CancellationToken ct)
    {
        if (km is < 0 or > 2000) return BasEndpoints.Ralat("km", "Jarak mesti antara 0 dan 2000 km.");
        await using var conn = await db.OpenConnectionAsync(ct);
        var m = masa ?? jam.GetUtcNow();
        var tarif = (await conn.QuerySingleOrDefaultAsync<BarisTarif>(new CommandDefinition("""
            SELECT tambang_permulaan_sen AS TambangPermulaanSen, km_termasuk AS KmTermasuk, sen_per_km AS SenPerKm,
                   sen_per_minit_menunggu AS SenPerMinitMenunggu, surcaj_malam_peratus::int AS SurcajMalamPeratus, id AS Id
            FROM teksi.tarif_pada(@kategori, @negeri, @tarikh)
            """, new
        {
            kategori = kategori.ToUpperInvariant(),
            negeri = RujukanEndpoints.Kosong(negeri)?.ToUpperInvariant(),
            tarikh = PenilaiOperasi.TarikhTempatan(m)
        }, cancellationToken: ct)))?.Tarif;
        if (tarif is null) return TypedResults.NotFound();
        var t = await PemprosesPerjalanan.TetapanAsync(conn, null, ct);
        var sen = KalkulatorTambang.Kira(tarif, km, Math.Max(0, minitMenunggu ?? 0) * 60, m, t.MalamMulaJam, t.MalamTamatJam, t.BundarSen);
        var malam = KalkulatorTambang.Malam(PenilaiOperasi.Tempatan(m).Hour, t.MalamMulaJam, t.MalamTamatJam);
        return TypedResults.Ok(new { tambangSen = sen, surcajMalam = malam, had = sen * (100 + t.ToleransiTambangPeratus) / 100, tarifId = tarif.Id });
    }

    private static async Task<bool> TarifDikunciAsync(NpgsqlConnection conn, CancellationToken ct) =>
        (await ParameterSistem.BacaAsync(conn, ct)).GetValueOrDefault(KunciParameterTek.KunciTarifLalu, 1) == 1;

    private static async Task<IResult> SimpanTarif(TarifMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, TimeProvider jam, CancellationToken ct)
    {
        var kat = (masuk.KategoriPermit ?? "").Trim().ToUpperInvariant();
        var negeri = RujukanEndpoints.Kosong(masuk.NegeriKod)?.ToUpperInvariant();
        var ralat = new Dictionary<string, string[]>();
        if (masuk.TambangPermulaanSen is < 0 or > 10000) ralat["tambangPermulaanSen"] = ["Tambang permulaan mesti 0 hingga 10000 sen."];
        if (masuk.KmTermasuk is < 0 or > 50) ralat["kmTermasuk"] = ["Km termasuk mesti 0 hingga 50."];
        if (masuk.SenPerKm is < 0 or > 2000) ralat["senPerKm"] = ["Kadar sen per km mesti 0 hingga 2000."];
        if (masuk.SenPerMinitMenunggu is < 0 or > 500) ralat["senPerMinitMenunggu"] = ["Kadar menunggu mesti 0 hingga 500 sen seminit."];
        if (masuk.SurcajMalamPeratus is < 0 or > 200) ralat["surcajMalamPeratus"] = ["Surcaj malam mesti 0 hingga 200%."];
        if (masuk.Catatan?.Length > 500) ralat["catatan"] = ["Catatan maksimum 500 aksara."];
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);

        await using var conn = await db.OpenConnectionAsync(ct);
        var hariIni = PenilaiOperasi.TarikhTempatan(jam.GetUtcNow());
        var sahDari = masuk.SahDari ?? hariIni;
        if (await TarifDikunciAsync(conn, ct))
        {
            // History stays as it was: a version already in force is not changed, and a new version cannot start in the past.
            if (sahDari < hariIni)
                return BasEndpoints.Ralat("sahDari", "Tarikh sah tidak boleh lebih awal daripada hari ini. Tarif lalu dikunci (Parameter sistem tek.kunci_tarif_lalu).");
            if (sahDari == hariIni && await conn.ExecuteScalarAsync<bool>(new CommandDefinition("""
                    SELECT EXISTS (SELECT 1 FROM teksi.tarif WHERE kategori_permit = @kat AND COALESCE(negeri_kod, '') = COALESCE(@negeri, '') AND sah_dari = @sahDari)
                    """, new { kat, negeri, sahDari }, cancellationToken: ct)))
                return BasEndpoints.Ralat("sahDari", "Tarif ini sudah berkuat kuasa hari ini dan tidak boleh diubah. Masukkan versi baharu dengan tarikh sah akan datang.");
        }
        if (!await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT EXISTS (SELECT 1 FROM teras.kategori_permit WHERE kod = @kat AND kumpulan = 'TEKSI')", new { kat }, cancellationToken: ct)))
            return BasEndpoints.Ralat("kategoriPermit", "Kategori permit teksi / kereta sewa tidak dijumpai.");
        if (negeri is not null && !await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT EXISTS (SELECT 1 FROM teras.kawasan WHERE kod = @negeri AND jenis = 'NEGERI')", new { negeri }, cancellationToken: ct)))
            return BasEndpoints.Ralat("negeriKod", "Negeri tidak dijumpai. Import sempadan negeri dahulu.");
        await using var tx = await conn.BeginTransactionAsync(ct);
        var id = await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
            INSERT INTO teksi.tarif (kategori_permit, negeri_kod, tambang_permulaan_sen, km_termasuk, sen_per_km, sen_per_minit_menunggu,
                                     surcaj_malam_peratus, sah_dari, catatan, dikemas_kini_oleh)
            VALUES (@kat, @negeri, @TambangPermulaanSen, @KmTermasuk, @SenPerKm, @SenPerMinitMenunggu, @SurcajMalamPeratus, @sahDari, @catatan, @oleh)
            ON CONFLICT (kategori_permit, COALESCE(negeri_kod, ''), sah_dari) DO UPDATE SET
                tambang_permulaan_sen = EXCLUDED.tambang_permulaan_sen, km_termasuk = EXCLUDED.km_termasuk, sen_per_km = EXCLUDED.sen_per_km,
                sen_per_minit_menunggu = EXCLUDED.sen_per_minit_menunggu, surcaj_malam_peratus = EXCLUDED.surcaj_malam_peratus,
                catatan = EXCLUDED.catatan, dikemas_kini_oleh = EXCLUDED.dikemas_kini_oleh, dikemas_kini_pada = now()
            RETURNING id
            """, new
        {
            kat,
            negeri,
            masuk.TambangPermulaanSen,
            masuk.KmTermasuk,
            masuk.SenPerKm,
            masuk.SenPerMinitMenunggu,
            masuk.SurcajMalamPeratus,
            sahDari,
            catatan = RujukanEndpoints.Kosong(masuk.Catatan),
            oleh = JejakAudit.Pelaku(user)
        }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAuditTek.TarifDisimpan, $"{kat}/{negeri ?? "SEMUA"}", masuk, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(new { id });
    }

    private static async Task<IResult> PadamTarif(int id, NpgsqlDataSource db, JejakAudit audit, TimeProvider jam, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var sahDari = await conn.ExecuteScalarAsync<DateOnly?>(new CommandDefinition("SELECT sah_dari FROM teksi.tarif WHERE id = @id", new { id }, cancellationToken: ct));
        if (sahDari is null) return TypedResults.NotFound();
        if (sahDari <= PenilaiOperasi.TarikhTempatan(jam.GetUtcNow()) && await TarifDikunciAsync(conn, ct))
            return BasEndpoints.Ralat("tarif", "Tarif yang sudah berkuat kuasa tidak boleh dipadam (Parameter sistem tek.kunci_tarif_lalu). Masukkan versi baharu untuk menggantikannya.");
        await using var tx = await conn.BeginTransactionAsync(ct);
        var kat = await conn.ExecuteScalarAsync<string?>(new CommandDefinition("DELETE FROM teksi.tarif WHERE id = @id RETURNING kategori_permit", new { id }, tx, cancellationToken: ct));
        if (kat is null) return TypedResults.NotFound();
        await audit.RekodAsync(TindakanAuditTek.TarifDipadam, id.ToString(CultureInfo.InvariantCulture), new { kat }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    // ------------------------------------------------------------------ states and districts

    private static async Task<IResult> SenaraiKawasan(string? format, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        if (string.Equals(format, "geojson", StringComparison.OrdinalIgnoreCase))
        {
            var json = await conn.ExecuteScalarAsync<string>(new CommandDefinition("""
                SELECT json_build_object('type', 'FeatureCollection', 'features', COALESCE(json_agg(json_build_object(
                    'type', 'Feature', 'geometry', ST_AsGeoJSON(ST_SimplifyPreserveTopology(sempadan, 0.002), 5)::json,
                    'properties', json_build_object('kod', kod, 'jenis', jenis, 'nama', nama, 'negeri', negeri_kod)) ORDER BY jenis DESC, kod), '[]'::json))::text
                FROM teras.kawasan
                """, cancellationToken: ct));
            return TypedResults.Text(json!, "application/geo+json");
        }
        return TypedResults.Ok(await conn.QueryAsync<Kawasan>(new CommandDefinition("""
            SELECT kod AS Kod, jenis AS Jenis, nama AS Nama, negeri_kod AS NegeriKod, round((ST_Area(sempadan::geography) / 1e6)::numeric, 1)::float8 AS LuasKm2,
                   sumber AS Sumber, dikemas_kini_pada AS DikemasKiniPada
            FROM teras.kawasan ORDER BY COALESCE(negeri_kod, kod), jenis DESC, nama
            """, cancellationToken: ct)));
    }

    /// <summary>
    /// Imports a GeoJSON FeatureCollection of states and districts. Each feature needs properties kod, jenis (NEGERI /
    /// DAERAH), nama and, for a district, negeri (the state's kod). Existing codes are replaced; states load first.
    /// </summary>
    private static async Task<IResult> ImportKawasan(JsonElement geojson, string? sumber, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        if (geojson.ValueKind != JsonValueKind.Object || !geojson.TryGetProperty("features", out var ciri) || ciri.ValueKind != JsonValueKind.Array)
            return BasEndpoints.Ralat("geojson", "Hantar GeoJSON FeatureCollection.");
        var senarai = new List<(string Kod, string Jenis, string Nama, string? Negeri, string Geometri)>();
        var ralat = new List<string>();
        var i = 0;
        foreach (var f in ciri.EnumerateArray())
        {
            i++;
            string? Prop(string n) => f.TryGetProperty("properties", out var pr) && pr.ValueKind == JsonValueKind.Object && pr.TryGetProperty(n, out var v)
                && v.ValueKind == JsonValueKind.String ? v.GetString()?.Trim() : null;
            var kod = Prop("kod")?.ToUpperInvariant();
            var jenis = Prop("jenis")?.ToUpperInvariant();
            var nama = Prop("nama");
            var negeri = Prop("negeri")?.ToUpperInvariant();
            if (kod is null || !System.Text.RegularExpressions.Regex.IsMatch(kod, "^[A-Z0-9_-]{2,32}$")) { ralat.Add($"Ciri {i}: kod tidak sah."); continue; }
            if (jenis is not ("NEGERI" or "DAERAH")) { ralat.Add($"Ciri {i} ({kod}): jenis mesti NEGERI atau DAERAH."); continue; }
            if (nama is not { Length: >= 2 and <= 120 }) { ralat.Add($"Ciri {i} ({kod}): nama 2 hingga 120 aksara."); continue; }
            if (jenis == "DAERAH" && negeri is null) { ralat.Add($"Ciri {i} ({kod}): daerah memerlukan negeri."); continue; }
            if (!f.TryGetProperty("geometry", out var g) || g.ValueKind != JsonValueKind.Object
                || !g.TryGetProperty("type", out var gt) || gt.GetString() is not ("Polygon" or "MultiPolygon"))
            { ralat.Add($"Ciri {i} ({kod}): geometri mesti Polygon atau MultiPolygon."); continue; }
            senarai.Add((kod, jenis, nama, jenis == "DAERAH" ? negeri : null, g.GetRawText()));
        }
        if (ralat.Count > 0) return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["geojson"] = [.. ralat.Take(50)] });
        if (senarai.Count == 0) return BasEndpoints.Ralat("geojson", "Tiada ciri dalam fail.");

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            foreach (var k in senarai.OrderBy(k => k.Jenis == "NEGERI" ? 0 : 1))
            {
                await conn.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO teras.kawasan (kod, jenis, nama, negeri_kod, sempadan, sumber, dikemas_kini_oleh)
                    VALUES (@Kod, @Jenis, @Nama, @Negeri, ST_Multi(ST_CollectionExtract(ST_MakeValid(ST_SetSRID(ST_GeomFromGeoJSON(@Geometri), 4326)), 3)), @sumber, @oleh)
                    ON CONFLICT (kod) DO UPDATE SET jenis = EXCLUDED.jenis, nama = EXCLUDED.nama, negeri_kod = EXCLUDED.negeri_kod,
                        sempadan = EXCLUDED.sempadan, sumber = EXCLUDED.sumber, dikemas_kini_oleh = EXCLUDED.dikemas_kini_oleh, dikemas_kini_pada = now()
                    """, new { k.Kod, k.Jenis, k.Nama, k.Negeri, k.Geometri, sumber = RujukanEndpoints.Kosong(sumber) ?? "IMPORT", oleh = JejakAudit.Pelaku(user) },
                    tx, cancellationToken: ct));
            }
        }
        catch (PostgresException e) when (e.SqlState is PostgresErrorCodes.ForeignKeyViolation or PostgresErrorCodes.CheckViolation or "XX000" or "22023")
        {
            return BasEndpoints.Ralat("geojson", $"Import gagal: {e.MessageText}");
        }
        await audit.RekodAsync(TindakanAuditTek.KawasanDiimport, null,
            new { negeri = senarai.Count(k => k.Jenis == "NEGERI"), daerah = senarai.Count(k => k.Jenis == "DAERAH"), sumber }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(new { negeri = senarai.Count(k => k.Jenis == "NEGERI"), daerah = senarai.Count(k => k.Jenis == "DAERAH") });
    }

    private static async Task<IResult> PadamKawasan(string kod, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var n = await conn.ExecuteAsync(new CommandDefinition("DELETE FROM teras.kawasan WHERE kod = @kod", new { kod = kod.ToUpperInvariant() }, tx, cancellationToken: ct));
        if (n == 0) return TypedResults.NotFound();
        await audit.RekodAsync(TindakanAuditTek.KawasanDipadam, kod.ToUpperInvariant(), null, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// "Rekod GPS mengikut daerah/negeri": per state (or per district of one state) for TEK or EH: trips that started
    /// there, km and fares, distinct vehicles, flagged trips, GPS fixes recorded inside the area, and vehicles there now.
    /// </summary>
    private static async Task<IResult> LaporanKawasan(string? modul, DateOnly? dari, DateOnly? hingga, string? negeri, string? syarikat,
        ClaimsPrincipal user, NpgsqlDataSource db, TimeProvider masa, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, syarikat, out var skop)) return TypedResults.Forbid();
        var m = (RujukanEndpoints.Kosong(modul) ?? "TEK").ToUpperInvariant();
        if (m is not ("TEK" or "EH")) return BasEndpoints.Ralat("modul", "Modul mesti TEK atau EH.");
        var kini = masa.GetUtcNow();
        var maksHari = await HariMaksLaporanAsync(db, ct);
        if (!JulatTarikh(dari, hingga, PenilaiOperasi.TarikhTempatan(kini), maksHari, out var d, out var h))
            return BasEndpoints.Ralat("dari", $"Julat tarikh tidak sah (maksimum {maksHari} hari).");
        await using var conn = await db.OpenConnectionAsync(ct);
        var minitAktif = (await ParameterSistem.BacaAsync(conn, ct)).GetValueOrDefault(KunciParameter.MinitAktif, 15);
        var ng = RujukanEndpoints.Kosong(negeri)?.ToUpperInvariant();
        var modKenderaan = m == "EH" ? new[] { "E_HAILING" } : ["TEKSI", "KERETA_SEWA"];
        var baris = (await conn.QueryAsync<LaporanKawasanBaris>(new CommandDefinition("""
            WITH kw AS (
                SELECT kod, nama, sempadan FROM teras.kawasan
                WHERE (@Negeri::text IS NULL AND jenis = 'NEGERI') OR (jenis = 'DAERAH' AND negeri_kod = @Negeri)
            ), trip AS (
                SELECT CASE WHEN @Negeri::text IS NULL THEN p.negeri_mula ELSE p.daerah_mula END AS kod, p.*
                FROM teksi.perjalanan p
                WHERE p.modul = @Modul AND p.mula >= @Dari AND p.mula < @Hingga AND (@Negeri::text IS NULL OR p.negeri_mula = @Negeri)
                  AND (@Skop::text IS NULL OR p.syarikat_id = @Skop)
            ), kend AS (
                SELECT k.no_pendaftaran FROM teras.kenderaan k
                WHERE k.aktif AND (k.mod_kod = ANY (@ModKenderaan) OR (@Modul = 'EH' AND k.kategori_permit IN (SELECT kod FROM teras.kategori_permit WHERE kumpulan = 'EHAILING'))
                                   OR (@Modul = 'TEK' AND k.kategori_permit IN (SELECT kod FROM teras.kategori_permit WHERE kumpulan = 'TEKSI')))
                  AND (@Skop::text IS NULL OR k.syarikat_id = @Skop)
            ), titik AS (
                SELECT kw.kod, count(*) AS n FROM telematik.kedudukan d JOIN kend USING (no_pendaftaran)
                JOIN kw ON ST_Covers(kw.sempadan, d.lokasi::geometry)
                WHERE d.masa >= @Dari AND d.masa < @Hingga GROUP BY kw.kod
            ), kini AS (
                SELECT kw.kod, count(*)::int AS n FROM (
                    SELECT DISTINCT ON (d.no_pendaftaran) d.no_pendaftaran, d.lokasi FROM telematik.kedudukan d JOIN kend USING (no_pendaftaran)
                    WHERE d.masa > @Kini - make_interval(mins => @MinitAktif) AND d.masa <= @Kini + INTERVAL '5 minutes'
                    ORDER BY d.no_pendaftaran, d.masa DESC) x
                JOIN kw ON ST_Covers(kw.sempadan, x.lokasi::geometry) GROUP BY kw.kod
            )
            SELECT kw.kod AS Kod, kw.nama AS Nama, count(t.id)::int AS Perjalanan, COALESCE(sum(t.jarak_dilapor_km), 0) AS Km,
                   COALESCE(sum(t.tambang_sen), 0)::bigint AS TambangSen, count(DISTINCT t.no_pendaftaran)::int AS Kenderaan,
                   count(t.id) FILTER (WHERE t.tambang_berlebihan OR t.jarak_tidak_sepadan OR t.pemandu_tidak_sah OR t.evp_tidak_sah)::int AS PerjalananBerbendera,
                   COALESCE(max(titik.n), 0)::bigint AS TitikGps, COALESCE(max(kini.n), 0)::int AS KenderaanAktifKini
            FROM kw LEFT JOIN trip t ON t.kod = kw.kod LEFT JOIN titik ON titik.kod = kw.kod LEFT JOIN kini ON kini.kod = kw.kod
            GROUP BY kw.kod, kw.nama
            UNION ALL
            SELECT NULL, 'Di luar sempadan yang diimport', count(*)::int, COALESCE(sum(jarak_dilapor_km), 0), COALESCE(sum(tambang_sen), 0)::bigint,
                   count(DISTINCT no_pendaftaran)::int,
                   count(*) FILTER (WHERE tambang_berlebihan OR jarak_tidak_sepadan OR pemandu_tidak_sah OR evp_tidak_sah)::int, 0, 0
            FROM trip WHERE kod IS NULL
            HAVING count(*) > 0
            ORDER BY 3 DESC, 2
            """, new
        {
            Modul = m,
            Negeri = ng,
            Skop = skop,
            ModKenderaan = modKenderaan,
            Dari = new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), PenilaiOperasi.OffsetMalaysia).UtcDateTime,
            Hingga = new DateTimeOffset(h.AddDays(1).ToDateTime(TimeOnly.MinValue), PenilaiOperasi.OffsetMalaysia).UtcDateTime,
            Kini = kini.UtcDateTime,
            MinitAktif = minitAktif,
        }, cancellationToken: ct))).ToList();
        var adaKawasan = await conn.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS (SELECT 1 FROM teras.kawasan)", cancellationToken: ct));
        return TypedResults.Ok(new { modul = m, dari = d, hingga = h, negeri = ng, adaKawasan, baris });
    }

    // ------------------------------------------------------------------ notices

    private static async Task<IResult> SenaraiNotifikasi(string? syarikat, bool? semua, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, syarikat, out var skop)) return TypedResults.Forbid();
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<NotifikasiTeksi>(new CommandDefinition("""
            SELECT n.id AS Id, n.modul AS Modul, n.no_pendaftaran AS NoPendaftaran, n.syarikat_id AS SyarikatId, s.nama AS NamaSyarikat, n.mesej AS Mesej,
                   n.amaran_id AS AmaranId, n.perjalanan_id AS PerjalananId, n.dihantar_oleh AS DihantarOleh, n.dihantar_pada AS DihantarPada,
                   n.diakui_oleh AS DiakuiOleh, n.diakui_pada AS DiakuiPada
            FROM teksi.notifikasi n JOIN teras.syarikat s ON s.id = n.syarikat_id
            WHERE (@Skop::text IS NULL OR n.syarikat_id = @Skop) AND (@Semua OR n.diakui_pada IS NULL OR n.dihantar_pada > now() - INTERVAL '7 days')
            ORDER BY n.dihantar_pada DESC LIMIT 500
            """, new { Skop = skop, Semua = semua == true }, cancellationToken: ct)));
    }

    /// <summary>
    /// Notice to the operator about a vehicle. For an e-hailing trip the notice goes to the platform the trip came from,
    /// otherwise to the company that owns the vehicle.
    /// </summary>
    private static async Task<IResult> HantarNotifikasi(NotifikasiTeksiMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var mesej = masuk.Mesej?.Trim() ?? "";
        if (mesej.Length is < 5 or > 1000) return BasEndpoints.Ralat("mesej", "Mesej mesti 5 hingga 1000 aksara.");
        var no = RujukanEndpoints.NormalkanNoPendaftaran(masuk.NoPendaftaran);
        await using var conn = await db.OpenConnectionAsync(ct);
        var k = await conn.QuerySingleOrDefaultAsync<(string Syarikat, string ModKod, string? Kategori, bool KategoriEh)>(new CommandDefinition(
            "SELECT k.syarikat_id, k.mod_kod, k.kategori_permit, COALESCE(c.kumpulan = 'EHAILING', false) FROM teras.kenderaan k " +
            "LEFT JOIN teras.kategori_permit c ON c.kod = k.kategori_permit WHERE k.no_pendaftaran = @no", new { no }, cancellationToken: ct));
        if (k.Syarikat is null) return BasEndpoints.Ralat("noPendaftaran", "Kenderaan tidak dijumpai.");
        var modul = k.ModKod == "E_HAILING" || k.KategoriEh ? "EH" : "TEK";
        var syarikat = k.Syarikat;
        if (masuk.PerjalananId is { } pid)
        {
            var p = await conn.QuerySingleOrDefaultAsync<(string Modul, string Syarikat, string? Platform)>(new CommandDefinition("""
                SELECT p.modul, p.syarikat_id, pl.syarikat_id FROM teksi.perjalanan p LEFT JOIN ehailing.platform pl ON pl.klien_id = p.sumber
                WHERE p.id = @pid AND p.no_pendaftaran = @no
                """, new { pid, no }, cancellationToken: ct));
            if (p.Modul is null) return BasEndpoints.Ralat("perjalananId", "Perjalanan tidak dijumpai bagi kenderaan ini.");
            modul = p.Modul;
            syarikat = p.Platform ?? p.Syarikat;
        }
        else if (modul == "TEK" && !await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                     $"SELECT EXISTS (SELECT 1 FROM teras.kenderaan k WHERE k.no_pendaftaran = @no AND {SyaratTeksi})", new { no }, cancellationToken: ct)))
        {
            return BasEndpoints.Ralat("noPendaftaran", "Kenderaan ini bukan teksi, kereta sewa atau e-hailing.");
        }
        if (masuk.AmaranId is { } aid && !await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT EXISTS (SELECT 1 FROM telematik.amaran WHERE id = @aid AND no_pendaftaran = @no)", new { aid, no }, cancellationToken: ct)))
            return BasEndpoints.Ralat("amaranId", "Amaran tidak dijumpai bagi kenderaan ini.");

        await using var tx = await conn.BeginTransactionAsync(ct);
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO teksi.notifikasi (modul, no_pendaftaran, syarikat_id, mesej, amaran_id, perjalanan_id, dihantar_oleh)
            VALUES (@modul, @no, @syarikat, @mesej, @AmaranId, @PerjalananId, @oleh) RETURNING id
            """, new { modul, no, syarikat, mesej, masuk.AmaranId, masuk.PerjalananId, oleh = JejakAudit.Pelaku(user) }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAuditTek.NotifikasiDihantar, no, new { id, modul, syarikat, mesej }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/teksi/notifikasi/{id}", new { id });
    }

    private static async Task<IResult> AkuiNotifikasi(long id, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var n = await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE teksi.notifikasi SET diakui_oleh = @oleh, diakui_pada = now() WHERE id = @id AND syarikat_id = @syarikat AND diakui_pada IS NULL
            """, new { id, syarikat = user.SyarikatId(), oleh = JejakAudit.Pelaku(user) }, tx, cancellationToken: ct));
        if (n == 0) return TypedResults.NotFound();
        await audit.RekodAsync(TindakanAuditTek.NotifikasiDiakui, id.ToString(CultureInfo.InvariantCulture), null, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }
}

public static class TindakanAuditTek
{
    public const string TarifDisimpan = "TARIF_TEKSI_DISIMPAN";
    public const string TarifDipadam = "TARIF_TEKSI_DIPADAM";
    public const string KawasanDiimport = "KAWASAN_DIIMPORT";
    public const string KawasanDipadam = "KAWASAN_DIPADAM";
    public const string NotifikasiDihantar = "NOTIFIKASI_TEKSI_DIHANTAR";
    public const string NotifikasiDiakui = "NOTIFIKASI_TEKSI_DIAKUI";
    public const string PlatformDisimpan = "PLATFORM_EHAILING_DISIMPAN";
}
