using System.Diagnostics;
using System.Security.Claims;
using Dapper;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Pemandu;

namespace Pmhs.Api.Integrasi;

/// <summary>
/// External API v1 for agency systems (SF-API, "reka bentuk API terbuka"). Read-only, versioned in the path,
/// client-credentials tokens with the sistem-agensi role, rate limited per client, every call logged in
/// integrasi.log_panggilan. OpenAPI document: GET /api/luaran/v1/openapi.json. In production this sits behind Kong.
/// </summary>
public static class LuaranEndpoints
{
    public const string PolisiHadKadar = "luaran";
    public const string NamaDokumen = "luaran-v1";

    public static IEndpointRouteBuilder MapLuaran(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/luaran/v1")
            .WithTags("API luaran v1")
            .WithGroupName(NamaDokumen)
            .RequireAuthorization(Polisi.SistemAgensi)
            .RequireRateLimiting(PolisiHadKadar)
            .AddEndpointFilter(CatatPanggilan);

        g.MapGet("/pemandu/{noKp}", StatusPemandu)
            .WithName("StatusPemandu")
            .WithSummary("Status lesen PSV/GDL, saringan AADK, saman dan skor prestasi pemandu")
            .Produces<StatusPemanduLuaran>()
            .ProducesProblem(StatusCodes.Status404NotFound);
        g.MapGet("/syarikat/{id}/prestasi", PrestasiSyarikat)
            .WithName("PrestasiSyarikat")
            .WithSummary("Ringkasan pematuhan syarikat pengendali (pemandu berisiko, lesen, amaran, aduan)")
            .Produces<PrestasiSyarikatLuaran>()
            .ProducesProblem(StatusCodes.Status404NotFound);
        return app;
    }

    private static async ValueTask<object?> CatatPanggilan(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var jam = Stopwatch.StartNew();
        var http = ctx.HttpContext;
        var klien = http.User.FindFirstValue("azp") ?? http.User.FindFirstValue("client_id") ?? JejakNama(http.User);
        var operasi = http.GetEndpoint()?.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName ?? http.Request.Path.Value ?? "";
        object? hasil = null;
        var status = 500;
        try
        {
            hasil = await next(ctx);
            status = hasil is IStatusCodeHttpResult s ? s.StatusCode ?? 200 : 200;
        }
        finally
        {
            var pencatat = http.RequestServices.GetRequiredService<PencatatIntegrasi>();
            await pencatat.CatatAsync("MASUK", klien, operasi, status is >= 200 and < 400 or 404, jam.ElapsedMilliseconds, status, null, null);
        }
        return hasil;
    }

    private static string JejakNama(ClaimsPrincipal u) => u.Identity?.Name ?? "tidak-diketahui";

    private static async Task<IResult> StatusPemandu(string noKp, NpgsqlDataSource db, RepositoriPemandu repo, CancellationToken ct)
    {
        var kp = RepositoriPemandu.NormalkanKp(noKp);
        if (kp is null) return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["noKp"] = ["No. kad pengenalan mesti 12 digit."] });
        await using var conn = await db.OpenConnectionAsync(ct);
        var d = await conn.QuerySingleOrDefaultAsync<(Guid Id, DateTimeOffset? Disemak)?>(new CommandDefinition(
            "SELECT id, agensi_disemak_pada FROM pemandu.pemandu WHERE no_kp_indeks = pemandu.kp_indeks(@kp)", new { kp }, cancellationToken: ct));
        if (d is null) return TypedResults.NotFound();
        var p = await RepositoriPemandu.ParameterAsync(conn, ct);
        var r = (await repo.RingkasanAsync(conn, d.Value.Id, p, [], ct))!;
        return TypedResults.Ok(new StatusPemanduLuaran(kp, r.Nama, r.Status, r.SyarikatId, r.LesenPsv, r.LesenGdl, r.StatusSaringan, r.TarikhSaringan,
            r.Prestasi.SamanBelumSelesai, r.Prestasi.AduanBerasas, r.Prestasi.Skor, r.Prestasi.KategoriRisiko, r.Prestasi.TetingkapHari, r.AgensiDisemakPada));
    }

    /// <summary>
    /// UPPL user story: find operators that fail to monitor their drivers. Driver risk is computed per driver, so this
    /// is O(drivers of the company); fine for one company per call.
    /// </summary>
    private static async Task<IResult> PrestasiSyarikat(string id, NpgsqlDataSource db, RepositoriPemandu repo, CancellationToken ct)
    {
        id = id.Trim().ToUpperInvariant();
        await using var conn = await db.OpenConnectionAsync(ct);
        var s = await conn.QuerySingleOrDefaultAsync<(string Nama, bool Aktif)?>(new CommandDefinition(
            "SELECT nama, aktif FROM teras.syarikat WHERE id = @id", new { id }, cancellationToken: ct));
        if (s is null) return TypedResults.NotFound();
        var p = await RepositoriPemandu.ParameterAsync(conn, ct);
        var pemandu = (await conn.QueryAsync<Guid>(new CommandDefinition("SELECT id FROM pemandu.pemandu WHERE syarikat_id = @id", new { id }, cancellationToken: ct))).ToList();
        int tinggi = 0, psvTidakSah = 0, saringanGagal = 0;
        foreach (var pid in pemandu)
        {
            var r = (await repo.RingkasanAsync(conn, pid, p, [], ct))!;
            if (r.Prestasi.KategoriRisiko == "TINGGI") tinggi++;
            if (r.LesenPsv is not { Status: "SAH" } && r.LesenGdl is not { Status: "SAH" }) psvTidakSah++;
            if (r.StatusSaringan == "GAGAL") saringanGagal++;
        }
        var (amaran, belumDiakui, aduan) = await conn.QuerySingleAsync<(int, int, int)>(new CommandDefinition("""
            SELECT (SELECT count(*)::int FROM telematik.amaran WHERE syarikat_id = @id AND masa > now() - interval '30 days'),
                   (SELECT count(*)::int FROM telematik.amaran WHERE syarikat_id = @id AND masa > now() - interval '30 days' AND diakui_pada IS NULL),
                   (SELECT count(*)::int FROM pemandu.aduan WHERE syarikat_id = @id AND berasas AND dicipta_pada > now() - interval '90 days')
            """, new { id }, cancellationToken: ct));
        var penilaian = await AwamEndpoints.PenilaianSyarikatAsync(conn, id, ct);
        return TypedResults.Ok(new PrestasiSyarikatLuaran(id, s.Value.Nama, s.Value.Aktif, pemandu.Count, tinggi, psvTidakSah, saringanGagal,
            amaran, belumDiakui, aduan, penilaian));
    }
}
