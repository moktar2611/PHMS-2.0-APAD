using System.Globalization;
using System.Security.Claims;
using Dapper;
using Npgsql;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.PembantuAi;

public sealed record TeksAwam(string Kunci, string Keterangan, string TeksMs, string TeksEn, DateTimeOffset DikemasKiniPada, string DikemasKiniOleh);

public sealed record TeksAwamMasuk(string TeksMs, string TeksEn);

public sealed record CadanganAwam(int Id, string TeksMs, string TeksEn, int Susunan, bool Aktif);

public sealed record CadanganAwamMasuk(string TeksMs, string TeksEn, int Susunan, bool Aktif);

public sealed record RingkasanChatbotAwam(int Hari, long Sesi, long Soalan, long Positif, long Negatif, long Ralat, int PurataMs, int Berjalan);

public sealed record SesiAwamRingkas(Guid Id, string Saluran, string Bahasa, DateTimeOffset DiciptaPada, DateTimeOffset DikemasKiniPada, long Soalan,
    long Positif, long Negatif, string? SoalanPertama);

public sealed record MesejAwam(long Id, string Peranan, string Kandungan, string? Rujukan, string? Model, int? TempohMs, int? MaklumBalas, string? Ulasan,
    DateTimeOffset DiciptaPada);

public sealed record ButiranSesiAwam(Guid Id, string Saluran, string Bahasa, DateTimeOffset DiciptaPada, IReadOnlyList<MesejAwam> Mesej);

/// <summary>
/// Modul Pentadbiran for the public chatbot: the texts visitors see, suggested questions, a usage summary and transcripts
/// with visitor feedback for quality review. Switches, limits and live-data sources are in Parameter sistem (llm_awam.*);
/// the prompt and model are on the SEMBANG_AWAM row of the Pembantu AI screen.
/// </summary>
public static class PentadbiranChatbotAwamEndpoints
{
    public static RouteGroupBuilder MapPentadbiranChatbotAwam(this RouteGroupBuilder admin)
    {
        admin.MapGet("/ai/awam/teks", async (NpgsqlDataSource db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenConnectionAsync(ct);
            return (await conn.QueryAsync<TeksAwam>(new CommandDefinition("""
                SELECT kunci, keterangan, teks_ms AS TeksMs, teks_en AS TeksEn, dikemas_kini_pada AS DikemasKiniPada, dikemas_kini_oleh AS DikemasKiniOleh
                FROM ai.teks_awam ORDER BY array_position(ARRAY['SALAM','PENAFIAN','DIMATIKAN','SIBUK'], kunci)
                """, cancellationToken: ct))).ToList();
        });
        admin.MapPut("/ai/awam/teks/{kunci}", KemasKiniTeks);
        admin.MapGet("/ai/awam/cadangan", async (NpgsqlDataSource db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenConnectionAsync(ct);
            return (await conn.QueryAsync<CadanganAwam>(new CommandDefinition(
                "SELECT id, teks_ms AS TeksMs, teks_en AS TeksEn, susunan::int AS Susunan, aktif FROM ai.cadangan_awam ORDER BY susunan, id", cancellationToken: ct))).ToList();
        });
        admin.MapPost("/ai/awam/cadangan", CiptaCadangan);
        admin.MapPut("/ai/awam/cadangan/{id:int}", KemasKiniCadangan);
        admin.MapDelete("/ai/awam/cadangan/{id:int}", PadamCadangan);
        admin.MapGet("/ai/awam/ringkasan", Ringkasan);
        admin.MapGet("/ai/awam/sesi", SenaraiSesi);
        admin.MapGet("/ai/awam/sesi/{id:guid}", Sesi);
        return admin;
    }

