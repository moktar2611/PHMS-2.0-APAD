using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.PapanPemuka;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Bas;

public sealed record Hentian(int Id, string Kod, string Nama, string Jenis, double Latitud, double Longitud, int RadiusM, bool Aktif, int BilanganLaluan,
    bool MesraOku = false, string StatusSemakan = "LULUS", string? DicadangOleh = null, string? CatatanSemakan = null);

/// <summary>BPPP decision on a stop an operator created through GTFS import.</summary>
public sealed record SemakanHentian(bool Lulus, string? Catatan);

public sealed record HentianMasuk(string Kod, string Nama, string Jenis, double Latitud, double Longitud, int RadiusM = 50, bool Aktif = true,
    bool MesraOku = false);

public sealed record LaluanRingkas(int Id, string SyarikatId, string? NamaSyarikat, string Kod, string Nama, string KategoriPermit, bool Aktif,
    int BilanganHentian, int BilanganJadual, double? JarakKm);

/// <summary>BentukGeoJson: optional GeoJSON LineString of the route shape, [longitude, latitude].</summary>
public sealed record LaluanMasuk(string SyarikatId, string Kod, string Nama, string KategoriPermit, string? BentukGeoJson = null, bool Aktif = true);

public sealed record HentianLaluan(int Urutan, int HentianId, string Kod, string Nama, string Jenis, double Latitud, double Longitud, int MinitDariMula);

public sealed record HentianLaluanMasuk(string KodHentian, int MinitDariMula);

public sealed record Jadual
{
    public int Id { get; init; }
    public int LaluanId { get; init; }
    public string Kod { get; init; } = "";
    public string MasaBertolak { get; init; } = "";
    public short[] Hari { get; init; } = [];
    public DateOnly SahDari { get; init; }
    public DateOnly? SahHingga { get; init; }
    public string? NoPendaftaranLalai { get; init; }
    public bool Aktif { get; init; }

    /// <summary>On a public holiday (tadbir.cuti_umum): BIASA = by weekday, IKUT_AHAD = only if it runs on Sundays, TIDAK = not at all.</summary>
    public string Cuti { get; init; } = "BIASA";
}

/// <summary>A BOP trip. MasaBertolak "HH:mm" (Malaysia time at the first stop); Hari ISO weekdays 1 = Monday ... 7 = Sunday.</summary>
public sealed record JadualMasuk(string Kod, string MasaBertolak, short[] Hari, DateOnly SahDari, DateOnly? SahHingga = null,
    string? NoPendaftaranLalai = null, bool Aktif = true, string? Cuti = null);

public sealed record LaluanButiran(LaluanRingkas Laluan, string? BentukGeoJson, IReadOnlyList<HentianLaluan> Hentian, IReadOnlyList<Jadual> Jadual);

public sealed record PerjalananRingkas
{
    public long Id { get; init; }
    public DateOnly Tarikh { get; init; }
    public int LaluanId { get; init; }
    public string KodLaluan { get; init; } = "";
    public string NamaLaluan { get; init; } = "";
    public string KategoriPermit { get; init; } = "";
    public string SyarikatId { get; init; } = "";
    public string KodJadual { get; init; } = "";
    public DateTimeOffset RancangBertolak { get; init; }
    public DateTimeOffset RancangTiba { get; init; }
    public string? NoPendaftaran { get; init; }
    public Guid? PemanduId { get; init; }
    public string? NamaPemandu { get; init; }
    public string Status { get; init; } = "";
    public DateTimeOffset? SebenarBertolak { get; init; }
    public DateTimeOffset? SebenarTiba { get; init; }
    public int? LewatBertolakSaat { get; init; }
    public int HentianJumlah { get; init; }
    public int HentianDilawati { get; init; }
    public double? JarakRancangKm { get; init; }
    public double? JarakSebenarKm { get; init; }
    public bool? TepatMasa { get; init; }
    public bool? Patuh { get; init; }
    public int? Penumpang { get; init; }
    public long? KutipanTambangSen { get; init; }
    public string? SumberPenumpang { get; init; }
    public string? SebabBatal { get; init; }
    public DateTimeOffset? DinilaiPada { get; init; }
}

public sealed record HentianPerjalanan
{
    public int Urutan { get; init; }
    public string Kod { get; init; } = "";
    public string Nama { get; init; } = "";
    public double Latitud { get; init; }
    public double Longitud { get; init; }
    public DateTimeOffset Rancang { get; init; }
    public DateTimeOffset? Sebenar { get; init; }
    public int? BezaSaat { get; init; }
}

public sealed record PerjalananButiran(PerjalananRingkas Perjalanan, IReadOnlyList<HentianPerjalanan> Hentian, string? BentukGeoJson);

public sealed record TugasanMasuk(string? NoPendaftaran, Guid? PemanduId);

public sealed record BatalMasuk(string Sebab);

public sealed record PenumpangMasuk(int Penumpang, long? KutipanTambangSen);

/// <summary>Ridership/farebox pushed by an operator's ticketing machine (ETM) through its telematics service account.</summary>
public sealed record PenumpangEtmMasuk(string NoPendaftaran, DateTimeOffset Masa, int Penumpang, long? KutipanTambangSen);

public sealed record PematuhanLaluan
{
    public int LaluanId { get; init; }
    public string Kod { get; init; } = "";
    public string Nama { get; init; } = "";
    public string SyarikatId { get; init; } = "";
    public string KategoriPermit { get; init; } = "";
    public int Dirancang { get; init; }
    public int Dijalankan { get; init; }
    public int TidakDijalankan { get; init; }
    public int Dibatalkan { get; init; }
    public int TepatMasa { get; init; }
    public int Patuh { get; init; }
    public double? PeratusTepatMasa { get; init; }
    public double? PeratusPatuh { get; init; }
    public double JarakRancangKm { get; init; }
    public double JarakSebenarKm { get; init; }
    public long Penumpang { get; init; }
    public long KutipanTambangSen { get; init; }
}

