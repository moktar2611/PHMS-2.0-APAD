using System.Security.Claims;
using System.Text.RegularExpressions;
using Dapper;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Perancang.Gtfs;

public sealed record SuapanGtfs(int Id, string Kod, string Nama, string? Pengendali, string? Url, bool MuatAuto, bool Aktif, string? Atribusi,
    DateTimeOffset? DiimportPada, DateTimeOffset? DisemakPada, string? StatusImport, string? MesejImport, int BilHentian, int BilLaluan,
    int BilPerjalanan, DateOnly? SahDari, DateOnly? SahHingga, int LaluanTanpaMod, DateTimeOffset DikemasKiniPada, string DikemasKiniOleh);

public sealed record SuapanMasuk(string Kod, string Nama, string? Pengendali = null, string? Url = null, bool MuatAuto = false, bool Aktif = true,
    string? Atribusi = null);

public sealed record LaluanGtfsSenarai(int Id, string RouteId, string? NamaPendek, string? NamaPanjang, int JenisGtfs, string? Warna, string? Mod,
    int BilPerjalanan);

public sealed record PeraturanMod(int Id, int? SuapanId, string? KodSuapan, int? JenisLaluan, string? Corak, string Mod, int Susunan, bool Aktif);

public sealed record PeraturanMasuk(int? SuapanId, int? JenisLaluan, string? Corak, string Mod, int Susunan = 100, bool Aktif = true);

public sealed record PaparanModMasuk(string Kumpulan, string Warna, string? NamaEn);

public sealed record PautanTempahanAdmin(int Id, string Nama, string Jenis, string TemplatUrl, int Susunan, bool Aktif);

public sealed record PautanTempahanMasuk(string Nama, string Jenis, string TemplatUrl, int Susunan = 100, bool Aktif = true);

