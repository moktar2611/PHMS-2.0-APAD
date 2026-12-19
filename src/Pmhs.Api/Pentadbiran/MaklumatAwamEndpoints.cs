using System.Globalization;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Dapper;
using Npgsql;

namespace Pmhs.Api.Pentadbiran;

public sealed record Pejabat(int Id, string Nama, string Wilayah, string Alamat, string? Telefon, string? Faks, string? WaktuOperasi,
    short Susunan, bool Aktif, string? SumberUrl, DateTimeOffset DikemasKiniPada);

public sealed record PejabatMasuk(string Nama, string Wilayah, string Alamat, string? Telefon, string? Faks, string? WaktuOperasi,
    short Susunan, bool Aktif, string? SumberUrl);

public sealed record TalianAwam(int Id, string Label, string Nilai, string? Pautan, bool DiKaki, short Susunan, bool Aktif, string? SumberUrl,
    DateTimeOffset DikemasKiniPada);

public sealed record TalianAwamMasuk(string Label, string Nilai, string? Pautan, bool DiKaki, short Susunan, bool Aktif, string? SumberUrl);

public sealed record SoalanLazim(int Id, string Kategori, string Soalan, string Jawapan, short Susunan, bool Aktif, string? SumberUrl,
    DateTimeOffset DikemasKiniPada);

public sealed record SoalanLazimMasuk(string Kategori, string Soalan, string Jawapan, short Susunan, bool Aktif, string? SumberUrl);

/// <summary>What the public portal shows about APAD: offices, helplines and FAQ (active rows only).</summary>
public sealed record MaklumatAwam(IEnumerable<Pejabat> Pejabat, IEnumerable<TalianAwam> Talian, IEnumerable<SoalanLazim> SoalanLazim);

/// <summary>
/// Public information about APAD (Hubungi kami, Soalan lazim, footer helplines). Seeded from the official APAD portal in
/// V0010 and kept by the administrator in Pentadbiran > Maklumat awam, so nothing here is hard-coded.
/// </summary>
public static partial class MaklumatAwamEndpoints
{
    public const string AuditPejabat = "PEJABAT_DIKEMAS_KINI";
    public const string AuditTalian = "TALIAN_AWAM_DIKEMAS_KINI";
    public const string AuditSoalan = "SOALAN_LAZIM_DIKEMAS_KINI";

    private const string PilihPejabat = """
        SELECT id AS Id, nama AS Nama, wilayah AS Wilayah, alamat AS Alamat, telefon AS Telefon, faks AS Faks, waktu_operasi AS WaktuOperasi,
               susunan AS Susunan, aktif AS Aktif, sumber_url AS SumberUrl, dikemas_kini_pada AS DikemasKiniPada
        FROM tadbir.pejabat
        """;

    private const string PilihTalian = """
        SELECT id AS Id, label AS Label, nilai AS Nilai, pautan AS Pautan, di_kaki AS DiKaki, susunan AS Susunan, aktif AS Aktif,
               sumber_url AS SumberUrl, dikemas_kini_pada AS DikemasKiniPada
        FROM tadbir.talian_awam
        """;

    private const string PilihSoalan = """
        SELECT id AS Id, kategori AS Kategori, soalan AS Soalan, jawapan AS Jawapan, susunan AS Susunan, aktif AS Aktif,
               sumber_url AS SumberUrl, dikemas_kini_pada AS DikemasKiniPada
        FROM tadbir.soalan_lazim
        """;

    public static IEndpointRouteBuilder MapMaklumatAwam(this IEndpointRouteBuilder app, RouteGroupBuilder admin)
    {
        app.MapGet("/api/awam/maklumat", Awam).WithTags("Modul Awam").AllowAnonymous();
        app.MapGet("/api/awam/kategori-lesen", KategoriLesen).WithTags("Modul Awam").AllowAnonymous();

        admin.MapGet("/maklumat-awam", Semua);
        admin.MapPost("/pejabat", (PejabatMasuk p, NpgsqlDataSource db, JejakAudit a, ClaimsPrincipal u, CancellationToken ct) => SimpanPejabat(null, p, db, a, u, ct));
        admin.MapPut("/pejabat/{id:int}", (int id, PejabatMasuk p, NpgsqlDataSource db, JejakAudit a, ClaimsPrincipal u, CancellationToken ct) => SimpanPejabat(id, p, db, a, u, ct));
        admin.MapPost("/talian-awam", (TalianAwamMasuk t, NpgsqlDataSource db, JejakAudit a, ClaimsPrincipal u, CancellationToken ct) => SimpanTalian(null, t, db, a, u, ct));
        admin.MapPut("/talian-awam/{id:int}", (int id, TalianAwamMasuk t, NpgsqlDataSource db, JejakAudit a, ClaimsPrincipal u, CancellationToken ct) => SimpanTalian(id, t, db, a, u, ct));
        admin.MapPost("/soalan-lazim", (SoalanLazimMasuk s, NpgsqlDataSource db, JejakAudit a, ClaimsPrincipal u, CancellationToken ct) => SimpanSoalan(null, s, db, a, u, ct));
        admin.MapPut("/soalan-lazim/{id:int}", (int id, SoalanLazimMasuk s, NpgsqlDataSource db, JejakAudit a, ClaimsPrincipal u, CancellationToken ct) => SimpanSoalan(id, s, db, a, u, ct));
        return app;
    }

