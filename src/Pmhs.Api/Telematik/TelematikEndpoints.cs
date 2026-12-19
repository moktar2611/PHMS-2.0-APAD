using System.Security.Claims;
using Dapper;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Telematik;

public sealed record KedudukanMasuk(
    DateTimeOffset Masa,
    string NoPendaftaran,
    string SyarikatId,
    double Latitud,
    double Longitud,
    float? KelajuanKmj,
    float? ArahDarjah);

public sealed record KedudukanTerkini(
    string NoPendaftaran,
    string SyarikatId,
    DateTimeOffset Masa,
    double Latitud,
    double Longitud,
    float? KelajuanKmj);

public static class TelematikEndpoints
{
    public static RouteGroupBuilder MapTelematik(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/api/telematik").WithTags("Telematik");

        group.MapPost("/kedudukan", HantarKedudukan).RequireAuthorization(Polisi.HantarTelematik);
        group.MapGet("/kedudukan-terkini", KedudukanTerkiniAsync).RequireAuthorization(Polisi.PemantauanTelematik);

        return group;
    }

    internal static IReadOnlyList<string> Sahkan(KedudukanMasuk k)
    {
        var ralat = new List<string>();
        if (string.IsNullOrWhiteSpace(k.NoPendaftaran)) ralat.Add("NoPendaftaran wajib diisi.");
        if (string.IsNullOrWhiteSpace(k.SyarikatId)) ralat.Add("SyarikatId wajib diisi.");
        if (k.Latitud is < -90 or > 90) ralat.Add("Latitud mesti antara -90 dan 90.");
        if (k.Longitud is < -180 or > 180) ralat.Add("Longitud mesti antara -180 dan 180.");
        if (k.KelajuanKmj is < 0) ralat.Add("KelajuanKmj tidak boleh negatif.");
        return ralat;
    }