    private static async Task<IResult> KemasKiniTeks(string kunci, TeksAwamMasuk m, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit,
        CancellationToken ct)
    {
        var ms = (m.TeksMs ?? "").Trim();
        var en = (m.TeksEn ?? "").Trim();
        var ralat = new Dictionary<string, string[]>();
        if (ms.Length is < 2 or > 1000) ralat["teksMs"] = ["Teks Bahasa Melayu mesti antara 2 dan 1000 aksara."];
        if (en.Length is < 2 or > 1000) ralat["teksEn"] = ["Teks Bahasa Inggeris mesti antara 2 dan 1000 aksara."];
        if (ralat.Count > 0) return Results.ValidationProblem(ralat);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var n = await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE ai.teks_awam SET teks_ms = @ms, teks_en = @en, dikemas_kini_pada = now(), dikemas_kini_oleh = @oleh WHERE kunci = @kunci
            """, new { ms, en, oleh = JejakAudit.Pelaku(user), kunci }, tx, cancellationToken: ct));
        if (n == 0) return Results.NotFound();
        await audit.RekodAsync(TindakanAudit.TeksChatbotAwamDikemasKini, kunci, new { teksMs = ms, teksEn = en }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static Dictionary<string, string[]> Sahkan(CadanganAwamMasuk m)
    {
        var r = new Dictionary<string, string[]>();
        if ((m.TeksMs ?? "").Trim().Length is < 3 or > 200) r["teksMs"] = ["Soalan Bahasa Melayu mesti antara 3 dan 200 aksara."];
        if ((m.TeksEn ?? "").Trim().Length is < 3 or > 200) r["teksEn"] = ["Soalan Bahasa Inggeris mesti antara 3 dan 200 aksara."];
        if (m.Susunan is < 0 or > 32000) r["susunan"] = ["Susunan mesti antara 0 dan 32000."];
        return r;
    }

    private static async Task<IResult> CiptaCadangan(CadanganAwamMasuk m, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        if (Sahkan(m) is { Count: > 0 } r) return Results.ValidationProblem(r);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var id = await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
            INSERT INTO ai.cadangan_awam (teks_ms, teks_en, susunan, aktif, dikemas_kini_oleh) VALUES (@ms, @en, @Susunan, @Aktif, @oleh) RETURNING id
            """, new { ms = m.TeksMs.Trim(), en = m.TeksEn.Trim(), m.Susunan, m.Aktif, oleh = JejakAudit.Pelaku(user) }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAudit.CadanganChatbotAwamDicipta, id.ToString(CultureInfo.InvariantCulture), new { teksMs = m.TeksMs.Trim() }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return Results.Created($"/api/pentadbiran/ai/awam/cadangan/{id}", new { id });
    }

