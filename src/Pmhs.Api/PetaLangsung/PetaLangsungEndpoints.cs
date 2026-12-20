using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using Dapper;
using Microsoft.AspNetCore.Http.Features;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.PapanPemuka;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.PetaLangsung;

/// <summary>Keys of the tadbir.parameter rows seeded by V0012.</summary>
public static class KunciPetaLangsung
{
    public const string SelangTolakSaat = "peta_langsung.selang_tolak_saat";
    public const string SelangTinjauSaat = "peta_langsung.selang_tinjau_saat";
    public const string MinitJejak = "peta_langsung.minit_jejak";
    public const string TitikJejakMaks = "peta_langsung.titik_jejak_maks";
    public const string Kluster = "peta_langsung.kluster";
    public const string KlusterZumMaks = "peta_langsung.kluster_zum_maks";
    public const string KlusterRadiusPx = "peta_langsung.kluster_radius_px";
    public const string Animasi = "peta_langsung.animasi_gerakan";
    public const string ZumIkut = "peta_langsung.zum_ikut";
    public const string JulatMainSemulaMaksJam = "peta_langsung.julat_main_semula_maks_jam";
}

/// <summary>Map behaviour, all from Parameter sistem, so the browser needs no hard-coded values.</summary>
public sealed record TetapanPeta(
    int SelangTolakSaat, int SelangTinjauSaat, int MinitJejak, int TitikJejakMaks, bool Kluster, int KlusterZumMaks,
    int KlusterRadiusPx, bool Animasi, int ZumIkut, int JulatMainSemulaMaksJam, int MinitAktif, int LajuBergerakKmj,
    int HabaJam, int HabaRadiusPx, int KioskSelangSaat, bool KioskKekalAktif);

/// <summary>A vehicle on the live map. Lat/Lon are null for a registered vehicle with no fix in the last day.</summary>
public sealed record KenderaanLangsung(
    string No, string Syarikat, string? NamaSyarikat, string? Mod, bool Berdaftar, DateTimeOffset? Masa, double? Lat, double? Lon,
    float? Laju, float? Arah, string? Negeri, int Amaran, string? Pemandu, string? Laluan);

public sealed record PilihanPeta(string Kod, string Nama);

public sealed record DataPetaLangsung(
    DateTimeOffset Masa, TetapanPeta Tetapan, IReadOnlyList<KenderaanLangsung> Kenderaan, IReadOnlyList<Amaran> Amaran,
    IReadOnlyList<PilihanPeta> Mod, IReadOnlyList<PilihanPeta> Negeri, IReadOnlyList<PilihanPeta> Syarikat);

public sealed record PemanduBertugas(string Nama, DateTimeOffset Sejak);

public sealed record PerjalananSemasa(
    long Id, string LaluanKod, string LaluanNama, DateTimeOffset RancangBertolak, DateTimeOffset RancangTiba, string Status,
    int HentianDilawati, int HentianJumlah, string? BentukGeoJson);

/// <summary>Details panel of one vehicle.</summary>
public sealed record ButiranKenderaanLangsung(
    string No, string? Syarikat, string? NamaSyarikat, string? Mod, string? NamaMod, bool Berdaftar, int? HadLajuKmj,
    string? KategoriPermit, string? NoPermit, DateTimeOffset? Masa, double? Lat, double? Lon, float? Laju, float? Arah, string? Sumber,
    string? Negeri, string? Daerah, PemanduBertugas? Pemandu, PerjalananSemasa? Perjalanan, IReadOnlyList<Amaran> Amaran);