/// <summary>
/// Mod Bas (SF-BAS): stops, routes, the Bus Operation Plan (BOP), daily trips and their compliance. Reads follow the
/// dashboard rule (operators see only their own company). Stops are shared master data kept by APAD; routes and the
/// BOP may be kept by APAD or by the operator for its own routes. GUESS: who may edit what; APAD to confirm.
/// </summary>
public static partial class BasEndpoints
{
    public static IEndpointRouteBuilder MapBas(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/bas").WithTags("Mod Bas");
        var baca = g.MapGroup("").RequireAuthorization(Polisi.PemantauanTelematik);
        baca.MapGet("/hentian", SenaraiHentian);
        baca.MapGet("/laluan", SenaraiLaluan);
        baca.MapGet("/laluan/{id:int}", ButiranLaluan);
        baca.MapGet("/perjalanan", SenaraiPerjalanan);
        baca.MapGet("/perjalanan/{id:long}", ButiranPerjalanan);
        baca.MapGet("/pematuhan", Pematuhan);

        var hentian = g.MapGroup("").RequireAuthorization(Polisi.UrusHentian);
        hentian.MapPost("/hentian", CiptaHentian);
        hentian.MapPut("/hentian/{id:int}", KemasKiniHentian);
        hentian.MapPost("/hentian/{id:int}/semakan", SemakHentian);

        var urus = g.MapGroup("").RequireAuthorization(Polisi.UrusOperasi);
        urus.MapPost("/laluan", CiptaLaluan);
        urus.MapPut("/laluan/{id:int}", KemasKiniLaluan);
        urus.MapPut("/laluan/{id:int}/hentian", SimpanHentianLaluan);
        urus.MapPost("/laluan/{id:int}/jadual", CiptaJadual);
        urus.MapPut("/jadual/{id:int}", KemasKiniJadual);
        urus.MapPost("/perjalanan/jana", JanaPerjalanan);
        urus.MapPut("/perjalanan/{id:long}/tugasan", TetapkanTugasan);
        urus.MapPost("/perjalanan/{id:long}/batal", BatalPerjalanan);
        urus.MapPut("/perjalanan/{id:long}/penumpang", RekodPenumpang);

        g.MapPost("/penumpang", PenumpangEtm).RequireAuthorization(Polisi.HantarTelematik);
        return app;
    }

    /// <summary>The company an editor is limited to: null for APAD roles, the user's own company for operators.</summary>
    private static string? SyarikatPenyunting(ClaimsPrincipal user) =>
        user.IsInRole(Peranan.PentadbirSistem) || user.IsInRole(Peranan.PegawaiBppp) ? null : user.SyarikatId();

    private static bool BolehUrus(ClaimsPrincipal user, string syarikat) =>
        SyarikatPenyunting(user) is not { } s || s == syarikat;

    private static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    // ------------------------------------------------------------------ hentian

    private const string PilihHentian = """
        SELECT h.id AS Id, h.kod AS Kod, h.nama AS Nama, h.jenis AS Jenis, ST_Y(h.lokasi::geometry) AS Latitud, ST_X(h.lokasi::geometry) AS Longitud,
               h.radius_m::int AS RadiusM, h.aktif AS Aktif,
               (SELECT count(DISTINCT lh.laluan_id)::int FROM bas.laluan_hentian lh WHERE lh.hentian_id = h.id) AS BilanganLaluan,
               h.mesra_oku AS MesraOku, h.status_semakan AS StatusSemakan, h.dicadang_oleh AS DicadangOleh, h.catatan_semakan AS CatatanSemakan
        FROM bas.hentian h

        """;