    private static async Task<MaklumatAwam> BacaAsync(NpgsqlConnection conn, bool aktifSahaja, CancellationToken ct)
    {
        var syarat = aktifSahaja ? " WHERE aktif" : "";
        var pejabat = await conn.QueryAsync<Pejabat>(new CommandDefinition(PilihPejabat + syarat + " ORDER BY susunan, nama", cancellationToken: ct));
        var talian = await conn.QueryAsync<TalianAwam>(new CommandDefinition(PilihTalian + syarat + " ORDER BY susunan, label", cancellationToken: ct));
        var soalan = await conn.QueryAsync<SoalanLazim>(new CommandDefinition(PilihSoalan + syarat + " ORDER BY susunan, id", cancellationToken: ct));
        return new MaklumatAwam(pejabat, talian, soalan);
    }

    private static async Task<IResult> Awam(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await BacaAsync(conn, true, ct));
    }

    /// <summary>Licence classes with a description (kategori_permit), for the public "Kategori lesen" page. Rows without one stay internal.</summary>
    private static async Task<IResult> KategoriLesen(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<KategoriPermit>(new CommandDefinition("""
            SELECT kod AS Kod, nama AS Nama, kumpulan AS Kumpulan, mod_kod AS ModKod, keterangan AS Keterangan, sumber_url AS SumberUrl
            FROM teras.kategori_permit WHERE keterangan IS NOT NULL ORDER BY kumpulan, nama
            """, cancellationToken: ct)));
    }

    private static async Task<IResult> Semua(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await BacaAsync(conn, false, ct));
    }

    [GeneratedRegex("^https?://[^\\s]{3,500}$")]
    private static partial Regex UrlSah();

    [GeneratedRegex("^(https?://[^\\s]{3,500}|tel:\\+?[0-9]{6,15}|mailto:[^@\\s]{1,64}@[^@\\s]{1,190})$")]
    private static partial Regex PautanSah();

    private static string? Kosong(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static void Panjang(Dictionary<string, string[]> r, string medan, string? nilai, int min, int maks, string label, bool wajib = true)
    {
        var n = nilai?.Trim().Length ?? 0;
        if ((wajib || n > 0) && (n < min || n > maks)) r[medan] = [$"{label} mesti {min} hingga {maks} aksara."];
    }

    private static void Url(Dictionary<string, string[]> r, string? url)
    {
        if (Kosong(url) is { } u && !UrlSah().IsMatch(u)) r["sumberUrl"] = ["URL sumber mesti bermula dengan http:// atau https://."];
    }

    private static string Id(int id) => id.ToString(CultureInfo.InvariantCulture);

    private static async Task<IResult> SimpanPejabat(int? id, PejabatMasuk p, NpgsqlDataSource db, JejakAudit audit, ClaimsPrincipal user, CancellationToken ct)
    {
        var r = new Dictionary<string, string[]>();
        Panjang(r, "nama", p.Nama, 3, 200, "Nama pejabat");
        Panjang(r, "wilayah", p.Wilayah, 2, 60, "Wilayah");
        Panjang(r, "alamat", p.Alamat, 5, 500, "Alamat");
        Panjang(r, "telefon", p.Telefon, 1, 100, "Telefon", false);
        Panjang(r, "faks", p.Faks, 1, 100, "Faks", false);
        Panjang(r, "waktuOperasi", p.WaktuOperasi, 1, 1000, "Waktu operasi", false);
        Url(r, p.SumberUrl);
        if (r.Count > 0) return TypedResults.ValidationProblem(r);
        var param = new
        {
            id,
            nama = p.Nama.Trim(),
            wilayah = p.Wilayah.Trim(),
            alamat = p.Alamat.Trim(),
            telefon = Kosong(p.Telefon),
            faks = Kosong(p.Faks),
            waktu = Kosong(p.WaktuOperasi),
            p.Susunan,
            p.Aktif,
            sumber = Kosong(p.SumberUrl),
            oleh = JejakAudit.Pelaku(user),
        };
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        int? hasil = id is null
            ? await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
                INSERT INTO tadbir.pejabat (nama, wilayah, alamat, telefon, faks, waktu_operasi, susunan, aktif, sumber_url, dikemas_kini_oleh)
                VALUES (@nama, @wilayah, @alamat, @telefon, @faks, @waktu, @Susunan, @Aktif, @sumber, @oleh) RETURNING id
                """, param, tx, cancellationToken: ct))
            : await conn.ExecuteScalarAsync<int?>(new CommandDefinition("""
                UPDATE tadbir.pejabat SET nama = @nama, wilayah = @wilayah, alamat = @alamat, telefon = @telefon, faks = @faks, waktu_operasi = @waktu,
                       susunan = @Susunan, aktif = @Aktif, sumber_url = @sumber, dikemas_kini_oleh = @oleh, dikemas_kini_pada = now()
                WHERE id = @id RETURNING id
                """, param, tx, cancellationToken: ct));
        if (hasil is null) return TypedResults.NotFound();
        await audit.RekodAsync(AuditPejabat, "pejabat:" + Id(hasil.Value), new { p.Nama, p.Aktif }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return id is null ? TypedResults.Created($"/api/pentadbiran/pejabat/{hasil}", new { id = hasil }) : TypedResults.Ok(new { id = hasil });
    }

    private static async Task<IResult> SimpanTalian(int? id, TalianAwamMasuk t, NpgsqlDataSource db, JejakAudit audit, ClaimsPrincipal user, CancellationToken ct)
    {
        var r = new Dictionary<string, string[]>();
        Panjang(r, "label", t.Label, 2, 100, "Label");
        Panjang(r, "nilai", t.Nilai, 2, 200, "Nilai");
        if (Kosong(t.Pautan) is { } pautan && !PautanSah().IsMatch(pautan))
            r["pautan"] = ["Pautan mesti bermula dengan https://, tel: atau mailto:."];
        Url(r, t.SumberUrl);
        if (r.Count > 0) return TypedResults.ValidationProblem(r);
        var param = new
        {
            id,
            label = t.Label.Trim(),
            nilai = t.Nilai.Trim(),
            pautan = Kosong(t.Pautan),
            t.DiKaki,
            t.Susunan,
            t.Aktif,
            sumber = Kosong(t.SumberUrl),
            oleh = JejakAudit.Pelaku(user),
        };
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        int? hasil = id is null
            ? await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
                INSERT INTO tadbir.talian_awam (label, nilai, pautan, di_kaki, susunan, aktif, sumber_url, dikemas_kini_oleh)
                VALUES (@label, @nilai, @pautan, @DiKaki, @Susunan, @Aktif, @sumber, @oleh) RETURNING id
                """, param, tx, cancellationToken: ct))
            : await conn.ExecuteScalarAsync<int?>(new CommandDefinition("""
                UPDATE tadbir.talian_awam SET label = @label, nilai = @nilai, pautan = @pautan, di_kaki = @DiKaki, susunan = @Susunan, aktif = @Aktif,
                       sumber_url = @sumber, dikemas_kini_oleh = @oleh, dikemas_kini_pada = now()
                WHERE id = @id RETURNING id
                """, param, tx, cancellationToken: ct));
        if (hasil is null) return TypedResults.NotFound();
        await audit.RekodAsync(AuditTalian, "talian:" + Id(hasil.Value), new { t.Label, t.Nilai, t.Aktif }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return id is null ? TypedResults.Created($"/api/pentadbiran/talian-awam/{hasil}", new { id = hasil }) : TypedResults.Ok(new { id = hasil });
    }

    private static async Task<IResult> SimpanSoalan(int? id, SoalanLazimMasuk s, NpgsqlDataSource db, JejakAudit audit, ClaimsPrincipal user, CancellationToken ct)
    {
        var r = new Dictionary<string, string[]>();
        Panjang(r, "kategori", s.Kategori, 2, 60, "Kategori");
        Panjang(r, "soalan", s.Soalan, 5, 300, "Soalan");
        Panjang(r, "jawapan", s.Jawapan, 5, 4000, "Jawapan");
        Url(r, s.SumberUrl);
        if (r.Count > 0) return TypedResults.ValidationProblem(r);
        var param = new
        {
            id,
            kategori = s.Kategori.Trim(),
            soalan = s.Soalan.Trim(),
            jawapan = s.Jawapan.Trim(),
            s.Susunan,
            s.Aktif,
            sumber = Kosong(s.SumberUrl),
            oleh = JejakAudit.Pelaku(user),
        };
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        int? hasil = id is null
            ? await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
                INSERT INTO tadbir.soalan_lazim (kategori, soalan, jawapan, susunan, aktif, sumber_url, dikemas_kini_oleh)
                VALUES (@kategori, @soalan, @jawapan, @Susunan, @Aktif, @sumber, @oleh) RETURNING id
                """, param, tx, cancellationToken: ct))
            : await conn.ExecuteScalarAsync<int?>(new CommandDefinition("""
                UPDATE tadbir.soalan_lazim SET kategori = @kategori, soalan = @soalan, jawapan = @jawapan, susunan = @Susunan, aktif = @Aktif,
                       sumber_url = @sumber, dikemas_kini_oleh = @oleh, dikemas_kini_pada = now()
                WHERE id = @id RETURNING id
                """, param, tx, cancellationToken: ct));
        if (hasil is null) return TypedResults.NotFound();
        await audit.RekodAsync(AuditSoalan, "soalan:" + Id(hasil.Value), new { s.Soalan, s.Aktif }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return id is null ? TypedResults.Created($"/api/pentadbiran/soalan-lazim/{hasil}", new { id = hasil }) : TypedResults.Ok(new { id = hasil });
    }
}