/// <summary>
/// "Rangkaian &amp; mod" for APAD (admin and BPPP): outside timetables (GTFS feeds) used by the Journey Planner, the rules
/// that give their routes a mode, how each mode is drawn, and taxi / e-hailing booking links.
/// </summary>
public static class RangkaianEndpoints
{
    public static IEndpointRouteBuilder MapRangkaianJp(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/jp/urus/rangkaian").WithTags("Journey Planner (rangkaian & mod)").RequireAuthorization(Polisi.UrusHentian);
        g.MapGet("/suapan", SenaraiSuapan);
        g.MapPost("/suapan", CiptaSuapan);
        g.MapPut("/suapan/{id:int}", KemasKiniSuapan);
        g.MapDelete("/suapan/{id:int}", PadamSuapan);
        g.MapPost("/suapan/{id:int}/import", Import).DisableAntiforgery()
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(1L << 30))
            .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestFormLimitsAttribute { MultipartBodyLengthLimit = 1L << 30 });
        g.MapGet("/suapan/{id:int}/laluan", LaluanSuapan);
        g.MapGet("/peraturan", SenaraiPeraturan);
        g.MapPost("/peraturan", CiptaPeraturan);
        g.MapPut("/peraturan/{id:int}", KemasKiniPeraturan);
        g.MapDelete("/peraturan/{id:int}", PadamPeraturan);
        g.MapGet("/paparan", (NpgsqlDataSource db, CancellationToken ct) => SenaraiPaparan(db, ct));
        g.MapPut("/paparan/{kod}", KemasKiniPaparan);
        g.MapGet("/tempahan", SenaraiTempahan);
        g.MapPost("/tempahan", CiptaTempahan);
        g.MapPut("/tempahan/{id:int}", KemasKiniTempahan);
        g.MapDelete("/tempahan/{id:int}", PadamTempahan);
        return app;
    }

    private static string? Kosong(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    // ------------------------------------------------------------------ feeds

    private const string PilihSuapan = """
        SELECT s.id AS Id, s.kod AS Kod, s.nama AS Nama, s.pengendali AS Pengendali, s.url AS Url, s.muat_auto AS MuatAuto, s.aktif AS Aktif,
               s.atribusi AS Atribusi, s.diimport_pada AS DiimportPada, s.disemak_pada AS DisemakPada, s.status_import AS StatusImport,
               s.mesej_import AS MesejImport, s.bil_hentian AS BilHentian, s.bil_laluan AS BilLaluan, s.bil_perjalanan AS BilPerjalanan,
               s.sah_dari AS SahDari, s.sah_hingga AS SahHingga,
               (SELECT count(*)::int FROM jp.g_laluan l WHERE l.suapan_id = s.id AND l.mod IS NULL) AS LaluanTanpaMod,
               s.dikemas_kini_pada AS DikemasKiniPada, s.dikemas_kini_oleh AS DikemasKiniOleh
        FROM jp.suapan_gtfs s
        """;

    private static async Task<IResult> SenaraiSuapan(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<SuapanGtfs>(new CommandDefinition(PilihSuapan + " ORDER BY s.aktif DESC, s.nama",
            cancellationToken: ct)));
    }

    private static Dictionary<string, string[]> SahkanSuapan(SuapanMasuk s)
    {
        var ralat = new Dictionary<string, string[]>();
        if (!Regex.IsMatch(s.Kod?.Trim() ?? "", "^[A-Z0-9_]{2,32}$")) ralat["kod"] = ["Kod 2 hingga 32 aksara: huruf besar, nombor atau _."];
        if ((s.Nama?.Trim().Length ?? 0) is < 2 or > 200) ralat["nama"] = ["Nama mesti 2 hingga 200 aksara."];
        if (s.Pengendali?.Length > 200) ralat["pengendali"] = ["Pengendali maksimum 200 aksara."];
        if (s.Atribusi?.Length > 300) ralat["atribusi"] = ["Atribusi maksimum 300 aksara."];
        if (Kosong(s.Url) is { } u && (u.Length > 1000 || !Uri.TryCreate(u, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps))
            ralat["url"] = ["URL mesti alamat https:// yang sah."];
        if (s.MuatAuto && Kosong(s.Url) is null) ralat["muatAuto"] = ["Muat turun automatik memerlukan URL."];
        return ralat;
    }

    private static async Task<IResult> CiptaSuapan(SuapanMasuk s, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var ralat = SahkanSuapan(s);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        int id;
        try
        {
            id = await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
                INSERT INTO jp.suapan_gtfs (kod, nama, pengendali, url, muat_auto, aktif, atribusi, dikemas_kini_oleh)
                VALUES (@kod, @nama, @pengendali, @url, @MuatAuto, @Aktif, @atribusi, @oleh) RETURNING id
                """, new
            {
                kod = s.Kod.Trim(),
                nama = s.Nama.Trim(),
                pengendali = Kosong(s.Pengendali),
                url = Kosong(s.Url),
                s.MuatAuto,
                s.Aktif,
                atribusi = Kosong(s.Atribusi),
                oleh = JejakAudit.Pelaku(user),
            }, tx, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["kod"] = ["Kod suapan sudah digunakan."] });
        }
        await audit.RekodAsync(TindakanAudit.SuapanGtfsDicipta, s.Kod.Trim(), new { id, s.Nama, s.Url }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/jp/urus/rangkaian/suapan/{id}", new { id });
    }

    private static async Task<IResult> KemasKiniSuapan(int id, SuapanMasuk s, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit,
        CancellationToken ct)
    {
        var ralat = SahkanSuapan(s);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        int n;
        try
        {
            n = await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE jp.suapan_gtfs SET kod = @kod, nama = @nama, pengendali = @pengendali, url = @url, muat_auto = @MuatAuto, aktif = @Aktif,
                       atribusi = @atribusi, dikemas_kini_oleh = @oleh, dikemas_kini_pada = now()
                WHERE id = @id
                """, new
            {
                id,
                kod = s.Kod.Trim(),
                nama = s.Nama.Trim(),
                pengendali = Kosong(s.Pengendali),
                url = Kosong(s.Url),
                s.MuatAuto,
                s.Aktif,
                atribusi = Kosong(s.Atribusi),
                oleh = JejakAudit.Pelaku(user),
            }, tx, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["kod"] = ["Kod suapan sudah digunakan."] });
        }
        if (n == 0) return TypedResults.NotFound();
        await audit.RekodAsync(TindakanAudit.SuapanGtfsDikemasKini, s.Kod.Trim(), new { id, s.Aktif, s.Url, s.MuatAuto }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> PadamSuapan(int id, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var kod = await conn.ExecuteScalarAsync<string?>(new CommandDefinition("DELETE FROM jp.suapan_gtfs WHERE id = @id RETURNING kod", new { id }, tx,
            commandTimeout: 600, cancellationToken: ct));
        if (kod is null) return TypedResults.NotFound();
        await audit.RekodAsync(TindakanAudit.SuapanGtfsDipadam, kod, new { id }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>Imports an uploaded zip (multipart field "fail"), or downloads the feed's URL when no file is sent.</summary>
    private static async Task<IResult> Import(int id, HttpRequest req, ClaimsPrincipal user, NpgsqlDataSource db, PemuatGtfs pemuat, JejakAudit audit,
        CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var kod = await conn.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT kod FROM jp.suapan_gtfs WHERE id = @id", new { id },
            cancellationToken: ct));
        if (kod is null) return TypedResults.NotFound();
        var oleh = JejakAudit.Pelaku(user);
        HasilImport hasil;
        if (req.HasFormContentType && (await req.ReadFormAsync(ct)).Files.GetFile("fail") is { } fail)
        {
            var p = await ParameterSistem.BacaTetapanAsync(conn, ct);
            var maks = p.Integer("jp.saiz_maks_gtfs_mb", 100) * 1024L * 1024L;
            if (fail.Length > maks)
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["fail"] = [$"Fail lebih besar daripada had {maks / 1024 / 1024} MB."] });
            using var ms = new MemoryStream();
            await fail.CopyToAsync(ms, ct);
            hasil = await PengimportGtfs.ImportAsync(db, id, ms.ToArray(), oleh, ct);
        }
        else
        {
            hasil = await pemuat.MuatTurunDanImportAsync(id, oleh, paksa: true, ct);
        }
        await audit.RekodAsync(TindakanAudit.SuapanGtfsDiimport, kod, new { id, hasil.Berjaya, hasil.Hentian, hasil.Laluan, hasil.Perjalanan }, ct);
        return hasil.Berjaya ? TypedResults.Ok(hasil) : TypedResults.UnprocessableEntity(hasil);
    }

    private static async Task<IResult> LaluanSuapan(int id, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<LaluanGtfsSenarai>(new CommandDefinition("""
            SELECT l.id AS Id, l.route_id AS RouteId, l.nama_pendek AS NamaPendek, l.nama_panjang AS NamaPanjang, l.jenis_gtfs::int AS JenisGtfs,
                   l.warna AS Warna, l.mod AS Mod, (SELECT count(*)::int FROM jp.g_perjalanan p WHERE p.laluan_id = l.id) AS BilPerjalanan
            FROM jp.g_laluan l WHERE l.suapan_id = @id ORDER BY l.mod NULLS FIRST, l.nama_pendek, l.route_id LIMIT 2000
            """, new { id }, cancellationToken: ct)));
    }

    // ------------------------------------------------------------------ mode rules

    private static async Task<IResult> SenaraiPeraturan(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<PeraturanMod>(new CommandDefinition("""
            SELECT r.id AS Id, r.suapan_id AS SuapanId, s.kod AS KodSuapan, r.jenis_laluan::int AS JenisLaluan, r.corak AS Corak, r.mod AS Mod,
                   r.susunan AS Susunan, r.aktif AS Aktif
            FROM jp.peraturan_mod_gtfs r LEFT JOIN jp.suapan_gtfs s ON s.id = r.suapan_id
            ORDER BY (r.suapan_id IS NULL), r.susunan, r.id
            """, cancellationToken: ct)));
    }

    private static async Task<Dictionary<string, string[]>> SahkanPeraturanAsync(NpgsqlConnection conn, PeraturanMasuk r, CancellationToken ct)
    {
        var ralat = new Dictionary<string, string[]>();
        if (r.JenisLaluan is null && Kosong(r.Corak) is null) ralat["corak"] = ["Isi corak nama laluan atau jenis laluan GTFS (route_type)."];
        if (r.JenisLaluan is < 0 or > 1700) ralat["jenisLaluan"] = ["Jenis laluan GTFS antara 0 dan 1700."];
        if (Kosong(r.Corak) is { } c)
        {
            if (c.Length > 200) ralat["corak"] = ["Corak maksimum 200 aksara."];
            else
            {
                try
                {
                    await conn.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT 'x' ~* @c", new { c }, cancellationToken: ct));
                }
                catch (PostgresException)
                {
                    ralat["corak"] = ["Corak bukan ungkapan nalar (regular expression) yang sah."];
                }
            }
        }
        var mod = await KodRujukanEndpoints.SenaraiAsync(conn, "mod_awam_jp", aktifSahaja: false, ct);
        if (!mod.Any(m => m.Kod == r.Mod)) ralat["mod"] = ["Pilih mod daripada Senarai kod (Mod dalam Journey Planner)."];
        if (r.SuapanId is { } s && !await conn.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS (SELECT 1 FROM jp.suapan_gtfs WHERE id = @s)",
                new { s }, cancellationToken: ct)))
            ralat["suapanId"] = ["Suapan tidak wujud."];
        return ralat;
    }

    private static async Task<IResult> CiptaPeraturan(PeraturanMasuk r, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit,
        CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var ralat = await SahkanPeraturanAsync(conn, r, ct);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var id = await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
            INSERT INTO jp.peraturan_mod_gtfs (suapan_id, jenis_laluan, corak, mod, susunan, aktif, dikemas_kini_oleh)
            VALUES (@SuapanId, @JenisLaluan::smallint, @corak, @Mod, @Susunan, @Aktif, @oleh) RETURNING id
            """, new { r.SuapanId, r.JenisLaluan, corak = Kosong(r.Corak), r.Mod, r.Susunan, r.Aktif, oleh = JejakAudit.Pelaku(user) }, tx,
            cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition("SELECT jp.terap_peraturan_mod(NULL)", transaction: tx, commandTimeout: 300, cancellationToken: ct));
        await audit.RekodAsync(TindakanAudit.PeraturanModDikemasKini, r.Mod, new { id, r.SuapanId, r.JenisLaluan, r.Corak }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/jp/urus/rangkaian/peraturan/{id}", new { id });
    }

    private static async Task<IResult> KemasKiniPeraturan(int id, PeraturanMasuk r, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit,
        CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var ralat = await SahkanPeraturanAsync(conn, r, ct);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var n = await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE jp.peraturan_mod_gtfs SET suapan_id = @SuapanId, jenis_laluan = @JenisLaluan::smallint, corak = @corak, mod = @Mod, susunan = @Susunan,
                   aktif = @Aktif, dikemas_kini_oleh = @oleh, dikemas_kini_pada = now()
            WHERE id = @id
            """, new { id, r.SuapanId, r.JenisLaluan, corak = Kosong(r.Corak), r.Mod, r.Susunan, r.Aktif, oleh = JejakAudit.Pelaku(user) }, tx,
            cancellationToken: ct));
        if (n == 0) return TypedResults.NotFound();
        await conn.ExecuteAsync(new CommandDefinition("SELECT jp.terap_peraturan_mod(NULL)", transaction: tx, commandTimeout: 300, cancellationToken: ct));
        await audit.RekodAsync(TindakanAudit.PeraturanModDikemasKini, r.Mod, new { id, r.SuapanId, r.JenisLaluan, r.Corak, r.Aktif }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> PadamPeraturan(int id, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var mod = await conn.ExecuteScalarAsync<string?>(new CommandDefinition("DELETE FROM jp.peraturan_mod_gtfs WHERE id = @id RETURNING mod",
            new { id }, tx, cancellationToken: ct));
        if (mod is null) return TypedResults.NotFound();
        // The rule table's max(dikemas_kini_pada) and count are part of the planner cache version, so a delete also refreshes it.
        await conn.ExecuteAsync(new CommandDefinition("SELECT jp.terap_peraturan_mod(NULL)", transaction: tx, commandTimeout: 300, cancellationToken: ct));
        await audit.RekodAsync(TindakanAudit.PeraturanModDikemasKini, mod, new { id, dipadam = true }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    // ------------------------------------------------------------------ mode display

    private static async Task<IResult> SenaraiPaparan(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var mod = await DataJp.ModPaparanAsync(conn, ct);
        var kereta = await DataJp.PaparanKeretaAsync(conn, ct);
        return TypedResults.Ok(mod.Concat(kereta));
    }

    private static readonly HashSet<string> Kumpulan = ["BAS", "REL", "FERI", "TEKSI", "EHAILING", "LAIN"];

    private static async Task<IResult> KemasKiniPaparan(string kod, PaparanModMasuk p, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit,
        CancellationToken ct)
    {
        var ralat = new Dictionary<string, string[]>();
        if (!Kumpulan.Contains(p.Kumpulan)) ralat["kumpulan"] = ["Kumpulan mesti BAS, REL, FERI, TEKSI, EHAILING atau LAIN."];
        if (!Regex.IsMatch(p.Warna ?? "", "^#[0-9A-Fa-f]{6}$")) ralat["warna"] = ["Warna dalam format #RRGGBB."];
        if (p.NamaEn?.Length > 100) ralat["namaEn"] = ["Nama bahasa Inggeris maksimum 100 aksara."];
        await using var conn = await db.OpenConnectionAsync(ct);
        var sah = (await KodRujukanEndpoints.SenaraiAsync(conn, "mod_awam_jp", aktifSahaja: false, ct)).Select(m => m.Kod).Append("TEKSI").Append("EHAILING");
        if (!sah.Contains(kod)) return TypedResults.NotFound();
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO jp.paparan_mod (kod, kumpulan, warna, nama_en, dikemas_kini_oleh) VALUES (@kod, @Kumpulan, upper(@Warna), @namaEn, @oleh)
            ON CONFLICT (kod) DO UPDATE SET kumpulan = EXCLUDED.kumpulan, warna = EXCLUDED.warna, nama_en = EXCLUDED.nama_en,
                dikemas_kini_oleh = EXCLUDED.dikemas_kini_oleh, dikemas_kini_pada = now()
            """, new { kod, p.Kumpulan, p.Warna, namaEn = Kosong(p.NamaEn), oleh = JejakAudit.Pelaku(user) }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAudit.PaparanModDikemasKini, kod, p, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    // ------------------------------------------------------------------ booking links

    private static async Task<IResult> SenaraiTempahan(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<PautanTempahanAdmin>(new CommandDefinition("""
            SELECT id AS Id, nama AS Nama, jenis AS Jenis, templat_url AS TemplatUrl, susunan AS Susunan, aktif AS Aktif
            FROM jp.pautan_tempahan ORDER BY susunan, nama
            """, cancellationToken: ct)));
    }

    private static Dictionary<string, string[]> SahkanTempahan(PautanTempahanMasuk t)
    {
        var ralat = new Dictionary<string, string[]>();
        if ((t.Nama?.Trim().Length ?? 0) is < 2 or > 100) ralat["nama"] = ["Nama mesti 2 hingga 100 aksara."];
        if (t.Jenis is not ("TEKSI" or "EHAILING")) ralat["jenis"] = ["Jenis mesti TEKSI atau EHAILING."];
        var u = t.TemplatUrl?.Trim() ?? "";
        // https links, or an app's own scheme (e.g. grab://). javascript:, data:, file: and plain http are refused.
        if (u.Length is 0 or > 1000 || !Regex.IsMatch(u, "^(https://|[a-z][a-z0-9+.-]{1,30}://)")
            || Regex.IsMatch(u, "^(javascript|data|file|vbscript|http):", RegexOptions.IgnoreCase))
            ralat["templatUrl"] = ["Templat mesti bermula dengan https:// atau skema aplikasi (cth. namaapl://)."];
        return ralat;
    }

    private static async Task<IResult> CiptaTempahan(PautanTempahanMasuk t, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit,
        CancellationToken ct)
    {
        var ralat = SahkanTempahan(t);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var id = await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
            INSERT INTO jp.pautan_tempahan (nama, jenis, templat_url, susunan, aktif, dikemas_kini_oleh)
            VALUES (@nama, @Jenis, @url, @Susunan, @Aktif, @oleh) RETURNING id
            """, new { nama = t.Nama.Trim(), t.Jenis, url = t.TemplatUrl.Trim(), t.Susunan, t.Aktif, oleh = JejakAudit.Pelaku(user) }, tx,
            cancellationToken: ct));
        await audit.RekodAsync(TindakanAudit.PautanTempahanDikemasKini, t.Nama.Trim(), new { id, t.Jenis, t.TemplatUrl }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/jp/urus/rangkaian/tempahan/{id}", new { id });
    }

    private static async Task<IResult> KemasKiniTempahan(int id, PautanTempahanMasuk t, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit,
        CancellationToken ct)
    {
        var ralat = SahkanTempahan(t);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var n = await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE jp.pautan_tempahan SET nama = @nama, jenis = @Jenis, templat_url = @url, susunan = @Susunan, aktif = @Aktif,
                   dikemas_kini_oleh = @oleh, dikemas_kini_pada = now()
            WHERE id = @id
            """, new { id, nama = t.Nama.Trim(), t.Jenis, url = t.TemplatUrl.Trim(), t.Susunan, t.Aktif, oleh = JejakAudit.Pelaku(user) }, tx,
            cancellationToken: ct));
        if (n == 0) return TypedResults.NotFound();
        await audit.RekodAsync(TindakanAudit.PautanTempahanDikemasKini, t.Nama.Trim(), new { id, t.Jenis, t.TemplatUrl, t.Aktif }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> PadamTempahan(int id, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var nama = await conn.ExecuteScalarAsync<string?>(new CommandDefinition("DELETE FROM jp.pautan_tempahan WHERE id = @id RETURNING nama",
            new { id }, tx, cancellationToken: ct));
        if (nama is null) return TypedResults.NotFound();
        await audit.RekodAsync(TindakanAudit.PautanTempahanDikemasKini, nama, new { id, dipadam = true }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }
}
