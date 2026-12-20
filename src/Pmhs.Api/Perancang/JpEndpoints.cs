using System.Globalization;
using System.Security.Claims;
using Dapper;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Bas;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.Perancang.Gtfs;
using Pmhs.Api.Teksi;

namespace Pmhs.Api.Perancang;

public sealed record LokasiCarian(string Jenis, string? Kod, int? Id, string Nama, string? Kategori, double Latitud, double Longitud);

public sealed record HentianBerdekatan(string Kod, string Nama, string Jenis, double Latitud, double Longitud, int JarakM, bool MesraOku);

public sealed record Ketibaan(long PerjalananId, string KodLaluan, string NamaLaluan, string Destinasi, DateTimeOffset Jadual, DateTimeOffset Jangkaan,
    int LewatMinit, string Status, string? NoPendaftaran, bool Langsung, string? Mod = null, string? Warna = null, string? Platform = null);

public sealed record PapanKetibaan(string Kod, string Nama, double Latitud, double Longitud, bool MesraOku, DateTimeOffset Masa,
    IReadOnlyList<Ketibaan> Ketibaan, IReadOnlyList<NotisAwam> Notis);

public sealed record NotisAwam(int Id, string Jenis, string NamaJenis, string Tajuk, string Isi, string? TajukEn, string? IsiEn, int? LaluanId,
    string? KodLaluan, string? KodHentian, DateTimeOffset Mula, DateTimeOffset? Tamat);

public sealed record AnggaranTeksi(string Kategori, string Nama, int TambangSen, int Minit, double JarakKm);

public sealed record HasilPerancang(IReadOnlyList<Cadangan> Cadangan, IReadOnlyList<AnggaranTeksi> Teksi, IReadOnlyList<NotisAwam> Notis,
    DateTimeOffset DijanaPada, IReadOnlyList<PautanTempahan>? Tempahan = null, IReadOnlyList<string>? Atribusi = null);

/// <summary>How the public may reach the first station and leave the last one: JALAN always, TEKSI / EHAILING when jp.akses_kereta is on.</summary>
public sealed record PilihanSambungan(string Kod, string Nama, string NamaEn, string Warna);

public sealed record HentianGarisMasa(int Urutan, string Kod, string Nama, double Latitud, double Longitud, DateTimeOffset Rancang,
    DateTimeOffset Jangkaan, DateTimeOffset? Sebenar);

public sealed record GarisMasaPerjalanan(long Id, string KodLaluan, string NamaLaluan, string Status, string? NoPendaftaran, int LewatMinit,
    double? Latitud, double? Longitud, DateTimeOffset? MasaKedudukan, string? BentukGeoJson, IReadOnlyList<HentianGarisMasa> Hentian);

public sealed record StatusSuapan(int PerjalananBerjalan, int PerjalananDijadualkan, int KenderaanLangsung, DateTimeOffset? KedudukanTerkini,
    string Gtfs, string GtfsRtKedudukan, string GtfsRtPerjalanan, int SuapanJadual = 0, int PerjalananJadual = 0);

public sealed record Poi(int Id, string Nama, string Kategori, double Latitud, double Longitud, string? Alamat, bool Aktif,
    DateTimeOffset DikemasKiniPada, string DikemasKiniOleh);

public sealed record PoiMasuk(string Nama, string Kategori, double Latitud, double Longitud, string? Alamat = null, bool Aktif = true);

public sealed record NotisMasuk(string Jenis, string Tajuk, string Isi, DateTimeOffset Mula, DateTimeOffset? Tamat = null, string? KodLaluan = null,
    string? KodHentian = null, string? TajukEn = null, string? IsiEn = null);

/// <summary>
/// Journey Planner (SF-JP, proposal s.8.2): open, anonymous API v1 for the public portal, the public app and future
/// third-party journey planners ("reka bentuk API terbuka"), plus APAD screens for points of interest and notices.
/// Bus data comes from Mod Bas (stops, routes, BOP trips, live delays from telematics); rail (MRT, LRT, Monorel, ERL, KTM),
/// Rapid bus and ferries come from GTFS timetables APAD imports in Rangkaian &amp; mod (scheduled times only). Live road
/// traffic is still out of scope.
/// </summary>
public static class JpEndpoints
{
    public const string PolisiHadKadar = "jp";
    public const string NamaDokumen = "jp-v1";

    public static IEndpointRouteBuilder MapJp(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/jp/v1").WithTags("Journey Planner v1").WithGroupName(NamaDokumen).AllowAnonymous()
            .RequireRateLimiting(PolisiHadKadar);
        g.MapGet("/mod", Mod);
        g.MapGet("/sambungan", Sambungan);
        g.MapGet("/cari", Cari);
        g.MapGet("/hentian/utama", HentianUtama);
        g.MapGet("/hentian/berdekatan", Berdekatan);
        g.MapGet("/hentian/{kod}/ketibaan", PapanKetibaanAsync);
        g.MapGet("/perancang", Rancang);
        g.MapGet("/perjalanan/{id:long}", GarisMasa);
        g.MapGet("/notis", Notis);
        g.MapGet("/status", Status);

        var urus = app.MapGroup("/api/jp/urus").WithTags("Journey Planner (pengurusan)").RequireAuthorization(Polisi.UrusHentian);
        urus.MapGet("/poi", SenaraiPoi);
        urus.MapPost("/poi", CiptaPoi);
        urus.MapPut("/poi/{id:int}", KemasKiniPoi);
        urus.MapGet("/notis", SenaraiNotis);
        urus.MapPost("/notis", CiptaNotis);
        urus.MapPut("/notis/{id:int}", KemasKiniNotis);
        return app;
    }

