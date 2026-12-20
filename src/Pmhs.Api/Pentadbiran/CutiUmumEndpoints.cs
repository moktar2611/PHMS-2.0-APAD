using Dapper;
using Npgsql;

namespace Pmhs.Api.Pentadbiran;

public sealed record CutiUmum(int Id, DateOnly Tarikh, string Nama, string? Catatan, bool Aktif);

public sealed record CutiUmumMasuk(DateOnly Tarikh, string Nama, string? Catatan = null, bool Aktif = true);

/// <summary>
/// Public holidays (Pentadbiran > Cuti umum). Bus BOP trips follow each schedule's holiday rule on these dates
/// (bas.jadual.cuti). Nationwide holidays only for now; dates come from the federal gazette, entered by an
/// administrator every year (the seeded rows are fixed-date holidays only, to be checked).
/// </summary>
public static class CutiUmumEndpoints
{
    public const string Dicipta = "CUTI_UMUM_DICIPTA";
    public const string DikemasKini = "CUTI_UMUM_DIKEMAS_KINI";
    public const string Dipadam = "CUTI_UMUM_DIPADAM";

    public static RouteGroupBuilder MapCutiUmum(this RouteGroupBuilder admin)
    {
        admin.MapGet("/cuti-umum", Senarai);
        admin.MapPost("/cuti-umum", Cipta);
        admin.MapPut("/cuti-umum/{id:int}", KemasKini);
        admin.MapDelete("/cuti-umum/{id:int}", Padam);
        return admin;
    }

    private const string Pilih = "SELECT id AS Id, tarikh AS Tarikh, nama AS Nama, catatan AS Catatan, aktif AS Aktif FROM tadbir.cuti_umum";

    private static async Task<IResult> Senarai(int? tahun, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<CutiUmum>(new CommandDefinition(
            Pilih + " WHERE (@tahun::int IS NULL OR extract(year FROM tarikh) = @tahun) ORDER BY tarikh, nama",
            new { tahun }, cancellationToken: ct));
        return TypedResults.Ok(rows.ToList());
    }

    private static Dictionary<string, string[]> Sahkan(CutiUmumMasuk c)
    {
        var ralat = new Dictionary<string, string[]>();
        if ((c.Nama?.Trim().Length ?? 0) is < 2 or > 150) ralat["nama"] = ["Nama cuti mesti 2 hingga 150 aksara."];
        if (c.Catatan?.Length > 500) ralat["catatan"] = ["Catatan tidak boleh melebihi 500 aksara."];
        if (c.Tarikh.Year is < 2000 or > 2100) ralat["tarikh"] = ["Tarikh tidak sah."];
        return ralat;
    }

    private static async Task<IResult> Cipta(CutiUmumMasuk c, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var ralat = Sahkan(c);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        int id;
        try
        {
            id = await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
                INSERT INTO tadbir.cuti_umum (tarikh, nama, catatan, aktif) VALUES (@Tarikh, @Nama, @Catatan, @Aktif) RETURNING id
                """, new { c.Tarikh, Nama = c.Nama.Trim(), Catatan = RujukanEndpoints.Kosong(c.Catatan), c.Aktif }, tx, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["nama"] = ["Cuti dengan nama ini sudah wujud pada tarikh tersebut."] });
        }
        await audit.RekodAsync(Dicipta, id.ToString(System.Globalization.CultureInfo.InvariantCulture), c, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/pentadbiran/cuti-umum/{id}", new { id });
    }

    private static async Task<IResult> KemasKini(int id, CutiUmumMasuk c, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var ralat = Sahkan(c);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        int n;
        try
        {
            n = await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE tadbir.cuti_umum SET tarikh = @Tarikh, nama = @Nama, catatan = @Catatan, aktif = @Aktif, dikemas_kini_pada = now()
                WHERE id = @id
                """, new { id, c.Tarikh, Nama = c.Nama.Trim(), Catatan = RujukanEndpoints.Kosong(c.Catatan), c.Aktif }, tx, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["nama"] = ["Cuti dengan nama ini sudah wujud pada tarikh tersebut."] });
        }
        if (n == 0) return TypedResults.NotFound();
        await audit.RekodAsync(DikemasKini, id.ToString(System.Globalization.CultureInfo.InvariantCulture), c, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> Padam(int id, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var c = await conn.QuerySingleOrDefaultAsync<CutiUmum>(new CommandDefinition(
            Pilih + " WHERE id = @id FOR UPDATE", new { id }, tx, cancellationToken: ct));
        if (c is null) return TypedResults.NotFound();
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM tadbir.cuti_umum WHERE id = @id", new { id }, tx, cancellationToken: ct));
        await audit.RekodAsync(Dipadam, id.ToString(System.Globalization.CultureInfo.InvariantCulture), c, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }
}