/// <summary>
/// Peta Penjejakan Langsung (live GPS tracking map). A snapshot for the first paint and for polling fallback, a
/// Server-Sent Events stream with new fixes and alerts, and a details lookup. Company users only ever get their own
/// company's vehicles; officers get every company and filter in the browser.
/// </summary>
public static class PetaLangsungEndpoints
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public static IEndpointRouteBuilder MapPetaLangsung(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/peta-langsung").RequireAuthorization(Polisi.PemantauanTelematik).WithTags("Peta langsung");
        g.MapGet("", Data);
        g.MapGet("/strim", Strim);
        g.MapGet("/kenderaan/{no}", Butiran);
        g.MapAlatPeta();
        return app;
    }

    private static async Task<IResult> Data(ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, null, out var skop)) return TypedResults.Forbid();
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await BinaDataAsync(conn, skop, ct));
    }

    /// <summary>
    /// The stream sends <c>snapshot</c> first (so nothing is missed between page load and connect), then <c>kedudukan</c>
    /// and <c>amaran</c> batches, with a comment line every 15 s to keep proxies from closing it. It ends when the caller's
    /// access token expires: the browser's EventSource reconnects by itself through the portal, which renews the token,
    /// so a revoked or idle session stops receiving data within one token lifetime.
    /// </summary>
    private static async Task Strim(HttpContext ctx, ClaimsPrincipal user, PenyiarLangsung penyiar, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, null, out var skop))
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        var tamat = long.TryParse(user.FindFirstValue("exp"), NumberStyles.Integer, CultureInfo.InvariantCulture, out var exp)
            ? DateTimeOffset.FromUnixTimeSeconds(exp)
            : DateTimeOffset.UtcNow.AddMinutes(5);
        var baki = tamat - DateTimeOffset.UtcNow;
        if (baki <= TimeSpan.Zero)
        {
            ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        ctx.Response.Headers.ContentType = "text/event-stream; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-cache, no-transform";
        ctx.Response.Headers["X-Accel-Buffering"] = "no"; // nginx / Kong: do not buffer the stream
        ctx.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();

        using var had = CancellationTokenSource.CreateLinkedTokenSource(ct);
        had.CancelAfter(baki < TimeSpan.FromMinutes(30) ? baki : TimeSpan.FromMinutes(30));
        var t = had.Token;

        // Subscribe before reading the snapshot: a fix that lands in between arrives twice, and the browser keeps the newest.
        using var langganan = penyiar.Langgan(skop);
        try
        {
            await TulisAsync(ctx.Response, "retry: 2000\n\n", t);
            DataPetaLangsung snapshot;
            await using (var conn = await db.OpenConnectionAsync(t))
            {
                snapshot = await BinaDataAsync(conn, skop, t);
            }
            await HantarAsync(ctx.Response, new PeristiwaLangsung("snapshot", snapshot), t);

            var pembaca = langganan.Saluran.Reader;
            while (!t.IsCancellationRequested)
            {
                using var nadi = CancellationTokenSource.CreateLinkedTokenSource(t);
                nadi.CancelAfter(TimeSpan.FromSeconds(15));
                try
                {
                    var p = await pembaca.ReadAsync(nadi.Token);
                    await HantarAsync(ctx.Response, p, t);
                }
                catch (OperationCanceledException) when (!t.IsCancellationRequested)
                {
                    await TulisAsync(ctx.Response, ": nadi\n\n", t);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Token lifetime reached or the browser went away. EventSource reconnects after "retry" ms.
        }
    }

    private static Task HantarAsync(HttpResponse res, PeristiwaLangsung p, CancellationToken ct) =>
        TulisAsync(res, $"event: {p.Jenis}\ndata: {JsonSerializer.Serialize(p.Data, p.Data.GetType(), Json)}\n\n", ct);

    private static async Task TulisAsync(HttpResponse res, string teks, CancellationToken ct)
    {
        await res.Body.WriteAsync(Encoding.UTF8.GetBytes(teks), ct);
        await res.Body.FlushAsync(ct);
    }

    internal static async Task<DataPetaLangsung> BinaDataAsync(NpgsqlConnection conn, string? skop, CancellationToken ct)
    {
        var p = await ParameterSistem.BacaAsync(conn, ct);
        var tetapan = new TetapanPeta(
            p.GetValueOrDefault(KunciPetaLangsung.SelangTolakSaat, 2),
            p.GetValueOrDefault(KunciPetaLangsung.SelangTinjauSaat, 15),
            p.GetValueOrDefault(KunciPetaLangsung.MinitJejak, 15),
            p.GetValueOrDefault(KunciPetaLangsung.TitikJejakMaks, 300),
            p.GetValueOrDefault(KunciPetaLangsung.Kluster, 1) != 0,
            p.GetValueOrDefault(KunciPetaLangsung.KlusterZumMaks, 11),
            p.GetValueOrDefault(KunciPetaLangsung.KlusterRadiusPx, 50),
            p.GetValueOrDefault(KunciPetaLangsung.Animasi, 1) != 0,
            p.GetValueOrDefault(KunciPetaLangsung.ZumIkut, 15),
            p.GetValueOrDefault(KunciPetaLangsung.JulatMainSemulaMaksJam, 24),
            p.GetValueOrDefault(KunciParameter.MinitAktif, 15),
            p.GetValueOrDefault(KunciParameter.LajuBergerakKmj, 5),
            p.GetValueOrDefault(KunciAlatPeta.HabaJam, 24),
            p.GetValueOrDefault(KunciAlatPeta.HabaRadiusPx, 25),
            p.GetValueOrDefault(KunciAlatPeta.KioskSelangSaat, 30),
            p.GetValueOrDefault(KunciAlatPeta.KioskKekalAktif, 1) != 0);

        var kenderaan = (await conn.QueryAsync<KenderaanLangsung>(new CommandDefinition("""
            WITH terkini AS (
                SELECT DISTINCT ON (no_pendaftaran) no_pendaftaran, syarikat_id, masa, lokasi, kelajuan_kmj, arah_darjah
                FROM telematik.kedudukan
                WHERE masa > now() - INTERVAL '1 day'
                  AND (@Syarikat::text IS NULL OR syarikat_id = @Syarikat)
                ORDER BY no_pendaftaran, masa DESC
            ), berdaftar AS (
                SELECT no_pendaftaran, syarikat_id, mod_kod
                FROM teras.kenderaan
                WHERE aktif AND (@Syarikat::text IS NULL OR syarikat_id = @Syarikat)
            ), semua AS (
                SELECT COALESCE(b.no_pendaftaran, t.no_pendaftaran) AS no_pendaftaran,
                       COALESCE(b.syarikat_id, t.syarikat_id) AS syarikat_id,
                       b.mod_kod, b.no_pendaftaran IS NOT NULL AS berdaftar,
                       t.masa, t.lokasi, t.kelajuan_kmj, t.arah_darjah
                FROM berdaftar b FULL JOIN terkini t ON t.no_pendaftaran = b.no_pendaftaran
            ), aktif AS (
                SELECT no_pendaftaran, count(*)::int AS bil
                FROM telematik.amaran
                WHERE diakui_pada IS NULL AND masa > now() - INTERVAL '1 day'
                GROUP BY no_pendaftaran
            )
            SELECT s.no_pendaftaran AS No, s.syarikat_id AS Syarikat, sy.nama AS NamaSyarikat, s.mod_kod AS Mod, s.berdaftar AS Berdaftar,
                   s.masa AS Masa, ST_Y(s.lokasi::geometry) AS Lat, ST_X(s.lokasi::geometry) AS Lon,
                   s.kelajuan_kmj AS Laju, s.arah_darjah AS Arah,
                   (SELECT w.kod FROM teras.kawasan w WHERE s.lokasi IS NOT NULL AND w.jenis = 'NEGERI' AND ST_Covers(w.sempadan, s.lokasi::geometry)
                    ORDER BY ST_Area(w.sempadan) LIMIT 1) AS Negeri,
                   COALESCE(a.bil, 0) AS Amaran,
                   (SELECT pm.nama FROM pemandu.penugasan pg JOIN pemandu.pemandu pm ON pm.id = pg.pemandu_id
                    WHERE pg.no_pendaftaran = s.no_pendaftaran AND pg.tamat IS NULL LIMIT 1) AS Pemandu,
                   (SELECT l.kod FROM bas.perjalanan pj JOIN bas.laluan l ON l.id = pj.laluan_id
                    WHERE pj.no_pendaftaran = s.no_pendaftaran AND pj.status = 'BERJALAN' ORDER BY pj.rancang_bertolak DESC LIMIT 1) AS Laluan
            FROM semua s
            LEFT JOIN teras.syarikat sy ON sy.id = s.syarikat_id
            LEFT JOIN aktif a ON a.no_pendaftaran = s.no_pendaftaran
            ORDER BY s.no_pendaftaran
            LIMIT 20000
            """, new { Syarikat = skop }, cancellationToken: ct))).ToList();

        var amaran = (await conn.QueryAsync<Amaran>(new CommandDefinition(PapanPemukaEndpoints.PilihAmaran + """
            WHERE diakui_pada IS NULL AND masa > now() - INTERVAL '1 day' AND (@Syarikat::text IS NULL OR syarikat_id = @Syarikat)
            ORDER BY masa DESC
            LIMIT 200
            """, new { Syarikat = skop }, cancellationToken: ct))).ToList();

        var mod = (await conn.QueryAsync<PilihanPeta>(new CommandDefinition(
            "SELECT kod AS Kod, nama AS Nama FROM teras.mod_kenderaan WHERE aktif ORDER BY susunan, nama", cancellationToken: ct))).ToList();
        var negeri = (await conn.QueryAsync<PilihanPeta>(new CommandDefinition(
            "SELECT kod AS Kod, nama AS Nama FROM teras.kawasan WHERE jenis = 'NEGERI' ORDER BY nama", cancellationToken: ct))).ToList();
        // Companies offered in the filter: officers get every active company, a company user only its own.
        var syarikat = (await conn.QueryAsync<PilihanPeta>(new CommandDefinition("""
            SELECT id AS Kod, nama AS Nama FROM teras.syarikat
            WHERE (@Syarikat::text IS NULL AND aktif) OR id = @Syarikat
            ORDER BY nama
            """, new { Syarikat = skop }, cancellationToken: ct))).ToList();

        return new DataPetaLangsung(DateTimeOffset.UtcNow, tetapan, kenderaan, amaran, mod, negeri, syarikat);
    }

    private static async Task<IResult> Butiran(string no, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, null, out var skop)) return TypedResults.Forbid();
        no = RujukanEndpoints.NormalkanNoPendaftaran(no);

        await using var conn = await db.OpenConnectionAsync(ct);
        var asas = await conn.QuerySingleOrDefaultAsync<BarisButiran>(new CommandDefinition("""
            WITH k AS (SELECT * FROM teras.kenderaan WHERE no_pendaftaran = @No),
                 t AS (SELECT * FROM telematik.kedudukan WHERE no_pendaftaran = @No AND masa > now() - INTERVAL '7 days'
                       ORDER BY masa DESC LIMIT 1)
            SELECT @No AS No, COALESCE((SELECT syarikat_id FROM k), (SELECT syarikat_id FROM t)) AS Syarikat,
                   (SELECT mod_kod FROM k) AS Mod, EXISTS (SELECT 1 FROM k) AS Berdaftar,
                   (SELECT COALESCE(k.had_laju_kmj, m.had_laju_lalai_kmj)::int FROM k JOIN teras.mod_kenderaan m ON m.kod = k.mod_kod) AS HadLajuKmj,
                   (SELECT kategori_permit FROM k) AS KategoriPermit, (SELECT no_permit FROM k) AS NoPermit,
                   (SELECT masa FROM t) AS Masa, (SELECT ST_Y(lokasi::geometry) FROM t) AS Lat, (SELECT ST_X(lokasi::geometry) FROM t) AS Lon,
                   (SELECT kelajuan_kmj FROM t) AS Laju, (SELECT arah_darjah FROM t) AS Arah, (SELECT sumber FROM t) AS Sumber
            """, new { No = no }, cancellationToken: ct));
        // Unknown vehicle, or another company's: both 404, so a company user cannot probe other fleets.
        if (asas?.Syarikat is null || (skop is not null && asas.Syarikat != skop)) return TypedResults.NotFound();

        // State and district names come from the imported boundaries (Mod Teksi > Negeri & daerah); NULL when none cover the point.
        var nama = await conn.QuerySingleAsync<(string? Syarikat, string? Mod, string? Negeri, string? Daerah)>(new CommandDefinition("""
            SELECT (SELECT nama FROM teras.syarikat WHERE id = @Syarikat),
                   (SELECT nama FROM teras.mod_kenderaan WHERE kod = @Mod),
                   (SELECT k.nama FROM teras.kawasan_bagi(@Lon, @Lat) w JOIN teras.kawasan k ON k.kod = w.negeri_kod WHERE @AdaLokasi),
                   (SELECT k.nama FROM teras.kawasan_bagi(@Lon, @Lat) w JOIN teras.kawasan k ON k.kod = w.daerah_kod WHERE @AdaLokasi)
            """, new { asas.Syarikat, asas.Mod, Lat = asas.Lat ?? 0, Lon = asas.Lon ?? 0, AdaLokasi = asas.Lat is not null }, cancellationToken: ct));

        var pemandu = await conn.QuerySingleOrDefaultAsync<PemanduBertugas>(new CommandDefinition("""
            SELECT pm.nama AS Nama, pg.mula AS Sejak
            FROM pemandu.penugasan pg JOIN pemandu.pemandu pm ON pm.id = pg.pemandu_id
            WHERE pg.no_pendaftaran = @No AND pg.tamat IS NULL
            LIMIT 1
            """, new { No = no }, cancellationToken: ct));

        var perjalanan = await conn.QuerySingleOrDefaultAsync<PerjalananSemasa>(new CommandDefinition("""
            SELECT pj.id AS Id, l.kod AS LaluanKod, l.nama AS LaluanNama, pj.rancang_bertolak AS RancangBertolak, pj.rancang_tiba AS RancangTiba,
                   pj.status AS Status, pj.hentian_dilawati::int AS HentianDilawati, pj.hentian_jumlah::int AS HentianJumlah,
                   ST_AsGeoJSON(l.bentuk, 6) AS BentukGeoJson
            FROM bas.perjalanan pj JOIN bas.laluan l ON l.id = pj.laluan_id
            WHERE pj.no_pendaftaran = @No AND pj.status = 'BERJALAN'
            ORDER BY pj.rancang_bertolak DESC
            LIMIT 1
            """, new { No = no }, cancellationToken: ct));

        var amaran = (await conn.QueryAsync<Amaran>(new CommandDefinition(PapanPemukaEndpoints.PilihAmaran + """
            WHERE no_pendaftaran = @No AND masa > now() - INTERVAL '1 day' AND syarikat_id = @Syarikat
            ORDER BY masa DESC
            LIMIT 20
            """, new { No = no, asas.Syarikat }, cancellationToken: ct))).ToList();

        return TypedResults.Ok(new ButiranKenderaanLangsung(no, asas.Syarikat, nama.Syarikat, asas.Mod, nama.Mod, asas.Berdaftar, asas.HadLajuKmj,
            asas.KategoriPermit, asas.NoPermit, asas.Masa, asas.Lat, asas.Lon, asas.Laju, asas.Arah, asas.Sumber, nama.Negeri, nama.Daerah,
            pemandu, perjalanan, amaran));
    }

    private sealed record BarisButiran
    {
        public required string No { get; init; }
        public string? Syarikat { get; init; }
        public string? Mod { get; init; }
        public bool Berdaftar { get; init; }
        public int? HadLajuKmj { get; init; }
        public string? KategoriPermit { get; init; }
        public string? NoPermit { get; init; }
        public DateTimeOffset? Masa { get; init; }
        public double? Lat { get; init; }
        public double? Lon { get; init; }
        public float? Laju { get; init; }
        public float? Arah { get; init; }
        public string? Sumber { get; init; }
    }
}
