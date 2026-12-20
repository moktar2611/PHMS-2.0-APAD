using System.Diagnostics;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Dapper;
using Npgsql;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.PembantuAi;

public sealed record KegunaanAiMasuk(bool Aktif, string[] Peranan, string? Model, string ArahanSistem, decimal? Suhu, int? TokenMaks);

public sealed record MaklumatModel(string? UrlAsas, string ModelLalai, bool Dikonfigurasi, bool Sedia, IReadOnlyList<string> Model, string? Ralat);

public sealed record DokumenAi(long Id, string Tajuk, string? Sumber, bool Aktif, bool Awam, long BilanganPetikan, int Panjang, string DiciptaOleh,
    DateTimeOffset DiciptaPada, string DikemasKiniOleh, DateTimeOffset DikemasKiniPada);

public sealed record ButiranDokumenAi(long Id, string Tajuk, string? Sumber, string Kandungan, bool Aktif, bool Awam);

/// <param name="Awam">True when the public chatbot may quote it too (only for material that is already public).</param>
public sealed record DokumenAiMasuk(string Tajuk, string? Sumber, string Kandungan, bool Aktif, bool Awam = false);

public sealed record PenggunaanHarian(DateOnly Tarikh, long Panggilan, long Ralat, long TokenMasuk, long TokenKeluar, int PurataMs);

public sealed record PenggunaanKegunaan(string Kegunaan, long Panggilan, long Ralat, long TokenMasuk, long TokenKeluar, int PurataMs);

public sealed record PenggunaanPengguna(string Pengguna, long Panggilan, DateTimeOffset Terakhir);

public sealed record RalatTerkini(DateTimeOffset Masa, string Kegunaan, string Pengguna, string Status, string? Ralat);

public sealed record LaporanPenggunaanAi(int Hari, IReadOnlyList<PenggunaanHarian> Harian, IReadOnlyList<PenggunaanKegunaan> Kegunaan,
    IReadOnlyList<PenggunaanPengguna> Pengguna, IReadOnlyList<RalatTerkini> Ralat);

public sealed record UjianAiMasuk(string Kod, string Mesej, string? Bahasa = null);

public sealed record HasilUjianAi(string Jawapan, string Model, int? TokenMasuk, int? TokenKeluar, long TempohMs, string ArahanDihantar);

/// <summary>Modul Pentadbiran screens for Pembantu AI: feature switches/roles/prompts, model list, knowledge base, usage, test prompt.</summary>
public static partial class PentadbiranAiEndpoints
{
    public static RouteGroupBuilder MapPentadbiranAi(this RouteGroupBuilder admin)
    {
        admin.MapGet("/ai/kegunaan", async (NpgsqlDataSource db, CancellationToken ct) =>
        {
            await using var conn = await db.OpenConnectionAsync(ct);
            return await PengawalAi.SenaraiKegunaanAsync(conn, ct);
        });
        admin.MapPut("/ai/kegunaan/{kod}", KemasKiniKegunaan);
        admin.MapGet("/ai/model", Model);
        admin.MapGet("/ai/penggunaan", Penggunaan);
        admin.MapPost("/ai/uji", Uji);
        admin.MapGet("/ai/dokumen", SenaraiDokumen);
        admin.MapGet("/ai/dokumen/{id:long}", Dokumen);
        admin.MapPost("/ai/dokumen", CiptaDokumen);
        admin.MapPut("/ai/dokumen/{id:long}", KemasKiniDokumen);
        admin.MapDelete("/ai/dokumen/{id:long}", PadamDokumen);
        return admin;
    }

    [GeneratedRegex(@"^[A-Za-z0-9._:/@-]{1,200}$")]
    private static partial Regex NamaModel();