    private static async Task<IResult> SenaraiHentian(string? carian, string? semakan, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<Hentian>(new CommandDefinition(PilihHentian + """
            WHERE (@Carian::text IS NULL OR h.kod ILIKE '%' || @Carian || '%' OR h.nama ILIKE '%' || @Carian || '%')
              AND (@Semakan::text IS NULL OR h.status_semakan = @Semakan)
            ORDER BY h.kod LIMIT 5000
            """, new { Carian = RujukanEndpoints.Kosong(carian), Semakan = RujukanEndpoints.Kosong(semakan)?.ToUpperInvariant() }, cancellationToken: ct)));
    }

    private static async Task<IResult> SemakHentian(int id, SemakanHentian masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var catatan = RujukanEndpoints.Kosong(masuk.Catatan);
        if (catatan?.Length > 500) return Ralat("catatan", "Catatan maksimum 500 aksara.");
        if (!masuk.Lulus && catatan is null) return Ralat("catatan", "Nyatakan sebab hentian ditolak supaya pengendali boleh membetulkannya.");
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var kod = await conn.ExecuteScalarAsync<string?>(new CommandDefinition("""
            UPDATE bas.hentian SET status_semakan = CASE WHEN @Lulus THEN 'LULUS' ELSE 'DITOLAK' END, aktif = @Lulus,
                   disemak_oleh = @oleh, disemak_pada = now(), catatan_semakan = @catatan, dikemas_kini_pada = now()
            WHERE id = @id AND status_semakan <> 'LULUS'
            RETURNING kod
            """, new { id, masuk.Lulus, catatan, oleh = JejakAudit.Pelaku(user) }, tx, cancellationToken: ct));
        if (kod is null) return TypedResults.NotFound();
        await audit.RekodAsync(masuk.Lulus ? TindakanAuditBas.HentianDiluluskan : TindakanAuditBas.HentianDitolak, kod, masuk, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    public static string NormalkanKod(string? kod) => (kod ?? "").Trim().ToUpperInvariant().Replace(' ', '-');

    internal static Dictionary<string, string[]> SahkanHentian(HentianMasuk h)
    {
        var ralat = new Dictionary<string, string[]>();
        if (!KodHentianSah().IsMatch(NormalkanKod(h.Kod))) ralat["kod"] = ["Kod hentian mesti 2 hingga 32 aksara: huruf, nombor, _ atau -."];
        if ((h.Nama?.Trim().Length ?? 0) is < 2 or > 200) ralat["nama"] = ["Nama hentian mesti 2 hingga 200 aksara."];
        if (h.Jenis is not ("HENTIAN" or "TERMINAL")) ralat["jenis"] = ["Jenis mesti HENTIAN atau TERMINAL."];
        if (h.Latitud is < -90 or > 90 || h.Longitud is < -180 or > 180 || (h.Latitud == 0 && h.Longitud == 0))
            ralat["latitud"] = ["Koordinat tidak sah. Klik pada peta atau isi latitud dan longitud."];
        if (h.RadiusM is < 10 or > 1000) ralat["radiusM"] = ["Radius mesti antara 10 dan 1000 meter."];
        return ralat;
    }

    private static async Task<IResult> CiptaHentian(HentianMasuk masuk, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct) =>
        await SimpanHentian(null, masuk, db, audit, ct);

    private static async Task<IResult> KemasKiniHentian(int id, HentianMasuk masuk, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct) =>
        await SimpanHentian(id, masuk, db, audit, ct);

    private static async Task<IResult> SimpanHentian(int? id, HentianMasuk masuk, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var ralat = SahkanHentian(masuk);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        var h = masuk with { Kod = NormalkanKod(masuk.Kod), Nama = masuk.Nama.Trim() };
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            if (id is null)
            {
                id = await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
                    INSERT INTO bas.hentian (kod, nama, jenis, lokasi, radius_m, aktif, mesra_oku)
                    VALUES (@Kod, @Nama, @Jenis, ST_SetSRID(ST_MakePoint(@Longitud, @Latitud), 4326)::geography, @RadiusM, @Aktif, @MesraOku)
                    RETURNING id
                    """, h, tx, cancellationToken: ct));
                await audit.RekodAsync(TindakanAuditBas.HentianDicipta, h.Kod, h, ct, conn, tx);
            }
            else
            {
                var n = await conn.ExecuteAsync(new CommandDefinition("""
                    UPDATE bas.hentian SET kod = @Kod, nama = @Nama, jenis = @Jenis,
                           lokasi = ST_SetSRID(ST_MakePoint(@Longitud, @Latitud), 4326)::geography, radius_m = @RadiusM, aktif = @Aktif,
                           mesra_oku = @MesraOku, dikemas_kini_pada = now(),
                           status_semakan = CASE WHEN @Aktif THEN 'LULUS' ELSE status_semakan END
                    WHERE id = @Id
                    """, new { h.Kod, h.Nama, h.Jenis, h.Longitud, h.Latitud, h.RadiusM, h.Aktif, h.MesraOku, Id = id }, tx, cancellationToken: ct));
                if (n == 0) return TypedResults.NotFound();
                await audit.RekodAsync(TindakanAuditBas.HentianDikemasKini, h.Kod, h, ct, conn, tx);
            }
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["kod"] = [$"Kod hentian {h.Kod} sudah digunakan."] });
        }
        await tx.CommitAsync(ct);
        return TypedResults.Ok(new { id });
    }

    // ------------------------------------------------------------------ laluan

    private const string PilihLaluan = """
        SELECT l.id AS Id, l.syarikat_id AS SyarikatId, s.nama AS NamaSyarikat, l.kod AS Kod, l.nama AS Nama, l.kategori_permit AS KategoriPermit,
               l.aktif AS Aktif,
               (SELECT count(*)::int FROM bas.laluan_hentian lh WHERE lh.laluan_id = l.id) AS BilanganHentian,
               (SELECT count(*)::int FROM bas.jadual j WHERE j.laluan_id = l.id AND j.aktif) AS BilanganJadual,
               bas.jarak_laluan_km(l.id)::float8 AS JarakKm
        FROM bas.laluan l JOIN teras.syarikat s ON s.id = l.syarikat_id

        """;

    private static async Task<IResult> SenaraiLaluan(string? syarikat, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, syarikat, out var skop)) return TypedResults.Forbid();
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<LaluanRingkas>(new CommandDefinition(PilihLaluan + """
            WHERE (@Skop::text IS NULL OR l.syarikat_id = @Skop) ORDER BY l.syarikat_id, l.kod
            """, new { Skop = skop }, cancellationToken: ct)));
    }

    private static async Task<LaluanRingkas?> LaluanAsync(NpgsqlConnection conn, int id, CancellationToken ct, NpgsqlTransaction? tx = null) =>
        await conn.QuerySingleOrDefaultAsync<LaluanRingkas>(new CommandDefinition(PilihLaluan + "WHERE l.id = @id", new { id }, tx, cancellationToken: ct));

    private static async Task<IResult> ButiranLaluan(int id, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var l = await LaluanAsync(conn, id, ct);
        if (l is null || !PapanPemukaEndpoints.SkopSyarikat(user, null, out var skop) || (skop is not null && skop != l.SyarikatId)) return TypedResults.NotFound();
        var bentuk = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT ST_AsGeoJSON(bentuk, 6) FROM bas.laluan WHERE id = @id", new { id }, cancellationToken: ct));
        var hentian = await HentianLaluanAsync(conn, id, ct);
        var jadual = await conn.QueryAsync<Jadual>(new CommandDefinition("""
            SELECT id AS Id, laluan_id AS LaluanId, kod AS Kod, to_char(masa_bertolak, 'HH24:MI') AS MasaBertolak, hari AS Hari,
                   sah_dari AS SahDari, sah_hingga AS SahHingga, no_pendaftaran_lalai AS NoPendaftaranLalai, aktif AS Aktif, cuti AS Cuti
            FROM bas.jadual WHERE laluan_id = @id ORDER BY masa_bertolak, kod
            """, new { id }, cancellationToken: ct));
        return TypedResults.Ok(new LaluanButiran(l, bentuk, hentian, jadual.ToList()));
    }

    internal static async Task<List<HentianLaluan>> HentianLaluanAsync(NpgsqlConnection conn, int laluanId, CancellationToken ct) =>
        (await conn.QueryAsync<HentianLaluan>(new CommandDefinition("""
            SELECT lh.urutan::int AS Urutan, h.id AS HentianId, h.kod AS Kod, h.nama AS Nama, h.jenis AS Jenis,
                   ST_Y(h.lokasi::geometry) AS Latitud, ST_X(h.lokasi::geometry) AS Longitud, lh.minit_dari_mula::int AS MinitDariMula
            FROM bas.laluan_hentian lh JOIN bas.hentian h ON h.id = lh.hentian_id
            WHERE lh.laluan_id = @laluanId ORDER BY lh.urutan
            """, new { laluanId }, cancellationToken: ct))).ToList();

    private static async Task<Dictionary<string, string[]>> SahkanLaluanAsync(NpgsqlConnection conn, LaluanMasuk l, CancellationToken ct)
    {
        var ralat = new Dictionary<string, string[]>();
        if (!KodLaluanSah().IsMatch(l.Kod?.Trim() ?? "")) ralat["kod"] = ["Kod laluan mesti 1 hingga 32 aksara: huruf, nombor, titik, _ atau -."];
        if ((l.Nama?.Trim().Length ?? 0) is < 2 or > 200) ralat["nama"] = ["Nama laluan mesti 2 hingga 200 aksara."];
        var kumpulan = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT kumpulan FROM teras.kategori_permit WHERE kod = @k", new { k = l.KategoriPermit?.Trim().ToUpperInvariant() }, cancellationToken: ct));
        if (kumpulan != "BAS") ralat["kategoriPermit"] = ["Pilih kategori permit bas (BE, BJ, BS, BB, BF atau BOD)."];
        if (!string.IsNullOrWhiteSpace(l.BentukGeoJson))
        {
            try
            {
                var sah = await conn.ExecuteScalarAsync<bool>(new CommandDefinition("""
                    SELECT GeometryType(g) = 'LINESTRING' AND ST_IsValid(g) AND ST_NPoints(g) >= 2
                           AND ST_XMin(g) >= -180 AND ST_XMax(g) <= 180 AND ST_YMin(g) >= -90 AND ST_YMax(g) <= 90
                    FROM (SELECT ST_SetSRID(ST_GeomFromGeoJSON(@g), 4326) AS g) x
                    """, new { g = l.BentukGeoJson }, cancellationToken: ct));
                if (!sah) ralat["bentukGeoJson"] = ["Bentuk laluan mesti GeoJSON LineString yang sah, susunan [longitud, latitud]."];
            }
            catch (PostgresException)
            {
                ralat["bentukGeoJson"] = ["Bentuk laluan tidak dapat dibaca sebagai GeoJSON."];
            }
        }
        return ralat;
    }

    private static async Task<IResult> CiptaLaluan(LaluanMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var syarikat = RujukanEndpoints.NormalkanIdSyarikat(SyarikatPenyunting(user) ?? masuk.SyarikatId);
        if (!BolehUrus(user, syarikat)) return TypedResults.Forbid();
        await using var conn = await db.OpenConnectionAsync(ct);
        var ralat = await SahkanLaluanAsync(conn, masuk, ct);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        await using var tx = await conn.BeginTransactionAsync(ct);
        int id;
        try
        {
            id = await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
                INSERT INTO bas.laluan (syarikat_id, kod, nama, kategori_permit, bentuk, aktif)
                VALUES (@Syarikat, @Kod, @Nama, @Kategori,
                        CASE WHEN @Bentuk::text IS NULL THEN NULL ELSE ST_SetSRID(ST_GeomFromGeoJSON(@Bentuk), 4326) END, @Aktif)
                RETURNING id
                """, new
            {
                Syarikat = syarikat,
                Kod = masuk.Kod.Trim(),
                Nama = masuk.Nama.Trim(),
                Kategori = masuk.KategoriPermit.Trim().ToUpperInvariant(),
                Bentuk = RujukanEndpoints.Kosong(masuk.BentukGeoJson),
                masuk.Aktif,
            }, tx, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["kod"] = [$"Laluan {masuk.Kod.Trim()} sudah wujud bagi syarikat ini."] });
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["syarikatId"] = [$"Syarikat {syarikat} tidak wujud."] });
        }
        await audit.RekodAsync(TindakanAuditBas.LaluanDicipta, Inv($"{id}"), masuk with { BentukGeoJson = null, SyarikatId = syarikat }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/bas/laluan/{id}", new { id });
    }

    private static async Task<IResult> KemasKiniLaluan(int id, LaluanMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var sedia = await LaluanAsync(conn, id, ct);
        if (sedia is null || !BolehUrus(user, sedia.SyarikatId)) return TypedResults.NotFound();
        var ralat = await SahkanLaluanAsync(conn, masuk, ct);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE bas.laluan SET kod = @Kod, nama = @Nama, kategori_permit = @Kategori,
                       bentuk = CASE WHEN @Bentuk::text IS NULL THEN NULL ELSE ST_SetSRID(ST_GeomFromGeoJSON(@Bentuk), 4326) END,
                       aktif = @Aktif, dikemas_kini_pada = now()
                WHERE id = @Id
                """, new
            {
                Id = id,
                Kod = masuk.Kod.Trim(),
                Nama = masuk.Nama.Trim(),
                Kategori = masuk.KategoriPermit.Trim().ToUpperInvariant(),
                Bentuk = RujukanEndpoints.Kosong(masuk.BentukGeoJson),
                masuk.Aktif,
            }, tx, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["kod"] = [$"Laluan {masuk.Kod.Trim()} sudah wujud bagi syarikat ini."] });
        }
        await BuangPerjalananAkanDatangAsync(conn, tx, "laluan_id = @id", new { id }, ct);
        await audit.RekodAsync(TindakanAuditBas.LaluanDikemasKini, Inv($"{id}"), new { sebelum = sedia, selepas = masuk with { BentukGeoJson = null } }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// Future trips not started yet are dropped after a route, its stops or a BOP trip change, so the next round
    /// regenerates them from the new plan. Trips already running or finished keep the plan they ran under.
    /// </summary>
    private static Task<int> BuangPerjalananAkanDatangAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string syarat, object param, CancellationToken ct) =>
        conn.ExecuteAsync(new CommandDefinition($"""
            DELETE FROM bas.perjalanan
            WHERE {syarat} AND status = 'DIJADUALKAN' AND rancang_bertolak > now() + INTERVAL '30 minutes' AND sebenar_bertolak IS NULL
            """, param, tx, cancellationToken: ct));

    /// <summary>Replaces the route's stop sequence. Minutes from the first stop must start at 0 and never go down.</summary>
    private static async Task<IResult> SimpanHentianLaluan(int id, HentianLaluanMasuk[] masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var sedia = await LaluanAsync(conn, id, ct);
        if (sedia is null || !BolehUrus(user, sedia.SyarikatId)) return TypedResults.NotFound();

        var ralat = new List<string>();
        if (masuk.Length is < 2 or > 300) ralat.Add("Laluan mesti mempunyai 2 hingga 300 hentian.");
        var kod = masuk.Select(m => NormalkanKod(m.KodHentian)).ToArray();
        var peta = (await conn.QueryAsync<(string Kod, int Id)>(new CommandDefinition(
            "SELECT kod, id FROM bas.hentian WHERE kod = ANY (@kod)", new { kod }, cancellationToken: ct))).ToDictionary(x => x.Kod, x => x.Id, StringComparer.Ordinal);
        var tidakAda = kod.Where(k => !peta.ContainsKey(k)).Distinct().ToList();
        if (tidakAda.Count > 0) ralat.Add($"Hentian tidak wujud: {string.Join(", ", tidakAda)}.");
        if (masuk.Length > 0 && masuk[0].MinitDariMula != 0) ralat.Add("Minit bagi hentian pertama mesti 0.");
        for (var i = 1; i < masuk.Length; i++)
        {
            if (masuk[i].MinitDariMula < masuk[i - 1].MinitDariMula) ralat.Add($"Minit di hentian {i + 1} ({kod[i]}) lebih kecil daripada hentian sebelumnya.");
        }
        if (masuk.Any(m => m.MinitDariMula is < 0 or > 2880)) ralat.Add("Minit dari mula mesti antara 0 dan 2880.");
        if (ralat.Count > 0) return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["hentian"] = ralat.ToArray() });

        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM bas.laluan_hentian WHERE laluan_id = @id", new { id }, tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO bas.laluan_hentian (laluan_id, urutan, hentian_id, minit_dari_mula)
            SELECT @id, u.urutan, u.hentian, u.minit FROM unnest(@Urutan::smallint[], @Hentian::int[], @Minit::smallint[]) AS u(urutan, hentian, minit)
            """, new
        {
            id,
            Urutan = Enumerable.Range(1, masuk.Length).Select(i => (short)i).ToArray(),
            Hentian = kod.Select(k => peta[k]).ToArray(),
            Minit = masuk.Select(m => (short)m.MinitDariMula).ToArray(),
        }, tx, cancellationToken: ct));
        await BuangPerjalananAkanDatangAsync(conn, tx, "laluan_id = @id", new { id }, ct);
        await audit.RekodAsync(TindakanAuditBas.HentianLaluanDisimpan, Inv($"{id}"), masuk, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    // ------------------------------------------------------------------ jadual (BOP)

    internal static TimeOnly? Masa(string? s) =>
        TimeOnly.TryParseExact(s?.Trim(), ["HH:mm", "H:mm", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : null;

    private static async Task<Dictionary<string, string[]>> SahkanJadualAsync(NpgsqlConnection conn, JadualMasuk j, string syarikat, CancellationToken ct)
    {
        var ralat = new Dictionary<string, string[]>();
        if (!KodJadualSah().IsMatch(j.Kod?.Trim() ?? "")) ralat["kod"] = ["Kod perjalanan mesti 1 hingga 64 aksara: huruf, nombor, titik, :, _ atau -."];
        if (Masa(j.MasaBertolak) is null) ralat["masaBertolak"] = ["Masa bertolak mesti dalam format JJ:MM (24 jam)."];
        if (j.Hari is not { Length: > 0 } || j.Hari.Any(h => h is < 1 or > 7)) ralat["hari"] = ["Pilih sekurang-kurangnya satu hari (1 = Isnin ... 7 = Ahad)."];
        if (j.SahHingga is { } h2 && h2 < j.SahDari) ralat["sahHingga"] = ["Tarikh tamat mesti selepas tarikh mula."];
        if (j.Cuti is { } c && !ModCuti.Contains(c)) ralat["cuti"] = ["Pilih BIASA, IKUT_AHAD atau TIDAK untuk hari cuti umum."];
        if (RujukanEndpoints.Kosong(j.NoPendaftaranLalai) is { } no)
        {
            var milik = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
                "SELECT syarikat_id FROM teras.kenderaan WHERE no_pendaftaran = @no", new { no = RujukanEndpoints.NormalkanNoPendaftaran(no) }, cancellationToken: ct));
            if (milik is null) ralat["noPendaftaranLalai"] = ["Kenderaan tidak didaftarkan."];
            else if (milik != syarikat) ralat["noPendaftaranLalai"] = ["Kenderaan bukan milik syarikat laluan ini."];
        }
        return ralat;
    }

    /// <summary>What a BOP trip does on a public holiday (code list cuti_jadual).</summary>
    public static readonly HashSet<string> ModCuti = ["BIASA", "IKUT_AHAD", "TIDAK"];

    private static object ParamJadual(JadualMasuk j) => new
    {
        Cuti = j.Cuti ?? "BIASA",
        Kod = j.Kod.Trim(),
        Masa = Masa(j.MasaBertolak),
        Hari = j.Hari.Distinct().Order().ToArray(),
        j.SahDari,
        j.SahHingga,
        No = RujukanEndpoints.Kosong(j.NoPendaftaranLalai) is { } n ? RujukanEndpoints.NormalkanNoPendaftaran(n) : null,
        j.Aktif,
    };

    private static async Task<IResult> CiptaJadual(int id, JadualMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var l = await LaluanAsync(conn, id, ct);
        if (l is null || !BolehUrus(user, l.SyarikatId)) return TypedResults.NotFound();
        var ralat = await SahkanJadualAsync(conn, masuk, l.SyarikatId, ct);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        await using var tx = await conn.BeginTransactionAsync(ct);
        int jid;
        try
        {
            var p = ParamJadual(masuk);
            jid = await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
                INSERT INTO bas.jadual (laluan_id, kod, masa_bertolak, hari, sah_dari, sah_hingga, no_pendaftaran_lalai, aktif, cuti)
                SELECT @Laluan, x.kod, x.masa, x.hari, x.sah_dari, x.sah_hingga, x.no, x.aktif, x.cuti
                FROM (SELECT @Kod AS kod, @Masa::time AS masa, @Hari::smallint[] AS hari, @SahDari::date AS sah_dari, @SahHingga::date AS sah_hingga,
                             @No::text AS no, @Aktif AS aktif, @Cuti::text AS cuti) x
                RETURNING id
                """, new DynamicParameters(p).Tambah("Laluan", id), tx, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["kod"] = [$"Kod perjalanan {masuk.Kod.Trim()} sudah wujud dalam laluan ini."] });
        }
        await audit.RekodAsync(TindakanAuditBas.JadualDicipta, Inv($"{jid}"), masuk, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/bas/jadual/{jid}", new { id = jid });
    }

    private static async Task<IResult> KemasKiniJadual(int id, JadualMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var laluanId = await conn.ExecuteScalarAsync<int?>(new CommandDefinition("SELECT laluan_id FROM bas.jadual WHERE id = @id", new { id }, cancellationToken: ct));
        var l = laluanId is { } li ? await LaluanAsync(conn, li, ct) : null;
        if (l is null || !BolehUrus(user, l.SyarikatId)) return TypedResults.NotFound();
        var ralat = await SahkanJadualAsync(conn, masuk, l.SyarikatId, ct);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE bas.jadual SET kod = @Kod, masa_bertolak = @Masa::time, hari = @Hari::smallint[], sah_dari = @SahDari::date,
                       sah_hingga = @SahHingga::date, no_pendaftaran_lalai = @No, aktif = @Aktif, cuti = @Cuti, dikemas_kini_pada = now()
                WHERE id = @Id
                """, new DynamicParameters(ParamJadual(masuk)).Tambah("Id", id), tx, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["kod"] = [$"Kod perjalanan {masuk.Kod.Trim()} sudah wujud dalam laluan ini."] });
        }
        await BuangPerjalananAkanDatangAsync(conn, tx, "jadual_id = @id", new { id }, ct);
        await audit.RekodAsync(TindakanAuditBas.JadualDikemasKini, Inv($"{id}"), masuk, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> JanaPerjalanan(DateOnly? tarikh, PenilaiOperasi penilai, JejakAudit audit, TimeProvider masa, CancellationToken ct)
    {
        var t = tarikh ?? PenilaiOperasi.TarikhTempatan(masa.GetUtcNow());
        var n = await penilai.JanaPerjalananAsync(t, ct);
        await audit.RekodAsync(TindakanAuditBas.PerjalananDijana, t.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), new { dijana = n }, ct);
        return TypedResults.Ok(new { tarikh = t, dijana = n });
    }

    // ------------------------------------------------------------------ perjalanan

    private const string PilihPerjalanan = """
        SELECT p.id AS Id, p.tarikh AS Tarikh, p.laluan_id AS LaluanId, l.kod AS KodLaluan, l.nama AS NamaLaluan, l.kategori_permit AS KategoriPermit,
               p.syarikat_id AS SyarikatId, j.kod AS KodJadual, p.rancang_bertolak AS RancangBertolak, p.rancang_tiba AS RancangTiba,
               p.no_pendaftaran AS NoPendaftaran, p.pemandu_id AS PemanduId, d.nama AS NamaPemandu, p.status AS Status,
               p.sebenar_bertolak AS SebenarBertolak, p.sebenar_tiba AS SebenarTiba, p.lewat_bertolak_saat AS LewatBertolakSaat,
               p.hentian_jumlah::int AS HentianJumlah, p.hentian_dilawati::int AS HentianDilawati,
               p.jarak_rancang_km::float8 AS JarakRancangKm, p.jarak_sebenar_km::float8 AS JarakSebenarKm,
               p.tepat_masa AS TepatMasa, p.patuh AS Patuh, p.penumpang AS Penumpang, p.kutipan_tambang_sen AS KutipanTambangSen,
               p.sumber_penumpang AS SumberPenumpang, p.sebab_batal AS SebabBatal, p.dinilai_pada AS DinilaiPada
        FROM bas.perjalanan p
        JOIN bas.laluan l ON l.id = p.laluan_id
        JOIN bas.jadual j ON j.id = p.jadual_id
        LEFT JOIN pemandu.pemandu d ON d.id = p.pemandu_id

        """;

    private static async Task<IResult> SenaraiPerjalanan(DateOnly? tarikh, string? syarikat, int? laluan, string? status, string? no,
        ClaimsPrincipal user, NpgsqlDataSource db, TimeProvider masa, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, syarikat, out var skop)) return TypedResults.Forbid();
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<PerjalananRingkas>(new CommandDefinition(PilihPerjalanan + """
            WHERE p.tarikh = @Tarikh
              AND (@Skop::text IS NULL OR p.syarikat_id = @Skop)
              AND (@Laluan::int IS NULL OR p.laluan_id = @Laluan)
              AND (@Status::text IS NULL OR p.status = @Status)
              AND (@No::text IS NULL OR p.no_pendaftaran = @No)
            ORDER BY p.rancang_bertolak, l.kod LIMIT 5000
            """, new
        {
            Tarikh = tarikh ?? PenilaiOperasi.TarikhTempatan(masa.GetUtcNow()),
            Skop = skop,
            Laluan = laluan,
            Status = RujukanEndpoints.Kosong(status)?.ToUpperInvariant(),
            No = RujukanEndpoints.Kosong(no) is { } n ? RujukanEndpoints.NormalkanNoPendaftaran(n) : null,
        }, cancellationToken: ct));
        return TypedResults.Ok(rows);
    }

    private static async Task<PerjalananRingkas?> PerjalananAsync(NpgsqlConnection conn, long id, ClaimsPrincipal user, CancellationToken ct)
    {
        var p = await conn.QuerySingleOrDefaultAsync<PerjalananRingkas>(new CommandDefinition(PilihPerjalanan + "WHERE p.id = @id", new { id }, cancellationToken: ct));
        if (p is null || !PapanPemukaEndpoints.SkopSyarikat(user, null, out var skop) || (skop is not null && skop != p.SyarikatId)) return null;
        return p;
    }

    private static async Task<IResult> ButiranPerjalanan(long id, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var p = await PerjalananAsync(conn, id, user, ct);
        if (p is null) return TypedResults.NotFound();
        var hentian = await conn.QueryAsync<HentianPerjalanan>(new CommandDefinition("""
            SELECT ph.urutan::int AS Urutan, h.kod AS Kod, h.nama AS Nama, ST_Y(h.lokasi::geometry) AS Latitud, ST_X(h.lokasi::geometry) AS Longitud,
                   ph.rancang AS Rancang, ph.sebenar AS Sebenar, ph.beza_saat AS BezaSaat
            FROM bas.perjalanan_hentian ph JOIN bas.hentian h ON h.id = ph.hentian_id
            WHERE ph.perjalanan_id = @id ORDER BY ph.urutan
            """, new { id }, cancellationToken: ct));
        var bentuk = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT ST_AsGeoJSON(bentuk, 6) FROM bas.laluan WHERE id = @l", new { l = p.LaluanId }, cancellationToken: ct));
        return TypedResults.Ok(new PerjalananButiran(p, hentian.ToList(), bentuk));
    }

    /// <summary>Assigns the bus (and optionally the driver) of a trip that has not left yet.</summary>
    private static async Task<IResult> TetapkanTugasan(long id, TugasanMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var p = await PerjalananAsync(conn, id, user, ct);
        if (p is null || !BolehUrus(user, p.SyarikatId)) return TypedResults.NotFound();
        if (p.Status != PenilaiPerjalanan.Dijadualkan) return Ralat("status", "Hanya perjalanan yang belum bertolak boleh ditukar kenderaan atau pemandu.");

        var no = RujukanEndpoints.Kosong(masuk.NoPendaftaran) is { } n ? RujukanEndpoints.NormalkanNoPendaftaran(n) : null;
        if (no is not null)
        {
            var milik = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
                "SELECT syarikat_id FROM teras.kenderaan WHERE no_pendaftaran = @no AND aktif", new { no }, cancellationToken: ct));
            if (milik != p.SyarikatId) return Ralat("noPendaftaran", "Kenderaan tidak didaftarkan atau bukan milik syarikat perjalanan ini.");
        }
        if (masuk.PemanduId is { } pid)
        {
            var milik = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
                "SELECT syarikat_id FROM pemandu.pemandu WHERE id = @pid AND status = 'AKTIF'", new { pid }, cancellationToken: ct));
            if (milik != p.SyarikatId) return Ralat("pemanduId", "Pemandu tidak aktif atau bukan pemandu syarikat ini.");
        }
        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE bas.perjalanan SET no_pendaftaran = @no, pemandu_id = @pemandu, dikemas_kini_pada = now() WHERE id = @id AND status = 'DIJADUALKAN'
            """, new { id, no, pemandu = masuk.PemanduId }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAuditBas.PerjalananDitugaskan, Inv($"{id}"), new { sebelum = new { p.NoPendaftaran, p.PemanduId }, selepas = new { no, masuk.PemanduId } }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> BatalPerjalanan(long id, BatalMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var sebab = masuk.Sebab?.Trim() ?? "";
        if (sebab.Length is < 5 or > 500) return Ralat("sebab", "Nyatakan sebab pembatalan (5 hingga 500 aksara).");
        await using var conn = await db.OpenConnectionAsync(ct);
        var p = await PerjalananAsync(conn, id, user, ct);
        if (p is null || !BolehUrus(user, p.SyarikatId)) return TypedResults.NotFound();
        if (p.Status != PenilaiPerjalanan.Dijadualkan) return Ralat("status", "Hanya perjalanan yang belum bertolak boleh dibatalkan.");
        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE bas.perjalanan SET status = 'DIBATALKAN', sebab_batal = @sebab, tepat_masa = NULL, patuh = NULL, dikemas_kini_pada = now()
            WHERE id = @id AND status = 'DIJADUALKAN'
            """, new { id, sebab }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAuditBas.PerjalananDibatalkan, Inv($"{id}"), new { sebab }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>Hand entry of passengers and farebox for a finished trip (when there is no ETM feed).</summary>
    private static async Task<IResult> RekodPenumpang(long id, PenumpangMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        if (masuk.Penumpang is < 0 or > 100_000) return Ralat("penumpang", "Bilangan penumpang mesti antara 0 dan 100,000.");
        if (masuk.KutipanTambangSen is < 0) return Ralat("kutipanTambangSen", "Kutipan tambang tidak boleh negatif.");
        await using var conn = await db.OpenConnectionAsync(ct);
        var p = await PerjalananAsync(conn, id, user, ct);
        if (p is null || !BolehUrus(user, p.SyarikatId)) return TypedResults.NotFound();
        if (p.Status is not (PenilaiPerjalanan.Berjalan or PenilaiPerjalanan.Selesai)) return Ralat("status", "Penumpang hanya boleh direkod bagi perjalanan yang telah bertolak.");
        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE bas.perjalanan SET penumpang = @Penumpang, kutipan_tambang_sen = @KutipanTambangSen, sumber_penumpang = 'MANUAL', dikemas_kini_pada = now()
            WHERE id = @id
            """, new { id, masuk.Penumpang, masuk.KutipanTambangSen }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAuditBas.PenumpangDirekod, Inv($"{id}"), new { sebelum = new { p.Penumpang, p.KutipanTambangSen }, selepas = masuk }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// ETM counts: each record is added to the trip the bus was running at that moment. GUESS: counts are increments
    /// (boardings since the last record), not running totals; APAD/operators to confirm the ETM feed format.
    /// </summary>
    private static async Task<IResult> PenumpangEtm(PenumpangEtmMasuk[] masuk, NpgsqlDataSource db, CancellationToken ct)
    {
        if (masuk.Length is < 1 or > 1000) return Ralat("rekod", "Hantar 1 hingga 1000 rekod.");
        await using var conn = await db.OpenConnectionAsync(ct);
        int padan = 0, tidak = 0;
        foreach (var r in masuk)
        {
            if (r.Penumpang < 0 || r.KutipanTambangSen < 0) { tidak++; continue; }
            var n = await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE bas.perjalanan p SET penumpang = COALESCE(p.penumpang, 0) + @Penumpang,
                       kutipan_tambang_sen = COALESCE(p.kutipan_tambang_sen, 0) + COALESCE(@Kutipan, 0),
                       sumber_penumpang = 'ETM', dikemas_kini_pada = now()
                WHERE p.id = (
                    SELECT id FROM bas.perjalanan
                    WHERE no_pendaftaran = @No AND status IN ('BERJALAN', 'SELESAI', 'DIJADUALKAN')
                      AND COALESCE(sebenar_bertolak, rancang_bertolak - INTERVAL '30 minutes') <= @Masa
                      AND COALESCE(sebenar_tiba, rancang_tiba + INTERVAL '60 minutes') >= @Masa
                    ORDER BY rancang_bertolak DESC LIMIT 1)
                """, new { r.Penumpang, Kutipan = r.KutipanTambangSen, No = RujukanEndpoints.NormalkanNoPendaftaran(r.NoPendaftaran), Masa = r.Masa.UtcDateTime },
                cancellationToken: ct));
            if (n > 0) padan++; else tidak++;
        }
        return TypedResults.Ok(new { dipadankan = padan, tidakDipadankan = tidak });
    }

    // ------------------------------------------------------------------ pematuhan (ISBSF/SBST source figures)

    private static async Task<IResult> Pematuhan(DateOnly? dari, DateOnly? hingga, string? syarikat, ClaimsPrincipal user, NpgsqlDataSource db,
        TimeProvider masa, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, syarikat, out var skop)) return TypedResults.Forbid();
        var kini = PenilaiOperasi.TarikhTempatan(masa.GetUtcNow());
        var d = dari ?? new DateOnly(kini.Year, kini.Month, 1);
        var h = hingga ?? kini;
        if (h < d || h.DayNumber - d.DayNumber > 366) return Ralat("hingga", "Julat tarikh mesti 1 hingga 366 hari.");
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<PematuhanLaluan>(new CommandDefinition("""
            SELECT l.id AS LaluanId, l.kod AS Kod, l.nama AS Nama, l.syarikat_id AS SyarikatId, l.kategori_permit AS KategoriPermit,
                   count(*)::int AS Dirancang,
                   count(*) FILTER (WHERE p.status IN ('BERJALAN', 'SELESAI'))::int AS Dijalankan,
                   count(*) FILTER (WHERE p.status = 'TIDAK_DIJALANKAN')::int AS TidakDijalankan,
                   count(*) FILTER (WHERE p.status = 'DIBATALKAN')::int AS Dibatalkan,
                   count(*) FILTER (WHERE p.tepat_masa)::int AS TepatMasa,
                   count(*) FILTER (WHERE p.patuh)::int AS Patuh,
                   round(100.0 * count(*) FILTER (WHERE p.tepat_masa) / NULLIF(count(*) FILTER (WHERE p.status IN ('SELESAI', 'TIDAK_DIJALANKAN')), 0), 1)::float8 AS PeratusTepatMasa,
                   round(100.0 * count(*) FILTER (WHERE p.patuh) / NULLIF(count(*) FILTER (WHERE p.status IN ('SELESAI', 'TIDAK_DIJALANKAN')), 0), 1)::float8 AS PeratusPatuh,
                   COALESCE(sum(p.jarak_rancang_km) FILTER (WHERE p.status <> 'DIBATALKAN'), 0)::float8 AS JarakRancangKm,
                   COALESCE(sum(p.jarak_sebenar_km), 0)::float8 AS JarakSebenarKm,
                   COALESCE(sum(p.penumpang), 0)::bigint AS Penumpang,
                   COALESCE(sum(p.kutipan_tambang_sen), 0)::bigint AS KutipanTambangSen
            FROM bas.perjalanan p JOIN bas.laluan l ON l.id = p.laluan_id
            WHERE p.tarikh BETWEEN @Dari AND @Hingga AND (@Skop::text IS NULL OR p.syarikat_id = @Skop)
            GROUP BY l.id ORDER BY l.syarikat_id, l.kod
            """, new { Dari = d, Hingga = h, Skop = skop }, cancellationToken: ct));
        return TypedResults.Ok(new { dari = d, hingga = h, laluan = rows });
    }

    internal static IResult Ralat(string medan, string mesej) =>
        TypedResults.ValidationProblem(new Dictionary<string, string[]> { [medan] = [mesej] });

    [GeneratedRegex("^[A-Z0-9_-]{2,32}$")]
    private static partial Regex KodHentianSah();

    [GeneratedRegex("^[A-Za-z0-9_.-]{1,32}$")]
    private static partial Regex KodLaluanSah();

    [GeneratedRegex("^[A-Za-z0-9_.:-]{1,64}$")]
    private static partial Regex KodJadualSah();
}