    private static async Task<IResult> Mod(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await DataJp.ModPaparanAsync(conn, ct));
    }

    private static async Task<IResult> Sambungan(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await PilihanSambunganAsync(conn, ct));
    }

    internal static async Task<IReadOnlyList<PilihanSambungan>> PilihanSambunganAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var senarai = new List<PilihanSambungan> { new(JenisKaki.Jalan, "Jalan kaki", "Walk", "#5F6B7A") };
        var p = await ParameterSistem.BacaTetapanAsync(conn, ct);
        if (!p.Ya("jp.akses_kereta", true)) return senarai;
        foreach (var m in await DataJp.PaparanKeretaAsync(conn, ct)) senarai.Add(new PilihanSambungan(m.Kod, m.Nama, m.NamaEn ?? m.Nama, m.Warna));
        return senarai;
    }

    /// <summary>Quick location search ("autofill"): stops and points of interest whose name or code matches.</summary>
    private static async Task<IResult> Cari(string? q, NpgsqlDataSource db, CancellationToken ct)
    {
        var teks = (q ?? "").Trim();
        if (teks.Length < 2) return TypedResults.Ok(Array.Empty<LokasiCarian>());
        if (teks.Length > 100) teks = teks[..100];
        var corak = "%" + teks.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        await using var conn = await db.OpenConnectionAsync(ct);
        var hasil = await conn.QueryAsync<LokasiCarian>(new CommandDefinition("""
            SELECT Jenis, Kod, Id, Nama, Kategori, Latitud, Longitud FROM (
                SELECT 'HENTIAN' AS Jenis, h.kod AS Kod, NULL::int AS Id, h.nama AS Nama, h.jenis AS Kategori,
                       ST_Y(h.lokasi::geometry) AS Latitud, ST_X(h.lokasi::geometry) AS Longitud,
                       CASE WHEN lower(h.nama) LIKE lower(@awal) OR upper(h.kod) = upper(@teks) THEN 0 ELSE 1 END AS kedudukan
                FROM bas.hentian h WHERE h.aktif AND (h.nama ILIKE @corak OR h.kod ILIKE @corak)
                UNION ALL
                SELECT 'POI', NULL, p.id, p.nama, COALESCE(k.nama, p.kategori), ST_Y(p.lokasi::geometry), ST_X(p.lokasi::geometry),
                       CASE WHEN lower(p.nama) LIKE lower(@awal) THEN 0 ELSE 1 END
                FROM jp.poi p LEFT JOIN tadbir.senarai_kod k ON k.kategori = 'kategori_poi' AND k.kod = p.kategori
                WHERE p.aktif AND (p.nama ILIKE @corak OR p.alamat ILIKE @corak)
                UNION ALL
                -- Stations and stops of imported timetables (one row per station: platforms with a parent are left out).
                SELECT 'STESEN', s.kod || ':' || g.stop_id, NULL, g.nama, s.nama, ST_Y(g.lokasi::geometry), ST_X(g.lokasi::geometry),
                       CASE WHEN lower(g.nama) LIKE lower(@awal) THEN 0 ELSE 1 END
                FROM jp.g_hentian g JOIN jp.suapan_gtfs s ON s.id = g.suapan_id
                WHERE s.aktif AND g.jenis IN (0, 1) AND (g.jenis = 1 OR g.induk_stop_id IS NULL) AND (g.nama ILIKE @corak OR g.kod ILIKE @corak)
            ) x ORDER BY kedudukan, length(Nama), Nama LIMIT 12
            """, new { corak, teks, awal = teks.Replace("%", "") + "%" }, cancellationToken: ct));
        return TypedResults.Ok(hasil);
    }

    /// <summary>Terminals for the quick-pick chips on the departure board.</summary>
    private static async Task<IResult> HentianUtama(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<HentianBerdekatan>(new CommandDefinition("""
            SELECT kod AS Kod, nama AS Nama, jenis AS Jenis, ST_Y(lokasi::geometry) AS Latitud, ST_X(lokasi::geometry) AS Longitud, 0 AS JarakM,
                   mesra_oku AS MesraOku
            FROM bas.hentian WHERE aktif AND jenis = 'TERMINAL' ORDER BY nama LIMIT 12
            """, cancellationToken: ct)));
    }

    private static async Task<IResult> Berdekatan(double? lat, double? lon, NpgsqlDataSource db, CancellationToken ct)
    {
        if (lat is not { } la || lon is not { } lo || la is < -90 or > 90 || lo is < -180 or > 180)
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["lat"] = ["Berikan lat dan lon yang sah."] });
        await using var conn = await db.OpenConnectionAsync(ct);
        var t = await ParameterSistem.BacaTetapanAsync(conn, ct);
        var radius = t.Integer("jp.radius_berdekatan_m", 1000);
        return TypedResults.Ok(await conn.QueryAsync<HentianBerdekatan>(new CommandDefinition("""
            SELECT kod AS Kod, nama AS Nama, jenis AS Jenis, ST_Y(lokasi::geometry) AS Latitud, ST_X(lokasi::geometry) AS Longitud,
                   round(ST_Distance(lokasi, ST_SetSRID(ST_MakePoint(@lo, @la), 4326)::geography))::int AS JarakM, mesra_oku AS MesraOku
            FROM bas.hentian
            WHERE aktif AND ST_DWithin(lokasi, ST_SetSRID(ST_MakePoint(@lo, @la), 4326)::geography, @radius)
            UNION ALL
            SELECT s.kod || ':' || g.stop_id, g.nama, 'STESEN', ST_Y(g.lokasi::geometry), ST_X(g.lokasi::geometry),
                   round(ST_Distance(g.lokasi, ST_SetSRID(ST_MakePoint(@lo, @la), 4326)::geography))::int, g.mesra_oku
            FROM jp.g_hentian g JOIN jp.suapan_gtfs s ON s.id = g.suapan_id
            WHERE s.aktif AND g.jenis IN (0, 1) AND (g.jenis = 1 OR g.induk_stop_id IS NULL)
              AND ST_DWithin(g.lokasi, ST_SetSRID(ST_MakePoint(@lo, @la), 4326)::geography, @radius)
            ORDER BY JarakM LIMIT 20
            """, new { la, lo, radius }, cancellationToken: ct)));
    }

    /// <summary>Live departure board for one stop: next buses with scheduled and expected times (s.8.2, tab 2 of the prototype).</summary>
    private static async Task<IResult> PapanKetibaanAsync(string kod, NpgsqlDataSource db, TimeProvider masa, RangkaianGtfs rangkaian,
        CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        if (kod.Contains(':')) return await PapanStesenAsync(conn, kod.Trim(), masa, rangkaian, ct);
        return await PapanAsync(conn, kod, masa.GetUtcNow(), ct) is { } papan ? TypedResults.Ok(papan) : TypedResults.NotFound();
    }

    /// <summary>The departure board for one active stop, or null when there is no such stop. Also used by the public chatbot.</summary>
    internal static async Task<PapanKetibaan?> PapanAsync(NpgsqlConnection conn, string kod, DateTimeOffset kini, CancellationToken ct)
    {
        var h = await conn.QuerySingleOrDefaultAsync<HentianJp>(new CommandDefinition("""
            SELECT id AS Id, kod AS Kod, nama AS Nama, ST_Y(lokasi::geometry) AS Latitud, ST_X(lokasi::geometry) AS Longitud, mesra_oku AS MesraOku
            FROM bas.hentian WHERE upper(kod) = upper(@kod) AND aktif
            """, new { kod = kod.Trim() }, cancellationToken: ct));
        if (h is null) return null;
        var t = await ParameterSistem.BacaTetapanAsync(conn, ct);
        var minit = t.Integer("jp.minit_papan_ketibaan", 120);
        var lewatPapar = t.Integer("jp.minit_lewat_dipaparkan", 2);
        var mod = (await DataJp.ModAwamAsync(conn, ct)).Select(m => m.Kod).ToArray();
        var trip = await DataJp.TripAsync(conn, kini, kini.AddMinutes(minit), mod, ct);
        var nama = (await DataJp.HentianAsync(conn, ct)).ToDictionary(x => x.Id, x => x.Nama);

        var senarai = new List<Ketibaan>();
        foreach (var tr in trip)
        {
            for (var i = 0; i < tr.Hentian.Count - 1; i++)   // the last stop is an arrival, not a departure
            {
                var w = tr.Hentian[i];
                if (w.HentianId != h.Id || w.Dilawati || w.Masa < kini.AddMinutes(-1) || w.Rancang > kini.AddMinutes(minit)) continue;
                var lewat = (int)Math.Round((w.Masa - w.Rancang).TotalMinutes);
                senarai.Add(new Ketibaan(tr.Id, tr.KodLaluan, tr.NamaLaluan, nama.GetValueOrDefault(tr.Hentian[^1].HentianId, "-"),
                    w.Rancang, w.Masa, lewat, lewat >= lewatPapar ? "LEWAT" : "TEPAT", tr.NoPendaftaran, tr.Status == "BERJALAN"));
            }
        }
        var notis = await NotisAktifAsync(conn, kini, null, h.Id, ct);
        return new PapanKetibaan(h.Kod, h.Nama, h.Latitud, h.Longitud, h.MesraOku, kini,
            senarai.OrderBy(k => k.Jangkaan).Take(30).ToList(), notis);
    }

    /// <summary>Departure board of a station or stop from an imported timetable (scheduled times; no live data).</summary>
    private static async Task<IResult> PapanStesenAsync(NpgsqlConnection conn, string kod, TimeProvider masa, RangkaianGtfs rangkaian,
        CancellationToken ct)
    {
        var g = await rangkaian.AmbilAsync(ct);
        if (g.Stesen(kod) is not { } st) return TypedResults.NotFound();
        var t = await ParameterSistem.BacaTetapanAsync(conn, ct);
        var kini = masa.GetUtcNow();
        var mod = (await DataJp.ModPaparanAsync(conn, ct)).ToDictionary(m => m.Kod);
        var senarai = g.Pelepasan(kod, kini.AddMinutes(-1), kini.AddMinutes(t.Integer("jp.minit_papan_ketibaan_rel", 60)), mod.Keys.ToHashSet())
            .Take(40)
            .Select(p => new Ketibaan(p.PerjalananId, p.KodLaluan, p.NamaLaluan, p.Destinasi, p.Masa, p.Masa, 0, "JADUAL", null, false, p.Mod,
                p.Warna ?? mod.GetValueOrDefault(p.Mod)?.Warna, p.Platform))
            .ToList();
        var notis = (await NotisAktifAsync(conn, kini, null, null, ct)).Where(n => n.LaluanId is null && n.KodHentian is null).ToList();
        return TypedResults.Ok(new PapanKetibaan(kod, st.Nama, st.Lat, st.Lon, st.Oku, kini, senarai, notis));
    }

    /// <summary>
    /// Journey search. Origin and destination are coordinates (from the location search, the map or the phone's GPS);
    /// masa is the departure time, or the arrival deadline when jenisMasa=TIBA. mod narrows the public modes.
    /// </summary>
    private static async Task<IResult> Rancang(double? dariLat, double? dariLon, string? dariNama, double? keLat, double? keLon, string? keNama,
        DateTimeOffset? masa, string? jenisMasa, string? mod, string? keutamaan, string? sambungan, NpgsqlDataSource db, TimeProvider jam,
        RangkaianGtfs rangkaian, CancellationToken ct)
    {
        var ralat = new Dictionary<string, string[]>();
        if (dariLat is not { } dLa || dariLon is not { } dLo || dLa is < -90 or > 90 || dLo is < -180 or > 180) ralat["dari"] = ["Pilih lokasi pelepasan."];
        if (keLat is not { } kLa || keLon is not { } kLo || kLa is < -90 or > 90 || kLo is < -180 or > 180) ralat["ke"] = ["Pilih destinasi."];
        var utama = string.IsNullOrWhiteSpace(keutamaan) ? Keutamaan.Pantas : keutamaan.Trim().ToUpperInvariant();
        if (!Keutamaan.Semua.Contains(utama)) ralat["keutamaan"] = ["Keutamaan mesti PANTAS, KURANG_PERTUKARAN atau KURANG_JALAN."];
        var samb = string.IsNullOrWhiteSpace(sambungan) ? JenisKaki.Jalan : sambungan.Trim().ToUpperInvariant();
        if (samb is not (JenisKaki.Jalan or JenisKaki.Teksi or JenisKaki.Ehailing)) ralat["sambungan"] = ["Sambungan mesti JALAN, TEKSI atau EHAILING."];
        var tiba = string.Equals(jenisMasa, "TIBA", StringComparison.OrdinalIgnoreCase);
        var kini = jam.GetUtcNow();
        var m = masa ?? kini;
        if (m < kini.AddDays(-1) || m > kini.AddDays(2)) ralat["masa"] = ["Masa mesti antara semalam dan dua hari akan datang (perjalanan dijana untuk hari ini dan esok)."];
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);

        await using var conn = await db.OpenConnectionAsync(ct);
        var t = await DataJp.TetapanAsync(conn, ct);
        var awam = (await DataJp.ModAwamAsync(conn, ct)).Select(x => x.Kod).ToHashSet(StringComparer.Ordinal);
        var dipilih = string.IsNullOrWhiteSpace(mod)
            ? awam
            : mod.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(awam.Contains).ToHashSet(StringComparer.Ordinal);

        var asal = new TitikJp(dariLat!.Value, dariLon!.Value, Nama(dariNama, "Lokasi pelepasan"));
        var destinasi = new TitikJp(keLat!.Value, keLon!.Value, Nama(keNama, "Destinasi"));
        var dari = tiba ? m.AddHours(-t.JamTetingkap) : m;
        var hingga = tiba ? m : m.AddHours(t.JamTetingkap);
        var trip = new List<TripJp>(dipilih.Count == 0 ? [] : await DataJp.TripAsync(conn, dari, hingga, dipilih, ct));
        var hentian = new List<HentianJp>(await DataJp.HentianAsync(conn, ct));
        var rangkaianGtfs = await rangkaian.AmbilAsync(ct);
        trip.AddRange(rangkaianGtfs.Trip(dari, hingga.AddHours(2), dipilih));
        hentian.AddRange(rangkaianGtfs.Hentian);
        if (samb != JenisKaki.Jalan)
        {
            var kereta = await DataJp.AksesKeretaAsync(conn, samb, rangkaianGtfs.HentianAksesKereta, m, ct);
            if (kereta is not null)
            {
                // PMHS bus stops count as stations too when their mode (e.g. Bas ekspres) is in Stesen untuk teksi / e-hailing.
                var layak = new HashSet<int>(rangkaianGtfs.HentianAksesKereta);
                var modAkses = (await KodRujukanEndpoints.SenaraiAsync(conn, "mod_akses_kereta_jp", aktifSahaja: true, ct)).Select(x => x.Kod).ToHashSet();
                foreach (var tr in trip.Where(x => x.Sumber == "PMHS" && modAkses.Contains(x.Mod)))
                {
                    foreach (var w in tr.Hentian) layak.Add(w.HentianId);
                }
                t = t with { Kereta = kereta with { HentianLayak = layak } };
            }
        }
        var cadangan = PerancangPerjalanan.Cari(asal, destinasi, m, hentian, trip, t, utama, tiba ? m : null);

        var teksi = (await AnggaranTeksiAsync(conn, asal, destinasi, tiba ? m.AddMinutes(-30) : m, ct)).ToList();
        if (await AnggaranEhailingAsync(conn, asal, destinasi, ct) is { } eh) teksi.Add(eh);
        var laluan = cadangan.SelectMany(c => c.Kaki).Where(k => k.LaluanId is > 0).Select(k => k.LaluanId!.Value).Distinct().ToArray();
        var notis = await NotisAktifAsync(conn, kini, laluan, null, ct);
        var tempahan = await DataJp.PautanTempahanAsync(conn, ct);
        var adaJadual = cadangan.SelectMany(c => c.Kaki).Any(k => k.Jenis == JenisKaki.Transit);
        var atribusi = adaJadual
            ? (await conn.QueryAsync<string>(new CommandDefinition(
                "SELECT DISTINCT coalesce(atribusi, nama) FROM jp.suapan_gtfs WHERE aktif AND diimport_pada IS NOT NULL ORDER BY 1",
                cancellationToken: ct))).ToList()
            : [];
        return TypedResults.Ok(new HasilPerancang(cadangan, teksi, notis, kini, tempahan, atribusi));
    }

    private static string Nama(string? s, string lalai) =>
        string.IsNullOrWhiteSpace(s) ? lalai : s.Trim().Length > 200 ? s.Trim()[..200] : s.Trim();

    /// <summary>Metered fare estimate for each statewide taxi tariff (Teksi/E-hailing chip of the prototype). Off with jp.anggaran_teksi.</summary>
    private static async Task<IReadOnlyList<AnggaranTeksi>> AnggaranTeksiAsync(NpgsqlConnection conn, TitikJp a, TitikJp b, DateTimeOffset mula,
        CancellationToken ct)
    {
        var p = await ParameterSistem.BacaTetapanAsync(conn, ct);
        if (!p.Ya("jp.anggaran_teksi", true)) return [];
        var km = PenilaiPerjalanan.JarakM(a.Latitud, a.Longitud, b.Latitud, b.Longitud) / 1000d * (double)p.Perpuluhan("jp.faktor_jalan_raya", 1.4m);
        if (km < 0.2) return [];
        var laju = Math.Max(1, p.Integer("jp.laju_purata_teksi_kmj", 30));
        var minit = (int)Math.Ceiling(km / laju * 60);
        var tarif = await conn.QueryAsync<(string Kod, string Nama, int Permulaan, decimal KmTermasuk, int SenPerKm, int SenMinit, short Surcaj)>(
            new CommandDefinition("""
                SELECT t.kategori_permit, kp.nama, t.tambang_permulaan_sen, t.km_termasuk, t.sen_per_km, t.sen_per_minit_menunggu, t.surcaj_malam_peratus
                FROM teksi.tarif t JOIN teras.kategori_permit kp ON kp.kod = t.kategori_permit
                WHERE t.negeri_kod IS NULL AND t.sah_dari <= CURRENT_DATE ORDER BY t.tambang_permulaan_sen
                """, cancellationToken: ct));
        return tarif.Select(x => new AnggaranTeksi(x.Kod, x.Nama,
            KalkulatorTambang.Kira(new Tarif(x.Permulaan, x.KmTermasuk, x.SenPerKm, x.SenMinit, x.Surcaj), (decimal)Math.Round(km, 2), 0, mula,
                p.Integer("tek.surcaj_malam_mula_jam", 0), p.Integer("tek.surcaj_malam_tamat_jam", 6), p.Integer("tek.bundar_tambang_sen", 1)),
            minit, Math.Round(km, 1))).ToList();
    }

    /// <summary>Direct e-hailing estimate (jp.eh_* parameters). Off with jp.anggaran_ehailing.</summary>
    private static async Task<AnggaranTeksi?> AnggaranEhailingAsync(NpgsqlConnection conn, TitikJp a, TitikJp b, CancellationToken ct)
    {
        var p = await ParameterSistem.BacaTetapanAsync(conn, ct);
        if (!p.Ya("jp.anggaran_ehailing", true)) return null;
        var m = (int)Math.Round(PenilaiPerjalanan.JarakM(a.Latitud, a.Longitud, b.Latitud, b.Longitud) * (double)p.Perpuluhan("jp.faktor_jalan_raya", 1.4m));
        if (m < 200) return null;
        var minit = (int)Math.Ceiling(m / 1000d / Math.Max(1, p.Integer("jp.laju_purata_teksi_kmj", 30)) * 60);
        var sen = DataJp.TambangEhailing(m, minit, p.Integer("jp.eh_tambang_asas_sen", 200), p.Integer("jp.eh_sen_per_km", 80),
            p.Integer("jp.eh_sen_per_minit", 25), p.Integer("jp.eh_tambang_minimum_sen", 600));
        return new AnggaranTeksi(JenisKaki.Ehailing, "E-hailing (anggaran)", sen, minit + p.Integer("jp.minit_menunggu_ehailing", 5), Math.Round(m / 1000d, 1));
    }

    /// <summary>Journey timeline of one trip (dashboard journey timeline): stops with scheduled, expected and actual times, and the bus.</summary>
    private static async Task<IResult> GarisMasa(long id, NpgsqlDataSource db, TimeProvider jam, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var mod = (await DataJp.ModAwamAsync(conn, ct)).Select(m => m.Kod).ToArray();
        var tr = (await DataJp.TripAsync(conn, jam.GetUtcNow(), jam.GetUtcNow(), mod, ct, satuTrip: id)).SingleOrDefault();
        if (tr is null || !mod.Contains(tr.Mod)) return TypedResults.NotFound();
        var t = await ParameterSistem.BacaTetapanAsync(conn, ct);
        var hentian = (await DataJp.HentianAsync(conn, ct)).ToDictionary(h => h.Id);
        var info = await conn.QuerySingleAsync<(string? Bentuk, double? Lat, double? Lon, DateTime? Masa)>(new CommandDefinition("""
            SELECT ST_AsGeoJSON(l.bentuk), ST_Y(k.lokasi::geometry), ST_X(k.lokasi::geometry), k.masa
            FROM bas.perjalanan p JOIN bas.laluan l ON l.id = p.laluan_id
            LEFT JOIN LATERAL (SELECT lokasi, masa FROM telematik.kedudukan d WHERE d.no_pendaftaran = p.no_pendaftaran
                               AND d.masa > now() - make_interval(mins => @minit) ORDER BY d.masa DESC LIMIT 1) k ON p.status = 'BERJALAN'
            WHERE p.id = @id
            """, new { id, minit = t.Integer("jp.minit_data_langsung", 15) }, cancellationToken: ct));
        var senarai = tr.Hentian.Select(w =>
        {
            var h = hentian.TryGetValue(w.HentianId, out var x) ? x : new HentianJp(w.HentianId, "?", "?", 0, 0);
            return new HentianGarisMasa(w.Urutan, h.Kod, h.Nama, h.Latitud, h.Longitud, w.Rancang, w.Masa, w.Dilawati ? w.Masa : null);
        }).ToList();
        return TypedResults.Ok(new GarisMasaPerjalanan(tr.Id, tr.KodLaluan, tr.NamaLaluan, tr.Status, tr.NoPendaftaran,
            (int)Math.Round(tr.LewatSaat / 60d), info.Lat, info.Lon, info.Masa is { } mm ? DataJp.Utc(mm) : null, info.Bentuk, senarai));
    }

    private static async Task<IResult> Notis(string? laluan, string? hentian, NpgsqlDataSource db, TimeProvider jam, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        int[]? idLaluan = null;
        if (!string.IsNullOrWhiteSpace(laluan))
        {
            idLaluan = laluan.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(s => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var v) ? v : -1).Where(v => v > 0).ToArray();
        }
        int? idHentian = null;
        if (!string.IsNullOrWhiteSpace(hentian))
        {
            idHentian = await conn.ExecuteScalarAsync<int?>(new CommandDefinition("SELECT id FROM bas.hentian WHERE upper(kod) = upper(@hentian)",
                new { hentian = hentian.Trim() }, cancellationToken: ct)) ?? -1;
        }
        return TypedResults.Ok(await NotisAktifAsync(conn, jam.GetUtcNow(), idLaluan, idHentian, ct));
    }

    /// <summary>Notices in force now. With a route or stop filter, general notices (no route, no stop) are included too.</summary>
    internal static async Task<IReadOnlyList<NotisAwam>> NotisAktifAsync(NpgsqlConnection conn, DateTimeOffset kini, int[]? laluan, int? hentian,
        CancellationToken ct, bool semua = false) =>
        (await conn.QueryAsync<NotisAwam>(new CommandDefinition("""
            SELECT n.id AS Id, n.jenis AS Jenis, COALESCE(k.nama, n.jenis) AS NamaJenis, n.tajuk AS Tajuk, n.isi AS Isi, n.tajuk_en AS TajukEn,
                   n.isi_en AS IsiEn, n.laluan_id AS LaluanId, l.kod AS KodLaluan, h.kod AS KodHentian, n.mula AS Mula, n.tamat AS Tamat
            FROM jp.notis n
            LEFT JOIN bas.laluan l ON l.id = n.laluan_id
            LEFT JOIN bas.hentian h ON h.id = n.hentian_id
            LEFT JOIN tadbir.senarai_kod k ON k.kategori = 'jenis_notis_jp' AND k.kod = n.jenis
            WHERE (@semua OR (n.mula <= @kini AND (n.tamat IS NULL OR n.tamat > @kini)))
              AND (@semua OR ((@laluan::int[] IS NULL AND @hentian::int IS NULL)
                   OR (n.laluan_id IS NULL AND n.hentian_id IS NULL)
                   OR n.laluan_id = ANY (COALESCE(@laluan::int[], '{}'))
                   OR n.hentian_id = @hentian))
            ORDER BY n.mula DESC LIMIT 100
            """, new { kini = kini.UtcDateTime, laluan, hentian, semua }, cancellationToken: ct))).ToList();

    /// <summary>Feed status for the "Status suapan GTFS-RT" indicator.</summary>
    private static async Task<IResult> Status(NpgsqlDataSource db, RangkaianGtfs rangkaian, TimeProvider jam, CancellationToken ct)
    {
        var g = await rangkaian.AmbilAsync(ct);
        var jadual = g.TripPadaHari(DateOnly.FromDateTime(jam.GetUtcNow().ToOffset(RangkaianGtfs.ZonMalaysia).DateTime)).Length;
        await using var conn = await db.OpenConnectionAsync(ct);
        var t = await ParameterSistem.BacaTetapanAsync(conn, ct);
        var r = await conn.QuerySingleAsync<(int Berjalan, int Dijadualkan, int Langsung, DateTime? Terkini)>(new CommandDefinition("""
            SELECT (SELECT count(*)::int FROM bas.perjalanan WHERE status = 'BERJALAN'),
                   (SELECT count(*)::int FROM bas.perjalanan WHERE status = 'DIJADUALKAN' AND tarikh = (now() AT TIME ZONE 'Asia/Kuala_Lumpur')::date),
                   (SELECT count(DISTINCT p.no_pendaftaran)::int FROM bas.perjalanan p JOIN telematik.kedudukan k ON k.no_pendaftaran = p.no_pendaftaran
                    WHERE p.status = 'BERJALAN' AND k.masa > now() - make_interval(mins => @minit)),
                   (SELECT max(k.masa) FROM bas.perjalanan p JOIN telematik.kedudukan k ON k.no_pendaftaran = p.no_pendaftaran
                    WHERE p.status = 'BERJALAN' AND k.masa > now() - INTERVAL '1 day')
            """, new { minit = t.Integer("jp.minit_data_langsung", 15) }, cancellationToken: ct));
        return TypedResults.Ok(new StatusSuapan(r.Berjalan, r.Dijadualkan, r.Langsung, r.Terkini is { } x ? DataJp.Utc(x) : null,
            "/api/bas/gtfs.zip", "/api/bas/gtfs-rt/kedudukan-kenderaan", "/api/bas/gtfs-rt/kemas-kini-perjalanan",
            await conn.ExecuteScalarAsync<int>(new CommandDefinition("SELECT count(*)::int FROM jp.suapan_gtfs WHERE aktif AND diimport_pada IS NOT NULL",
                cancellationToken: ct)), jadual));
    }

    // ------------------------------------------------------------------ APAD: points of interest and notices

    private const string PilihPoi = """
        SELECT id AS Id, nama AS Nama, kategori AS Kategori, ST_Y(lokasi::geometry) AS Latitud, ST_X(lokasi::geometry) AS Longitud,
               alamat AS Alamat, aktif AS Aktif, dikemas_kini_pada AS DikemasKiniPada, dikemas_kini_oleh AS DikemasKiniOleh
        FROM jp.poi
        """;

    private static async Task<IResult> SenaraiPoi(string? kategori, string? carian, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<Poi>(new CommandDefinition(PilihPoi + """
             WHERE (@kategori::text IS NULL OR kategori = @kategori) AND (@carian::text IS NULL OR nama ILIKE '%' || @carian || '%')
             ORDER BY aktif DESC, nama LIMIT 500
            """, new { kategori = Kosong(kategori), carian = Kosong(carian) }, cancellationToken: ct)));
    }

    private static string? Kosong(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static async Task<Dictionary<string, string[]>> SahkanPoiAsync(NpgsqlConnection conn, PoiMasuk p, CancellationToken ct)
    {
        var ralat = new Dictionary<string, string[]>();
        if ((p.Nama?.Trim().Length ?? 0) is < 2 or > 200) ralat["nama"] = ["Nama mesti 2 hingga 200 aksara."];
        if (p.Latitud is < -90 or > 90 || p.Longitud is < -180 or > 180 || (p.Latitud == 0 && p.Longitud == 0))
            ralat["latitud"] = ["Koordinat tidak sah."];
        if (p.Alamat?.Length > 300) ralat["alamat"] = ["Alamat maksimum 300 aksara."];
        var kat = await KodRujukanEndpoints.SenaraiAsync(conn, "kategori_poi", aktifSahaja: true, ct);
        if (!kat.Any(k => k.Kod == p.Kategori)) ralat["kategori"] = ["Pilih kategori yang aktif dalam Senarai kod (Kategori lokasi)."];
        return ralat;
    }

    private static async Task<IResult> CiptaPoi(PoiMasuk p, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var ralat = await SahkanPoiAsync(conn, p, ct);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var id = await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
            INSERT INTO jp.poi (nama, kategori, lokasi, alamat, aktif, dikemas_kini_oleh)
            VALUES (@nama, @Kategori, ST_SetSRID(ST_MakePoint(@Longitud, @Latitud), 4326)::geography, @alamat, @Aktif, @oleh) RETURNING id
            """, new { nama = p.Nama.Trim(), p.Kategori, p.Longitud, p.Latitud, alamat = Kosong(p.Alamat), p.Aktif, oleh = JejakAudit.Pelaku(user) }, tx,
            cancellationToken: ct));
        await audit.RekodAsync(TindakanAudit.PoiDicipta, p.Nama.Trim(), new { id, p.Kategori, p.Latitud, p.Longitud }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/jp/urus/poi/{id}", new { id });
    }

    private static async Task<IResult> KemasKiniPoi(int id, PoiMasuk p, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var ralat = await SahkanPoiAsync(conn, p, ct);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var n = await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE jp.poi SET nama = @nama, kategori = @Kategori, lokasi = ST_SetSRID(ST_MakePoint(@Longitud, @Latitud), 4326)::geography,
                              alamat = @alamat, aktif = @Aktif, dikemas_kini_oleh = @oleh, dikemas_kini_pada = now()
            WHERE id = @id
            """, new { id, nama = p.Nama.Trim(), p.Kategori, p.Longitud, p.Latitud, alamat = Kosong(p.Alamat), p.Aktif, oleh = JejakAudit.Pelaku(user) },
            tx, cancellationToken: ct));
        if (n == 0) return TypedResults.NotFound();
        await audit.RekodAsync(TindakanAudit.PoiDikemasKini, p.Nama.Trim(), new { id, p.Kategori, p.Aktif }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> SenaraiNotis(NpgsqlDataSource db, TimeProvider jam, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await NotisAktifAsync(conn, jam.GetUtcNow(), null, null, ct, semua: true));
    }

    private static async Task<(Dictionary<string, string[]> Ralat, int? Laluan, int? Hentian)> SahkanNotisAsync(NpgsqlConnection conn, NotisMasuk n,
        CancellationToken ct)
    {
        var ralat = new Dictionary<string, string[]>();
        if ((n.Tajuk?.Trim().Length ?? 0) is < 3 or > 200) ralat["tajuk"] = ["Tajuk mesti 3 hingga 200 aksara."];
        if ((n.Isi?.Trim().Length ?? 0) is < 3 or > 2000) ralat["isi"] = ["Isi mesti 3 hingga 2000 aksara."];
        if (n.TajukEn?.Length > 200 || n.IsiEn?.Length > 2000) ralat["tajukEn"] = ["Teks bahasa Inggeris terlalu panjang."];
        if (n.Tamat is { } t && t <= n.Mula) ralat["tamat"] = ["Masa tamat mesti selepas masa mula."];
        var jenis = await KodRujukanEndpoints.SenaraiAsync(conn, "jenis_notis_jp", aktifSahaja: true, ct);
        if (!jenis.Any(k => k.Kod == n.Jenis)) ralat["jenis"] = ["Pilih jenis notis yang aktif."];
        int? laluan = null, hentian = null;
        if (Kosong(n.KodLaluan) is { } kl)
        {
            laluan = await conn.ExecuteScalarAsync<int?>(new CommandDefinition("SELECT id FROM bas.laluan WHERE kod = @kl ORDER BY aktif DESC, id LIMIT 1",
                new { kl }, cancellationToken: ct));
            if (laluan is null) ralat["kodLaluan"] = [$"Laluan {kl} tidak wujud."];
        }
        if (Kosong(n.KodHentian) is { } kh)
        {
            hentian = await conn.ExecuteScalarAsync<int?>(new CommandDefinition("SELECT id FROM bas.hentian WHERE upper(kod) = upper(@kh)",
                new { kh }, cancellationToken: ct));
            if (hentian is null) ralat["kodHentian"] = [$"Hentian {kh} tidak wujud."];
        }
        return (ralat, laluan, hentian);
    }

    private static async Task<IResult> CiptaNotis(NotisMasuk n, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var (ralat, laluan, hentian) = await SahkanNotisAsync(conn, n, ct);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var id = await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
            INSERT INTO jp.notis (jenis, tajuk, isi, tajuk_en, isi_en, laluan_id, hentian_id, mula, tamat, dicipta_oleh)
            VALUES (@Jenis, @tajuk, @isi, @tajukEn, @isiEn, @laluan, @hentian, @Mula, @Tamat, @oleh) RETURNING id
            """, new
        {
            n.Jenis,
            tajuk = n.Tajuk.Trim(),
            isi = n.Isi.Trim(),
            tajukEn = Kosong(n.TajukEn),
            isiEn = Kosong(n.IsiEn),
            laluan,
            hentian,
            Mula = n.Mula.UtcDateTime,
            Tamat = n.Tamat?.UtcDateTime,
            oleh = JejakAudit.Pelaku(user),
        }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAudit.NotisJpDicipta, n.Tajuk.Trim(), new { id, n.Jenis, n.KodLaluan, n.KodHentian, n.Mula, n.Tamat }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/jp/urus/notis/{id}", new { id });
    }

    private static async Task<IResult> KemasKiniNotis(int id, NotisMasuk n, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var (ralat, laluan, hentian) = await SahkanNotisAsync(conn, n, ct);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var c = await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE jp.notis SET jenis = @Jenis, tajuk = @tajuk, isi = @isi, tajuk_en = @tajukEn, isi_en = @isiEn, laluan_id = @laluan,
                                hentian_id = @hentian, mula = @Mula, tamat = @Tamat
            WHERE id = @id
            """, new
        {
            id,
            n.Jenis,
            tajuk = n.Tajuk.Trim(),
            isi = n.Isi.Trim(),
            tajukEn = Kosong(n.TajukEn),
            isiEn = Kosong(n.IsiEn),
            laluan,
            hentian,
            Mula = n.Mula.UtcDateTime,
            Tamat = n.Tamat?.UtcDateTime,
        }, tx, cancellationToken: ct));
        if (c == 0) return TypedResults.NotFound();
        await audit.RekodAsync(TindakanAudit.NotisJpDikemasKini, n.Tajuk.Trim(), new { id, n.Jenis, n.Mula, n.Tamat }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }
}