    private static async Task<IResult> HantarKedudukan(
        KedudukanMasuk[] kedudukan, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        if (kedudukan.Length is 0 or > 1000)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["kedudukan"] = ["Hantar antara 1 dan 1000 rekod setiap permintaan."],
            });
        }

        var ralat = kedudukan
            .Select((k, i) => (i, mesej: Sahkan(k)))
            .Where(x => x.mesej.Count > 0)
            .ToDictionary(x => $"[{x.i}]", x => x.mesej.ToArray());
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);

        // The client id of the provider's service account identifies the data source.
        var sumber = user.FindFirstValue("azp") ?? "tidak-diketahui";

        const string sql = """
            INSERT INTO telematik.kedudukan (masa, no_pendaftaran, syarikat_id, lokasi, kelajuan_kmj, arah_darjah, sumber)
            VALUES (@Masa, @NoPendaftaran, @SyarikatId,
                    ST_SetSRID(ST_MakePoint(@Longitud, @Latitud), 4326)::geography,
                    @KelajuanKmj, @ArahDarjah, @Sumber)
            """;

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition(sql,
            kedudukan.Select(k => new { k.Masa, k.NoPendaftaran, k.SyarikatId, k.Longitud, k.Latitud, k.KelajuanKmj, k.ArahDarjah, Sumber = sumber }),
            tx, cancellationToken: ct));
        var amaran = await SemakLajuBerlebihanAsync(conn, tx, kedudukan, ct);
        await tx.CommitAsync(ct);

        return TypedResults.Accepted((string?)null, new { diterima = kedudukan.Length, amaran });
    }

    /// <summary>
    /// First alert rule for the dashboard: speed above the vehicle's limit raises one LAJU_BERLEBIHAN alert,
    /// then stays quiet for that vehicle for amaran.tempoh_senyap_laju_minit. It is KRITIKAL when the speed is
    /// amaran.laju_kritikal_lebih_kmj or more above the limit.
    /// Limit order: the vehicle's own limit, then its mode's default, then amaran.had_laju_tanpa_daftar_kmj.
    /// GUESS: a single fix over the limit is enough. The SF-TB prototype waits 10 s of sustained speed to
    /// absorb GPS spikes; that belongs to the Q2 trigger engine together with harsh events and geofences.
    /// </summary>
    internal static async Task<int> SemakLajuBerlebihanAsync(NpgsqlConnection conn, NpgsqlTransaction tx, KedudukanMasuk[] kedudukan, CancellationToken ct)
    {
        var laju = kedudukan.Where(k => k.KelajuanKmj is > 0).ToArray();
        if (laju.Length == 0) return 0;

        var p = await ParameterSistem.BacaAsync(conn, ct, tx);
        const string sql = """
            WITH calon AS (
                SELECT DISTINCT ON (c.no_pendaftaran)
                       c.no_pendaftaran, c.syarikat_id, c.masa, c.kelajuan, c.lat, c.lon,
                       COALESCE(k.had_laju_kmj, m.had_laju_lalai_kmj, @HadTanpaDaftar)::real AS had
                FROM unnest(@No::text[], @Syarikat::text[], @Masa::timestamptz[], @Kelajuan::real[], @Lat::float8[], @Lon::float8[])
                     AS c(no_pendaftaran, syarikat_id, masa, kelajuan, lat, lon)
                LEFT JOIN teras.kenderaan k ON k.no_pendaftaran = c.no_pendaftaran AND k.aktif
                LEFT JOIN teras.mod_kenderaan m ON m.kod = k.mod_kod
                WHERE c.kelajuan > COALESCE(k.had_laju_kmj, m.had_laju_lalai_kmj, @HadTanpaDaftar)
                ORDER BY c.no_pendaftaran, c.kelajuan DESC
            )
            INSERT INTO telematik.amaran (masa, no_pendaftaran, syarikat_id, jenis, tahap, mesej, lokasi, nilai, had)
            SELECT c.masa, c.no_pendaftaran, c.syarikat_id, 'LAJU_BERLEBIHAN',
                   CASE WHEN c.kelajuan >= c.had + @LebihKritikal THEN 'KRITIKAL' ELSE 'TINGGI' END,
                   format('Laju berlebihan: %s km/j (had %s km/j)', round(c.kelajuan::numeric), round(c.had::numeric)),
                   ST_SetSRID(ST_MakePoint(c.lon, c.lat), 4326)::geography, c.kelajuan, c.had
            FROM calon c
            WHERE NOT EXISTS (
                SELECT 1 FROM telematik.amaran a
                WHERE a.no_pendaftaran = c.no_pendaftaran AND a.jenis = 'LAJU_BERLEBIHAN'
                  AND a.masa > c.masa - make_interval(mins => @Senyap)
                  AND a.masa <= c.masa + make_interval(mins => @Senyap))
            """;
        return await conn.ExecuteAsync(new CommandDefinition(sql, new
        {
            No = laju.Select(k => k.NoPendaftaran).ToArray(),
            Syarikat = laju.Select(k => k.SyarikatId).ToArray(),
            Masa = laju.Select(k => k.Masa.UtcDateTime).ToArray(),
            Kelajuan = laju.Select(k => k.KelajuanKmj!.Value).ToArray(),
            Lat = laju.Select(k => k.Latitud).ToArray(),
            Lon = laju.Select(k => k.Longitud).ToArray(),
            HadTanpaDaftar = p.GetValueOrDefault(KunciParameter.HadLajuTanpaDaftarKmj, 90),
            Senyap = p.GetValueOrDefault(KunciParameter.TempohSenyapLajuMinit, 5),
            LebihKritikal = p.GetValueOrDefault(KunciParameter.LajuKritikalLebihKmj, 30),
        }, tx, cancellationToken: ct));
    }

    private static async Task<IResult> KedudukanTerkiniAsync(
        ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        // Row-level rule from the proposal: company users only see their own company's vehicles.
        string? syarikat = null;
        if (!user.BolehLihatSemuaSyarikat())
        {
            syarikat = user.SyarikatId();
            if (string.IsNullOrEmpty(syarikat)) return TypedResults.Forbid();
        }

        const string sql = """
            SELECT DISTINCT ON (no_pendaftaran)
                   no_pendaftaran AS NoPendaftaran, syarikat_id AS SyarikatId, masa AS Masa,
                   ST_Y(lokasi::geometry) AS Latitud, ST_X(lokasi::geometry) AS Longitud,
                   kelajuan_kmj AS KelajuanKmj
            FROM telematik.kedudukan
            WHERE masa > now() - INTERVAL '1 day'
              AND (@Syarikat::text IS NULL OR syarikat_id = @Syarikat)
            ORDER BY no_pendaftaran, masa DESC
            LIMIT 5000
            """;

        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<KedudukanTerkini>(new CommandDefinition(sql, new { Syarikat = syarikat }, cancellationToken: ct));
        return TypedResults.Ok(rows);
    }
}