internal static class DynamicParametersExtensions
{
    public static DynamicParameters Tambah(this DynamicParameters p, string nama, object? nilai)
    {
        p.Add(nama, nilai);
        return p;
    }
}

public static class TindakanAuditBas
{
    public const string HentianDicipta = "HENTIAN_DICIPTA";
    public const string HentianDikemasKini = "HENTIAN_DIKEMAS_KINI";
    public const string HentianDiluluskan = "HENTIAN_DILULUSKAN";
    public const string HentianDitolak = "HENTIAN_DITOLAK";
    public const string LaluanDicipta = "LALUAN_DICIPTA";
    public const string LaluanDikemasKini = "LALUAN_DIKEMAS_KINI";
    public const string HentianLaluanDisimpan = "HENTIAN_LALUAN_DISIMPAN";
    public const string JadualDicipta = "JADUAL_BOP_DICIPTA";
    public const string JadualDikemasKini = "JADUAL_BOP_DIKEMAS_KINI";
    public const string PerjalananDijana = "PERJALANAN_DIJANA";
    public const string PerjalananDitugaskan = "PERJALANAN_DITUGASKAN";
    public const string PerjalananDibatalkan = "PERJALANAN_DIBATALKAN";
    public const string PenumpangDirekod = "PENUMPANG_DIREKOD";
    public const string GtfsDiimport = "GTFS_DIIMPORT";
    public const string PenghantaranDicipta = "PENGHANTARAN_DICIPTA";
    public const string PenghantaranDikemasKini = "PENGHANTARAN_DIKEMAS_KINI";
    public const string PuspakomDisemak = "PUSPAKOM_DISEMAK";
}
