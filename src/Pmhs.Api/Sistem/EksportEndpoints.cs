using System.Security.Claims;
using Dapper;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Sistem;

public sealed record EksportMasuk(string Tajuk, string Sumber, string Format, int BilBaris);

public sealed record RekodEksport(long Id, DateTimeOffset Masa, string Pelaku, string Tajuk, string Sumber, string Format, int BilBaris, string? AlamatIp);

public sealed record HalamanEksport(int Halaman, bool AdaSeterusnya, IReadOnlyList<RekodEksport> Rekod);

/// <summary>
/// Report export log ("log eksport laporan", proposal 3.3). Every CSV/Excel/GPX/KML file a user downloads is recorded in
/// the append-only tadbir.log_eksport: who, what (title and the API query), format, row count and IP. The portal's
/// shared export (any list page) reports through POST /api/eksport/log; the API's own file endpoints call
/// <see cref="RekodAsync"/> directly.
/// </summary>
public static class EksportEndpoints
{
    public const string KunciBarisMaks = "eksport.baris_maks";
    private static readonly HashSet<string> Format = ["CSV", "XLSX", "GPX", "KML", "CETAK"];

    public static IEndpointRouteBuilder MapEksport(this IEndpointRouteBuilder app, RouteGroupBuilder pentadbiran)
    {
        var g = app.MapGroup("/api/eksport").WithTags("Eksport laporan")
            .RequireAuthorization(p => p.RequireRole(Peranan.PentadbirSistem, Peranan.PegawaiBppp, Peranan.PegawaiBat, Peranan.PegawaiUppl, Peranan.PengendaliSyarikat));
        g.MapGet("/tetapan", Tetapan);
        g.MapPost("/log", Log);
        pentadbiran.MapGet("/log-eksport", Senarai);
        return app;
    }

    private static async Task<IResult> Tetapan(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var p = await ParameterSistem.BacaAsync(conn, ct);
        return TypedResults.Ok(new { barisMaks = p.GetValueOrDefault(KunciBarisMaks, 50000) });
    }

    private static async Task<IResult> Log(EksportMasuk m, ClaimsPrincipal user, HttpContext http, NpgsqlDataSource db, CancellationToken ct)
    {
        var format = (m.Format ?? "").ToUpperInvariant();
        var ralat = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(m.Tajuk) || m.Tajuk.Length > 200) ralat["tajuk"] = ["Tajuk 1 hingga 200 aksara."];
        if (string.IsNullOrWhiteSpace(m.Sumber) || m.Sumber.Length > 500 || !m.Sumber.StartsWith("api/", StringComparison.Ordinal))
            ralat["sumber"] = ["Sumber mesti laluan API (api/...), maksimum 500 aksara."];
        if (!Format.Contains(format)) ralat["format"] = ["Format tidak dikenali."];
        if (m.BilBaris < 0) ralat["bilBaris"] = ["Bilangan baris tidak sah."];
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);

        await using var conn = await db.OpenConnectionAsync(ct);
        await RekodAsync(conn, null, user, http, m.Tajuk.Trim(), m.Sumber, format, m.BilBaris, ct);
        return TypedResults.NoContent();
    }

    /// <summary>Writes one export record. The portal passes the visitor's address in X-Pmhs-Ip-Awam (trusted only when configured).</summary>
    public static async Task RekodAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, ClaimsPrincipal user, HttpContext http,
        string tajuk, string sumber, string format, int bilBaris, CancellationToken ct)
    {
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO tadbir.log_eksport (pelaku, tajuk, sumber, format, bil_baris, alamat_ip)
            VALUES (@pelaku, @tajuk, @sumber, @format, @bilBaris, @ip)
            """, new
        {
            pelaku = JejakAudit.Pelaku(user),
            tajuk = tajuk.Length > 200 ? tajuk[..200] : tajuk,
            sumber = sumber.Length > 500 ? sumber[..500] : sumber,
            format,
            bilBaris,
            ip = http.Connection.RemoteIpAddress?.ToString(),
        }, tx, cancellationToken: ct));
        MetrikPmhs.EksportDibuat(format);
    }

    private static async Task<IResult> Senarai(string? pelaku, int? halaman, NpgsqlDataSource db, CancellationToken ct)
    {
        const int saiz = 50;
        var h = Math.Clamp(halaman ?? 1, 1, 100_000);
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = (await conn.QueryAsync<RekodEksport>(new CommandDefinition("""
            SELECT id AS Id, masa AS Masa, pelaku AS Pelaku, tajuk AS Tajuk, sumber AS Sumber, format AS Format, bil_baris AS BilBaris, alamat_ip AS AlamatIp
            FROM tadbir.log_eksport
            WHERE (@pelaku::text IS NULL OR pelaku = @pelaku)
            ORDER BY id DESC
            LIMIT @had OFFSET @mula
            """, new { pelaku = string.IsNullOrWhiteSpace(pelaku) ? null : pelaku.Trim(), had = saiz + 1, mula = (h - 1) * saiz }, cancellationToken: ct))).ToList();
        return TypedResults.Ok(new HalamanEksport(h, rows.Count > saiz, rows.Take(saiz).ToList()));
    }
}