    private static async Task<IResult> KemasKiniKegunaan(string kod, KegunaanAiMasuk m, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit,
        CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var sedia = (await PengawalAi.SenaraiKegunaanAsync(conn, ct)).FirstOrDefault(k => k.Kod == kod);
        if (sedia is null) return Results.NotFound();

        var ralat = new Dictionary<string, string[]>();
        var peranan = (m.Peranan ?? []).Distinct().ToArray();
        if (peranan.Except(sedia.PerananDibenarkan).Any()) ralat["peranan"] = ["Peranan ini tidak dibenarkan untuk fungsi ini."];
        var model = string.IsNullOrWhiteSpace(m.Model) ? null : m.Model.Trim();
        if (model is not null && !NamaModel().IsMatch(model)) ralat["model"] = ["Nama model tidak sah."];
        var arahan = (m.ArahanSistem ?? "").Trim();
        if (arahan.Length is < 20 or > 8000) ralat["arahanSistem"] = ["Arahan sistem mesti antara 20 dan 8000 aksara."];
        if (m.Suhu is { } s && (s < 0 || s > 1.5m || decimal.Round(s, 2) != s)) ralat["suhu"] = ["Suhu mesti antara 0.00 dan 1.50."];
        if (m.TokenMaks is { } tm && tm is < 64 or > 8192) ralat["tokenMaks"] = ["Token maksimum mesti antara 64 dan 8192."];
        if (ralat.Count > 0) return Results.ValidationProblem(ralat);

        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE ai.kegunaan SET aktif = @Aktif, peranan = @peranan, model = @model, arahan_sistem = @arahan, suhu = @Suhu, token_maks = @TokenMaks,
                   dikemas_kini_pada = now(), dikemas_kini_oleh = @oleh
            WHERE kod = @kod
            """, new { m.Aktif, peranan, model, arahan, m.Suhu, m.TokenMaks, oleh = JejakAudit.Pelaku(user), kod }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAudit.KegunaanAiDikemasKini, kod, new
        {
            sebelum = new { sedia.Aktif, sedia.Peranan, sedia.Model, sedia.Suhu, sedia.TokenMaks, arahanBerubah = sedia.ArahanSistem != arahan },
            selepas = new { m.Aktif, peranan, model, m.Suhu, m.TokenMaks },
        }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<MaklumatModel> Model(TetapanLlm tetapan, IKlienLlm klien, CancellationToken ct)
    {
        // Shows the host only (no credentials or path) so an administrator can tell which server is in use.
        var hos = Uri.TryCreate(tetapan.UrlAsas, UriKind.Absolute, out var u) ? $"{u.Scheme}://{u.Authority}" : null;
        if (!tetapan.Dikonfigurasi) return new MaklumatModel(hos, tetapan.ModelLalai, false, false, [], "Llm:UrlAsas atau Llm:ModelLalai belum ditetapkan.");
        try
        {
            using var had = CancellationTokenSource.CreateLinkedTokenSource(ct);
            had.CancelAfter(TimeSpan.FromSeconds(10));
            var senarai = await klien.SenaraiModelAsync(had.Token);
            return new MaklumatModel(hos, tetapan.ModelLalai, true, true, senarai,
                senarai.Contains(tetapan.ModelLalai) ? null : $"Model lalai \"{tetapan.ModelLalai}\" tiada dalam senarai pelayan.");
        }
        catch (Exception e) when (e is RalatLlmException or OperationCanceledException)
        {
            return new MaklumatModel(hos, tetapan.ModelLalai, true, false, [], e is RalatLlmException ? e.Message : "Pelayan model tidak menjawab.");
        }
    }

    private static async Task<LaporanPenggunaanAi> Penggunaan(int? hari, NpgsqlDataSource db, CancellationToken ct)
    {
        var h = Math.Clamp(hari ?? 30, 1, 366);
        await using var conn = await db.OpenConnectionAsync(ct);
        var p = new { h };
        var harian = await conn.QueryAsync<PenggunaanHarian>(new CommandDefinition("""
            SELECT (masa AT TIME ZONE 'Asia/Kuala_Lumpur')::date AS Tarikh, count(*) AS Panggilan, count(*) FILTER (WHERE status <> 'OK') AS Ralat,
                   COALESCE(sum(token_masuk), 0) AS TokenMasuk, COALESCE(sum(token_keluar), 0) AS TokenKeluar, COALESCE(avg(tempoh_ms), 0)::int AS PurataMs
            FROM ai.log_panggilan WHERE masa > now() - make_interval(days => @h) GROUP BY 1 ORDER BY 1 DESC
            """, p, cancellationToken: ct));
        var kegunaan = await conn.QueryAsync<PenggunaanKegunaan>(new CommandDefinition("""
            SELECT kegunaan, count(*) AS Panggilan, count(*) FILTER (WHERE status <> 'OK') AS Ralat,
                   COALESCE(sum(token_masuk), 0) AS TokenMasuk, COALESCE(sum(token_keluar), 0) AS TokenKeluar, COALESCE(avg(tempoh_ms), 0)::int AS PurataMs
            FROM ai.log_panggilan WHERE masa > now() - make_interval(days => @h) GROUP BY 1 ORDER BY 2 DESC
            """, p, cancellationToken: ct));
        var pengguna = await conn.QueryAsync<PenggunaanPengguna>(new CommandDefinition("""
            SELECT COALESCE(NULLIF(nama_pengguna, ''), pengguna) AS Pengguna, count(*) AS Panggilan, max(masa) AS Terakhir
            FROM ai.log_panggilan WHERE masa > now() - make_interval(days => @h) GROUP BY 1 ORDER BY 2 DESC LIMIT 20
            """, p, cancellationToken: ct));
        var ralat = await conn.QueryAsync<RalatTerkini>(new CommandDefinition("""
            SELECT masa, kegunaan, COALESCE(NULLIF(nama_pengguna, ''), pengguna) AS Pengguna, status, ralat FROM ai.log_panggilan
            WHERE status <> 'OK' AND masa > now() - make_interval(days => @h) ORDER BY masa DESC LIMIT 20
            """, p, cancellationToken: ct));
        return new LaporanPenggunaanAi(h, harian.ToList(), kegunaan.ToList(), pengguna.ToList(), ralat.ToList());
    }

    /// <summary>Tries a feature's current prompt and model with a test message. Counts against the admin's own limits.</summary>
    private static async Task<IResult> Uji(UjianAiMasuk m, ClaimsPrincipal user, NpgsqlDataSource db, PengawalAi pengawal, IKlienLlm klien, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(m.Mesej) || m.Mesej.Length > 4000)
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["mesej"] = ["Mesej ujian mesti antara 1 dan 4000 aksara."] });
        // The public chatbot has no roles; the admin policy on this endpoint is the authorisation.
        var awam = m.Kod == KodKegunaan.SembangAwam;
        var (k, tolak) = await pengawal.SemakAsync(m.Kod, user, ct, semakPeranan: !awam);
        if (tolak is not null) return tolak.KeHasil();
        var arahan = k!.Kegunaan.ArahanSistem;
        if (m.Kod == KodKegunaan.Sembang)
        {
            await using var conn = await db.OpenConnectionAsync(ct);
            arahan += PangkalanPengetahuan.BlokRujukan(await PangkalanPengetahuan.CariAsync(conn, m.Mesej, k.Tetapan.Integer(KunciLlm.RagPetikan, 4), ct));
        }
        else if (awam)
        {
            // Exactly what a visitor's question would send: public passages and live data, masked question.
            await using var conn = await db.OpenConnectionAsync(ct);
            (arahan, _, _) = await ChatbotAwamEndpoints.BinaArahanAsync(conn, k.Kegunaan, k.Tetapan, PenyamarData.Samar(m.Mesej),
                ChatbotAwamEndpoints.Bahasa(m.Bahasa), DateTimeOffset.UtcNow, ct);
        }
        try
        {
            var (j, ms) = await pengawal.LengkapAsync(klien, k, [new("system", arahan), new("user", awam ? PenyamarData.Samar(m.Mesej) : k.SamarJika(m.Mesej))], user, "ujian",
                json: m.Kod == KodKegunaan.TriajAduan, ct);
            return Results.Ok(new HasilUjianAi(j.Teks, j.Model, j.TokenMasuk, j.TokenKeluar, ms, arahan));
        }
        catch (RalatLlmException e)
        {
            return Results.Problem(statusCode: 502, title: e.Message);
        }
    }

    // ---------- Knowledge base ----------

    private static async Task<IReadOnlyList<DokumenAi>> SenaraiDokumen(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<DokumenAi>(new CommandDefinition("""
            SELECT d.id, d.tajuk, d.sumber, d.aktif, d.awam, (SELECT count(*) FROM ai.petikan p WHERE p.dokumen_id = d.id) AS BilanganPetikan,
                   length(d.kandungan) AS Panjang, d.dicipta_oleh AS DiciptaOleh, d.dicipta_pada AS DiciptaPada,
                   d.dikemas_kini_oleh AS DikemasKiniOleh, d.dikemas_kini_pada AS DikemasKiniPada
            FROM ai.dokumen d ORDER BY d.dikemas_kini_pada DESC
            """, cancellationToken: ct))).ToList();
    }

    private static async Task<IResult> Dokumen(long id, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var d = await conn.QuerySingleOrDefaultAsync<ButiranDokumenAi>(new CommandDefinition(
            "SELECT id, tajuk, sumber, kandungan, aktif, awam FROM ai.dokumen WHERE id = @id", new { id }, cancellationToken: ct));
        return d is null ? Results.NotFound() : Results.Ok(d);
    }

    private static Dictionary<string, string[]> Sahkan(DokumenAiMasuk m)
    {
        var r = new Dictionary<string, string[]>();
        if ((m.Tajuk ?? "").Trim().Length is < 3 or > 200) r["tajuk"] = ["Tajuk mesti antara 3 dan 200 aksara."];
        if ((m.Sumber ?? "").Length > 500) r["sumber"] = ["Sumber terlalu panjang."];
        if ((m.Kandungan ?? "").Trim().Length is < 20 or > 500000) r["kandungan"] = ["Kandungan mesti antara 20 dan 500,000 aksara."];
        return r;
    }

    private static async Task<IResult> CiptaDokumen(DokumenAiMasuk m, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        if (Sahkan(m) is { Count: > 0 } r) return Results.ValidationProblem(r);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var oleh = JejakAudit.Pelaku(user);
        var kandungan = m.Kandungan.Trim();
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO ai.dokumen (tajuk, sumber, kandungan, aktif, awam, dicipta_oleh, dikemas_kini_oleh)
            VALUES (@tajuk, @sumber, @kandungan, @Aktif, @Awam, @oleh, @oleh) RETURNING id
            """, new { tajuk = m.Tajuk.Trim(), sumber = Kosong(m.Sumber), kandungan, m.Aktif, m.Awam, oleh }, tx, cancellationToken: ct));
        await PangkalanPengetahuan.IndeksAsync(conn, tx, id, kandungan, ct);
        await audit.RekodAsync(TindakanAudit.DokumenAiDicipta, id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            new { tajuk = m.Tajuk.Trim(), m.Awam, panjang = kandungan.Length }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return Results.Created($"/api/pentadbiran/ai/dokumen/{id}", new { id });
    }

    private static async Task<IResult> KemasKiniDokumen(long id, DokumenAiMasuk m, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit,
        CancellationToken ct)
    {
        if (Sahkan(m) is { Count: > 0 } r) return Results.ValidationProblem(r);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var kandungan = m.Kandungan.Trim();
        var n = await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE ai.dokumen SET tajuk = @tajuk, sumber = @sumber, kandungan = @kandungan, aktif = @Aktif, awam = @Awam, dikemas_kini_oleh = @oleh,
                   dikemas_kini_pada = now()
            WHERE id = @id
            """, new { id, tajuk = m.Tajuk.Trim(), sumber = Kosong(m.Sumber), kandungan, m.Aktif, m.Awam, oleh = JejakAudit.Pelaku(user) }, tx, cancellationToken: ct));
        if (n == 0) return Results.NotFound();
        await PangkalanPengetahuan.IndeksAsync(conn, tx, id, kandungan, ct);
        await audit.RekodAsync(TindakanAudit.DokumenAiDikemasKini, id.ToString(System.Globalization.CultureInfo.InvariantCulture),
            new { tajuk = m.Tajuk.Trim(), m.Aktif, m.Awam, panjang = kandungan.Length }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static async Task<IResult> PadamDokumen(long id, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var tajuk = await conn.ExecuteScalarAsync<string?>(new CommandDefinition("DELETE FROM ai.dokumen WHERE id = @id RETURNING tajuk", new { id }, tx, cancellationToken: ct));
        if (tajuk is null) return Results.NotFound();
        await audit.RekodAsync(TindakanAudit.DokumenAiDipadam, id.ToString(System.Globalization.CultureInfo.InvariantCulture), new { tajuk }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return Results.NoContent();
    }

    private static string? Kosong(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}

/// <summary>Daily clean-up: conversations idle past llm.simpan_perbualan_hari and call logs past llm.simpan_log_hari.</summary>
public sealed class PerkhidmatanPembantuAi(NpgsqlDataSource db, IConfiguration config, ILogger<PerkhidmatanPembantuAi> log) : BackgroundService
{
    public static async Task<(int Perbualan, int Log)> BersihkanAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var t = await ParameterSistem.BacaTetapanAsync(conn, ct);
        var perbualan = await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM ai.perbualan WHERE dikemas_kini_pada < now() - make_interval(days => @h)",
            new { h = t.Integer(KunciLlm.SimpanPerbualanHari, 90) }, cancellationToken: ct));
        var logs = await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM ai.log_panggilan WHERE masa < now() - make_interval(days => @h)",
            new { h = t.Integer(KunciLlm.SimpanLogHari, 365) }, cancellationToken: ct));
        return (perbualan, logs);
    }

    /// <summary>Public chatbot conversations older than llm_awam.simpan_sesi_hari (messages go with them).</summary>
    public static async Task<int> BersihkanAwamAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var t = await ParameterSistem.BacaTetapanAsync(conn, ct);
        return await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM ai.sesi_awam WHERE dikemas_kini_pada < now() - make_interval(days => @h)",
            new { h = t.Integer(KunciLlmAwam.SimpanSesiHari, 30) }, cancellationToken: ct));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("Llm:PembersihanAktif", true)) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var conn = await db.OpenConnectionAsync(stoppingToken);
                var jam = Stopwatch.StartNew();
                var (p, l) = await BersihkanAsync(conn, stoppingToken);
                var a = await BersihkanAwamAsync(conn, stoppingToken);
                if (p + l + a > 0)
                {
                    log.LogInformation("Pembantu AI: {Perbualan} perbualan, {Awam} perbualan awam dan {Log} log lama dipadam ({Ms} ms)",
                        p, a, l, jam.ElapsedMilliseconds);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                log.LogWarning(e, "Pembersihan Pembantu AI gagal");
            }
            await Task.Delay(TimeSpan.FromHours(6), stoppingToken);
        }
    }
}
