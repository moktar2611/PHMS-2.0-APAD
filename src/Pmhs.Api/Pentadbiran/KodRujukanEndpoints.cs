using System.Security.Claims;
using System.Text.RegularExpressions;
using Dapper;
using Npgsql;
using Pmhs.Api.Auth;

namespace Pmhs.Api.Pentadbiran;

public sealed record KategoriKod(string Kod, string Nama, string? Keterangan, bool BolehTambah);

public sealed record ItemKod(string Kategori, string Kod, string Nama, string? Keterangan, int Susunan, bool Aktif,
    DateTimeOffset DikemasKiniPada, string DikemasKiniOleh);

public sealed record KodMasuk(string Kod, string Nama, string? Keterangan = null, int Susunan = 100, bool Aktif = true);

/// <summary>
/// Shared, admin-editable code lists (tadbir.kategori_kod / tadbir.senarai_kod). Any signed-in user can
/// read them, for labels and drop-downs; only administrators change them. A module that owns a list
/// creates its category and starting codes in a migration and reads them with <see cref="SenaraiAsync"/>.
/// </summary>
public static partial class KodRujukanEndpoints
{
    public static IEndpointRouteBuilder MapKodRujukan(this IEndpointRouteBuilder app, RouteGroupBuilder admin)
    {
        // Labels are needed by every screen, including company users and machine accounts' tooling.
        app.MapGet("/api/rujukan/kod", SemuaKod).WithTags("Rujukan");
        app.MapGet("/api/rujukan/kod/{kategori}", KodKategori).WithTags("Rujukan");

        admin.MapGet("/kategori-kod", SenaraiKategori);
        admin.MapPost("/kod/{kategori}", Cipta);
        admin.MapPut("/kod/{kategori}/{kod}", KemasKini);
        return app;
    }

    private const string PilihKod = """
        SELECT kategori AS Kategori, kod AS Kod, nama AS Nama, keterangan AS Keterangan, susunan::int AS Susunan,
               aktif AS Aktif, dikemas_kini_pada AS DikemasKiniPada, dikemas_kini_oleh AS DikemasKiniOleh
        FROM tadbir.senarai_kod
        """;

    /// <summary>Codes of one category in display order. Pass aktifSahaja for drop-downs; labels need inactive ones too.</summary>
    public static async Task<IReadOnlyList<ItemKod>> SenaraiAsync(NpgsqlConnection conn, string kategori, bool aktifSahaja, CancellationToken ct) =>
        (await conn.QueryAsync<ItemKod>(new CommandDefinition(
            PilihKod + " WHERE kategori = @kategori AND (aktif OR NOT @aktifSahaja) ORDER BY susunan, nama",
            new { kategori, aktifSahaja }, cancellationToken: ct))).ToList();

    private static async Task<IResult> SemuaKod(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<ItemKod>(new CommandDefinition(PilihKod + " ORDER BY kategori, susunan, nama", cancellationToken: ct)));
    }

    private static async Task<IResult> KodKategori(string kategori, bool? aktif, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await SenaraiAsync(conn, kategori, aktif == true, ct));
    }

    private static async Task<IResult> SenaraiKategori(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<KategoriKod>(new CommandDefinition(
            "SELECT kod AS Kod, nama AS Nama, keterangan AS Keterangan, boleh_tambah AS BolehTambah FROM tadbir.kategori_kod ORDER BY nama",
            cancellationToken: ct)));
    }

    internal static Dictionary<string, string[]> Sahkan(KodMasuk k)
    {
        var ralat = new Dictionary<string, string[]>();
        if (!KodSah().IsMatch((k.Kod ?? "").Trim().ToUpperInvariant()))
            ralat["kod"] = ["Kod mesti 1 hingga 64 aksara: huruf besar, nombor, sempang atau garis bawah."];
        if ((k.Nama?.Trim().Length ?? 0) is < 1 or > 200) ralat["nama"] = ["Nama wajib diisi (maksimum 200 aksara)."];
        if (k.Keterangan?.Length > 500) ralat["keterangan"] = ["Keterangan maksimum 500 aksara."];
        if (k.Susunan is < 0 or > 9999) ralat["susunan"] = ["Susunan mesti antara 0 dan 9999."];
        return ralat;
    }

    private static async Task<IResult> Cipta(string kategori, KodMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var ralat = Sahkan(masuk);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        var k = Normalkan(masuk);

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var bolehTambah = await conn.QuerySingleOrDefaultAsync<bool?>(new CommandDefinition(
            "SELECT boleh_tambah FROM tadbir.kategori_kod WHERE kod = @kategori", new { kategori }, tx, cancellationToken: ct));
        if (bolehTambah is null) return TypedResults.NotFound();
        if (bolehTambah == false)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["kod"] = ["Kod dalam kategori ini dijana oleh sistem. Hanya label, susunan dan status boleh diubah."],
            });
        }

        try
        {
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO tadbir.senarai_kod (kategori, kod, nama, keterangan, susunan, aktif, dikemas_kini_oleh)
                VALUES (@Kategori, @Kod, @Nama, @Keterangan, @Susunan, @Aktif, @Oleh)
                """, new { Kategori = kategori, k.Kod, k.Nama, k.Keterangan, k.Susunan, k.Aktif, Oleh = JejakAudit.Pelaku(user) },
                tx, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["kod"] = [$"Kod {k.Kod} sudah wujud."] });
        }
        await audit.RekodAsync(TindakanAudit.KodDicipta, $"{kategori}/{k.Kod}", k, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/rujukan/kod/{kategori}", k);
    }

    private static async Task<IResult> KemasKini(string kategori, string kod, KodMasuk masuk, ClaimsPrincipal user,
        NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var ralat = Sahkan(masuk with { Kod = kod });
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        var k = Normalkan(masuk with { Kod = kod });

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var sebelum = await conn.QuerySingleOrDefaultAsync<KodMasuk>(new CommandDefinition("""
            SELECT kod AS Kod, nama AS Nama, keterangan AS Keterangan, susunan::int AS Susunan, aktif AS Aktif
            FROM tadbir.senarai_kod WHERE kategori = @kategori AND kod = @Kod FOR UPDATE
            """, new { kategori, k.Kod }, tx, cancellationToken: ct));
        if (sebelum is null) return TypedResults.NotFound();

        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE tadbir.senarai_kod
            SET nama = @Nama, keterangan = @Keterangan, susunan = @Susunan, aktif = @Aktif, dikemas_kini_pada = now(), dikemas_kini_oleh = @Oleh
            WHERE kategori = @Kategori AND kod = @Kod
            """, new { Kategori = kategori, k.Kod, k.Nama, k.Keterangan, k.Susunan, k.Aktif, Oleh = JejakAudit.Pelaku(user) },
            tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAudit.KodDikemasKini, $"{kategori}/{k.Kod}", new { sebelum, selepas = k }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(k);
    }

    private static KodMasuk Normalkan(KodMasuk k) =>
        new(k.Kod.Trim().ToUpperInvariant(), k.Nama.Trim(), RujukanEndpoints.Kosong(k.Keterangan), k.Susunan, k.Aktif);

    [GeneratedRegex("^[A-Z0-9_-]{1,64}$")]
    private static partial Regex KodSah();
}