    private static async Task<IResult> KemasKiniCadangan(int id, CadanganAwamMasuk m, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit,
        CancellationToken ct)
    {
        if (Sahkan(m) is { Count: > 0 } r) return Results.ValidationProblem(r);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var n = await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE ai.cadangan_awam SET teks_ms = @ms, teks_en = @en, susunan = @Susunan, aktif = @Aktif, dikemas_kini_pada = now(), dikemas_kini_oleh = @oleh
            WHERE id = @id
            """, new { id, ms = m.TeksMs.Trim(), en = m.TeksEn.Trim(), m.Susunan, m.Aktif, oleh = JejakAudit.Pelaku(user) }, tx, cancellationToken: ct));
        if (n == 0) return Results.NotFound();
        await audit.RekodAsync(TindakanAudit.CadanganChatbotAwamDikemasKini, id.ToString(CultureInfo.InvariantCulture),
            new { teksMs = m.TeksMs.Trim(), m.Aktif }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> PadamCadangan(int id, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var teks = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "DELETE FROM ai.cadangan_awam WHERE id = @id RETURNING teks_ms", new { id }, tx, cancellationToken: ct));
        if (teks is null) return Results.NotFound();
        await audit.RekodAsync(TindakanAudit.CadanganChatbotAwamDipadam, id.ToString(CultureInfo.InvariantCulture), new { teksMs = teks }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<RingkasanChatbotAwam> Ringkasan(int? hari, NpgsqlDataSource db, PengawalAwam awam, CancellationToken ct)
    {
        var h = Math.Clamp(hari ?? 7, 1, 366);
        await using var conn = await db.OpenConnectionAsync(ct);
        var r = await conn.QuerySingleAsync<(long Sesi, long Soalan, long Positif, long Negatif)>(new CommandDefinition("""
            SELECT (SELECT count(*) FROM ai.sesi_awam WHERE dicipta_pada > now() - make_interval(days => @h)),
                   count(*) FILTER (WHERE m.peranan = 'user'),
                   count(*) FILTER (WHERE m.maklum_balas = 1),
                   count(*) FILTER (WHERE m.maklum_balas = -1)
            FROM ai.mesej_awam m WHERE m.dicipta_pada > now() - make_interval(days => @h)
            """, new { h }, cancellationToken: ct));
        var (ralat, purata) = await conn.QuerySingleAsync<(long, int)>(new CommandDefinition("""
            SELECT count(*) FILTER (WHERE status <> 'OK'), COALESCE(avg(tempoh_ms) FILTER (WHERE status = 'OK'), 0)::int
            FROM ai.log_panggilan WHERE kegunaan = @kod AND masa > now() - make_interval(days => @h)
            """, new { h, kod = KodKegunaan.SembangAwam }, cancellationToken: ct));
        return new RingkasanChatbotAwam(h, r.Sesi, r.Soalan, r.Positif, r.Negatif, ralat, purata, awam.Berjalan);
    }

    /// <param name="maklumBalas">"negatif", "positif", "ada" (any feedback) or empty for all.</param>
    private static async Task<IReadOnlyList<SesiAwamRingkas>> SenaraiSesi(int? hari, string? maklumBalas, NpgsqlDataSource db, CancellationToken ct)
    {
        var h = Math.Clamp(hari ?? 7, 1, 366);
        var tapis = maklumBalas switch
        {
            "negatif" => "HAVING count(*) FILTER (WHERE m.maklum_balas = -1) > 0",
            "positif" => "HAVING count(*) FILTER (WHERE m.maklum_balas = 1) > 0",
            "ada" => "HAVING count(m.maklum_balas) > 0",
            _ => "",
        };
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<SesiAwamRingkas>(new CommandDefinition($"""
            SELECT s.id, s.saluran, s.bahasa, s.dicipta_pada AS DiciptaPada, s.dikemas_kini_pada AS DikemasKiniPada,
                   count(*) FILTER (WHERE m.peranan = 'user') AS Soalan,
                   count(*) FILTER (WHERE m.maklum_balas = 1) AS Positif,
                   count(*) FILTER (WHERE m.maklum_balas = -1) AS Negatif,
                   (SELECT NULLIF(m1.kandungan, '') FROM ai.mesej_awam m1 WHERE m1.sesi_id = s.id AND m1.peranan = 'user' ORDER BY m1.id LIMIT 1) AS SoalanPertama
            FROM ai.sesi_awam s LEFT JOIN ai.mesej_awam m ON m.sesi_id = s.id
            WHERE s.dikemas_kini_pada > now() - make_interval(days => @h)
            GROUP BY s.id
            {tapis}
            ORDER BY s.dikemas_kini_pada DESC
            LIMIT 200
            """, new { h }, cancellationToken: ct))).ToList();
    }

    private static async Task<IResult> Sesi(Guid id, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var s = await conn.QuerySingleOrDefaultAsync<(Guid Id, string Saluran, string Bahasa, DateTimeOffset DiciptaPada)?>(new CommandDefinition(
            "SELECT id, saluran, bahasa, dicipta_pada FROM ai.sesi_awam WHERE id = @id", new { id }, cancellationToken: ct));
        if (s is null) return Results.NotFound();
        var mesej = await conn.QueryAsync<MesejAwam>(new CommandDefinition("""
            SELECT id, peranan, kandungan, rujukan::text AS Rujukan, model, tempoh_ms AS TempohMs, maklum_balas::int AS MaklumBalas, ulasan,
                   dicipta_pada AS DiciptaPada
            FROM ai.mesej_awam WHERE sesi_id = @id ORDER BY id
            """, new { id }, cancellationToken: ct));
        return Results.Ok(new ButiranSesiAwam(s.Value.Id, s.Value.Saluran, s.Value.Bahasa, s.Value.DiciptaPada, mesej.ToList()));
    }
}
