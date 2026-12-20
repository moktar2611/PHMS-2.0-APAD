using System.Diagnostics;
using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.PembantuAi;

public sealed record StatusPembantuAi(bool Aktif, bool PelayanDikonfigurasi, IReadOnlyList<string> Kegunaan, int PanjangMesejMaks);

public sealed record PerbualanRingkas(Guid Id, string Tajuk, DateTimeOffset DiciptaPada, DateTimeOffset DikemasKiniPada, long BilanganMesej);

public sealed record MesejPerbualan(long Id, string Peranan, string Kandungan, string? Rujukan, string? Model, int? TempohMs, DateTimeOffset DiciptaPada);

public sealed record ButiranPerbualan(Guid Id, string Tajuk, DateTimeOffset DiciptaPada, IReadOnlyList<MesejPerbualan> Mesej);

public sealed record SembangMasuk(Guid? PerbualanId, string Mesej);

public sealed record RingkasanAmaran(long Id, DateTimeOffset Masa, string NoPendaftaran, string SyarikatId, string Jenis, string Tahap, string Mesej,
    long? RakamanId);

/// <summary>An alert with its latest AI summary (null until someone asks for one).</summary>
public sealed record InsidenAi(RingkasanAmaran Amaran, HasilAnalisis? Analisis);

public sealed record HasilAnalisis(long Id, string Jenis, long RujukanId, string Kandungan, string? Model, string DiciptaOleh, DateTimeOffset DiciptaPada);

/// <summary>Complaint triage suggestion. <see cref="Sah"/> is false when the model's reply was not valid JSON with allowed values.</summary>
public sealed record CadanganTriaj(bool Sah, string? Kategori, string? Keutamaan, string? Ringkasan, string? CadanganTindakan, string? Sebab, string Mentah,
    string? Model, DateTimeOffset DiciptaPada);

/// <summary>
/// Pembantu AI for signed-in staff: officer chat (streamed), incident root-cause summary and complaint triage.
/// Every call goes through <see cref="PengawalAi"/> (switches, roles, limits, log).
/// </summary>
public static partial class PembantuAiEndpoints
{
    /// <summary>Staff roles that may reach the module at all; each feature narrows this further (ai.kegunaan.peranan).</summary>
    internal static readonly string[] PerananStaf =
        [Peranan.PentadbirSistem, Peranan.PegawaiBppp, Peranan.PegawaiBat, Peranan.PegawaiUppl, Peranan.PengendaliSyarikat];

    internal static readonly string[] KategoriAduan = ["PEMANDUAN_BAHAYA", "KELAKUAN", "KENDERAAN_TIDAK_SELAMAT", "TAMBANG", "LEWAT_TIDAK_HADIR", "LAIN"];
    internal static readonly string[] Keutamaan = ["TINGGI", "SEDERHANA", "RENDAH"];

    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    public static IEndpointRouteBuilder MapPembantuAi(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/ai").RequireAuthorization(p => p.RequireRole(PerananStaf)).WithTags("Pembantu AI");
        g.MapGet("/status", Status);
        g.MapGet("/perbualan", SenaraiPerbualan);
        g.MapGet("/perbualan/{id:guid}", Perbualan);
        g.MapDelete("/perbualan/{id:guid}", PadamPerbualan);
        g.MapPost("/sembang", Sembang);
        g.MapGet("/insiden/{amaranId:long}", AnalisisInsidenTerakhir);
        g.MapPost("/insiden/{amaranId:long}", AnalisisInsiden);
        // Complaints carry the complainant's details, so the complaint-handling policy applies on top of the feature's roles.
        g.MapGet("/aduan/{id:long}/triaj", TriajTerakhir).RequireAuthorization(Polisi.UrusAduan);
        g.MapPost("/aduan/{id:long}/triaj", TriajAduan).RequireAuthorization(Polisi.UrusAduan);
        return app;
    }

    private static async Task<StatusPembantuAi> Status(ClaimsPrincipal user, NpgsqlDataSource db, TetapanLlm tetapan, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var t = await ParameterSistem.BacaTetapanAsync(conn, ct);
        var aktif = t.Ya(KunciLlm.Aktif, true);
        var kegunaan = aktif && tetapan.Dikonfigurasi
            ? (await PengawalAi.SenaraiKegunaanAsync(conn, ct)).Where(k => k.BolehDigunakan(user)).Select(k => k.Kod).ToList()
            : [];
        return new StatusPembantuAi(aktif, tetapan.Dikonfigurasi, kegunaan, t.Integer(KunciLlm.PanjangMesejMaks, 4000));
    }

    // ---------- Chat ----------

    private static async Task<IReadOnlyList<PerbualanRingkas>> SenaraiPerbualan(ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return (await conn.QueryAsync<PerbualanRingkas>(new CommandDefinition("""
            SELECT p.id, p.tajuk, p.dicipta_pada AS DiciptaPada, p.dikemas_kini_pada AS DikemasKiniPada,
                   (SELECT count(*) FROM ai.mesej m WHERE m.perbualan_id = p.id) AS BilanganMesej
            FROM ai.perbualan p WHERE p.pengguna = @pengguna ORDER BY p.dikemas_kini_pada DESC LIMIT 50
            """, new { pengguna = PengawalAi.Pengguna(user) }, cancellationToken: ct))).ToList();
    }

    private static async Task<IResult> Perbualan(Guid id, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var p = await conn.QuerySingleOrDefaultAsync<(Guid Id, string Tajuk, DateTimeOffset DiciptaPada)?>(new CommandDefinition(
            "SELECT id, tajuk, dicipta_pada FROM ai.perbualan WHERE id = @id AND pengguna = @pengguna",
            new { id, pengguna = PengawalAi.Pengguna(user) }, cancellationToken: ct));
        if (p is null) return Results.NotFound();
        var mesej = await conn.QueryAsync<MesejPerbualan>(new CommandDefinition("""
            SELECT id, peranan, kandungan, rujukan::text AS Rujukan, model, tempoh_ms AS TempohMs, dicipta_pada AS DiciptaPada
            FROM ai.mesej WHERE perbualan_id = @id ORDER BY id
            """, new { id }, cancellationToken: ct));
        return Results.Ok(new ButiranPerbualan(p.Value.Id, p.Value.Tajuk, p.Value.DiciptaPada, mesej.ToList()));
    }

    private static async Task<IResult> PadamPerbualan(Guid id, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var n = await conn.ExecuteAsync(new CommandDefinition("DELETE FROM ai.perbualan WHERE id = @id AND pengguna = @pengguna",
            new { id, pengguna = PengawalAi.Pengguna(user) }, cancellationToken: ct));
        return n == 0 ? Results.NotFound() : Results.NoContent();
    }

    /// <summary>
    /// Streams the answer as server-sent events: "mula" (conversation id and references), "token" (text deltas),
    /// then "tamat" (saved message id and counts) or "ralat". Refusals before the stream starts are normal problem responses.
    /// </summary>
    private static async Task Sembang(SembangMasuk masuk, HttpContext http, ClaimsPrincipal user, NpgsqlDataSource db, PengawalAi pengawal,
        IKlienLlm klien, ILoggerFactory log, CancellationToken ct)
    {
        var (k, tolak) = await pengawal.SemakAsync(KodKegunaan.Sembang, user, ct);
        if (tolak is not null)
        {
            await tolak.KeHasil().ExecuteAsync(http);
            return;
        }
        var konteks = k!;
        var teks = (masuk.Mesej ?? "").Trim();
        var maks = konteks.Tetapan.Integer(KunciLlm.PanjangMesejMaks, 4000);
        if (teks.Length == 0 || teks.Length > maks)
        {
            await Results.ValidationProblem(new Dictionary<string, string[]> { ["mesej"] = [$"Mesej mesti antara 1 dan {maks} aksara."] }).ExecuteAsync(http);
            return;
        }

        var pengguna = PengawalAi.Pengguna(user);
        await using var conn = await db.OpenConnectionAsync(ct);
        Guid perbualanId;
        if (masuk.PerbualanId is { } pid)
        {
            if (!await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT EXISTS (SELECT 1 FROM ai.perbualan WHERE id = @pid AND pengguna = @pengguna)", new { pid, pengguna }, cancellationToken: ct)))
            {
                await Results.NotFound().ExecuteAsync(http);
                return;
            }
            perbualanId = pid;
        }
        else
        {
            perbualanId = await conn.ExecuteScalarAsync<Guid>(new CommandDefinition("""
                INSERT INTO ai.perbualan (pengguna, nama_pengguna, tajuk) VALUES (@pengguna, @nama, @tajuk) RETURNING id
                """, new { pengguna, nama = JejakAudit.Pelaku(user), tajuk = Tajuk(teks) }, cancellationToken: ct));
        }

        // Earlier turns as context (newest N, oldest first), then the references and the new question.
        var sejarah = (await conn.QueryAsync<(string Peranan, string Kandungan)>(new CommandDefinition("""
            SELECT peranan, kandungan FROM (
                SELECT id, peranan, kandungan FROM ai.mesej WHERE perbualan_id = @perbualanId ORDER BY id DESC LIMIT @had
            ) x ORDER BY id
            """, new { perbualanId, had = konteks.Tetapan.Integer(KunciLlm.KonteksMesej, 10) }, cancellationToken: ct))).ToList();
        var petikan = await PangkalanPengetahuan.CariAsync(conn, teks, konteks.Tetapan.Integer(KunciLlm.RagPetikan, 4), ct);
        var rujukanJson = JsonSerializer.Serialize(petikan.Select(p => new { p.No, p.Tajuk, p.Sumber }), Json);

        await conn.ExecuteAsync(new CommandDefinition(
            "INSERT INTO ai.mesej (perbualan_id, peranan, kandungan) VALUES (@perbualanId, 'user', @teks)", new { perbualanId, teks }, cancellationToken: ct));

        var mesej = new List<MesejLlm> { new("system", konteks.Kegunaan.ArahanSistem + PangkalanPengetahuan.BlokRujukan(petikan)) };
        mesej.AddRange(sejarah.Select(m => new MesejLlm(m.Peranan, konteks.SamarJika(m.Kandungan))));
        mesej.Add(new MesejLlm("user", konteks.SamarJika(teks)));

        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-cache";
        http.Response.Headers["X-Accel-Buffering"] = "no";
        await PeristiwaAsync(http, "mula", new { perbualanId, rujukan = petikan.Select(p => new { p.No, p.Tajuk, p.Sumber }) }, ct);

        using var had = CancellationTokenSource.CreateLinkedTokenSource(ct);
        had.CancelAfter(konteks.TamatMasa);
        var jam = Stopwatch.StartNew();
        var jawapan = new StringBuilder();
        int? tokenMasuk = null, tokenKeluar = null;
        string status = "OK";
        string? ralat = null;
        try
        {
            await foreach (var c in klien.StrimAsync(new PermintaanLlm(konteks.Model, mesej, konteks.Suhu, konteks.TokenMaks), had.Token))
            {
                if (c.Teks is { } d)
                {
                    jawapan.Append(d);
                    await PeristiwaAsync(http, "token", new { t = d }, had.Token);
                }
                tokenMasuk = c.TokenMasuk ?? tokenMasuk;
                tokenKeluar = c.TokenKeluar ?? tokenKeluar;
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            status = "DIBATALKAN"; // the user closed the page or pressed stop
        }
        catch (OperationCanceledException)
        {
            status = "TAMAT_MASA";
            ralat = "Pelayan model tidak menjawab dalam tempoh yang ditetapkan.";
        }
        catch (Exception e) when (e is RalatLlmException or JsonException or InvalidOperationException or IOException)
        {
            status = "RALAT";
            ralat = e is RalatLlmException ? e.Message : "Jawapan pelayan model tidak dapat dibaca.";
            log.CreateLogger(nameof(PembantuAiEndpoints)).LogWarning(e, "Panggilan model gagal");
        }

        await pengawal.LogAsync(KodKegunaan.Sembang, user, konteks.Model, status, tokenMasuk, tokenKeluar, jam.ElapsedMilliseconds, ralat,
            $"perbualan:{perbualanId}");

        // Save what was produced (also a partial answer), so the conversation reads the same when reopened.
        long? mesejId = null;
        await using (var c2 = await db.OpenConnectionAsync(CancellationToken.None))
        {
            if (jawapan.Length > 0)
            {
                mesejId = await c2.ExecuteScalarAsync<long>("""
                    INSERT INTO ai.mesej (perbualan_id, peranan, kandungan, rujukan, model, token_masuk, token_keluar, tempoh_ms)
                    VALUES (@perbualanId, 'assistant', @kandungan, @rujukan::jsonb, @model, @tokenMasuk, @tokenKeluar, @tempoh) RETURNING id
                    """, new
                {
                    perbualanId,
                    kandungan = jawapan.ToString(),
                    rujukan = rujukanJson,
                    model = konteks.Model,
                    tokenMasuk,
                    tokenKeluar,
                    tempoh = (int)jam.ElapsedMilliseconds,
                });
            }
            await c2.ExecuteAsync("UPDATE ai.perbualan SET dikemas_kini_pada = now() WHERE id = @perbualanId", new { perbualanId });
        }

        if (status == "DIBATALKAN") return;
        if (ralat is not null)
        {
            await PeristiwaAsync(http, "ralat", new { mesej = ralat }, CancellationToken.None);
            return;
        }
        await PeristiwaAsync(http, "tamat", new { mesejId, tokenMasuk, tokenKeluar, tempohMs = jam.ElapsedMilliseconds }, CancellationToken.None);
    }

    private static async Task PeristiwaAsync(HttpContext http, string nama, object data, CancellationToken ct)
    {
        await http.Response.WriteAsync($"event: {nama}\ndata: {JsonSerializer.Serialize(data, Json)}\n\n", ct);
        await http.Response.Body.FlushAsync(ct);
    }

    private static string Tajuk(string teks)
    {
        var satuBaris = Ruang().Replace(teks, " ").Trim();
        return satuBaris.Length <= 80 ? satuBaris : satuBaris[..80].TrimEnd() + "…";
    }

    [GeneratedRegex(@"\s+")]
    private static partial Regex Ruang();

    // ---------- Incident root-cause summary ----------

    private static async Task<IResult> AnalisisInsidenTerakhir(long amaranId, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var amaran = await conn.QuerySingleOrDefaultAsync<RingkasanAmaran>(new CommandDefinition("""
            SELECT id, masa, no_pendaftaran AS NoPendaftaran, syarikat_id AS SyarikatId, jenis, tahap, mesej, rakaman_id AS RakamanId
            FROM telematik.amaran WHERE id = @amaranId
            """, new { amaranId }, cancellationToken: ct));
        if (amaran is null || !BolehLihatSyarikat(user, amaran.SyarikatId)) return Results.NotFound();
        return Results.Ok(new InsidenAi(amaran, await TerakhirAsync(conn, "INSIDEN", amaranId, ct)));
    }

    private static async Task<IResult> AnalisisInsiden(long amaranId, ClaimsPrincipal user, NpgsqlDataSource db, PengawalAi pengawal, IKlienLlm klien,
        CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        if (await SyarikatAmaranAsync(conn, amaranId, ct) is not { } syk || !BolehLihatSyarikat(user, syk)) return Results.NotFound();
        var (k, tolak) = await pengawal.SemakAsync(KodKegunaan.AnalisisInsiden, user, ct);
        if (tolak is not null) return tolak.KeHasil();

        var data = await DataInsidenAsync(conn, amaranId, ct);
        var mesej = new List<MesejLlm>
        {
            new("system", k!.Kegunaan.ArahanSistem),
            new("user", "Data insiden (JSON):\n" + k.SamarJika(JsonSerializer.Serialize(data, Json))),
        };
        try
        {
            var (j, _) = await pengawal.LengkapAsync(klien, k, mesej, user, $"amaran:{amaranId}", json: false, ct);
            return Results.Ok(await SimpanAnalisisAsync(conn, "INSIDEN", amaranId, j.Teks.Trim(), j.Model, user, ct));
        }
        catch (RalatLlmException e)
        {
            return Results.Problem(statusCode: 502, title: e.Message);
        }
    }

    private static async Task<string?> SyarikatAmaranAsync(NpgsqlConnection conn, long id, CancellationToken ct) =>
        await conn.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT syarikat_id FROM telematik.amaran WHERE id = @id", new { id }, cancellationToken: ct));

    /// <summary>All-company roles see any incident; an operator only its own company's (if an admin lets operators use the feature).</summary>
    private static bool BolehLihatSyarikat(ClaimsPrincipal user, string syarikatId) =>
        user.BolehLihatSemuaSyarikat() || (user.SyarikatId() is { } s && s == syarikatId);

    /// <summary>
    /// What the model gets for one alert: the alert, the vehicle and its limit, other alerts for the vehicle within 2 hours,
    /// GPS points from 10 minutes before to 5 minutes after (at most 60, evenly thinned) and the crash recording summary.
    /// No driver identity is sent. Times are Malaysia time (UTC+8) so the narrative matches what officers see.
    /// </summary>
    private static async Task<object> DataInsidenAsync(NpgsqlConnection conn, long id, CancellationToken ct)
    {
        var a = await conn.QuerySingleAsync<AmaranInsiden>(new CommandDefinition("""
            SELECT a.masa, a.no_pendaftaran AS No, a.syarikat_id AS Syarikat, a.jenis, a.tahap, a.mesej, a.nilai, a.had,
                   ST_Y(a.lokasi::geometry) AS Lat, ST_X(a.lokasi::geometry) AS Lon, a.sumber, a.butiran::text AS Butiran,
                   a.rakaman_id AS RakamanId, a.diakui_pada AS DiakuiPada
            FROM telematik.amaran a WHERE a.id = @id
            """, new { id }, cancellationToken: ct));
        var kenderaan = await conn.QuerySingleOrDefaultAsync<(string Mod, string NamaMod, int HadLaju, string? NamaSyarikat)?>(new CommandDefinition("""
            SELECT k.mod_kod, m.nama, COALESCE(k.had_laju_kmj, m.had_laju_lalai_kmj)::int, s.nama
            FROM teras.kenderaan k JOIN teras.mod_kenderaan m ON m.kod = k.mod_kod JOIN teras.syarikat s ON s.id = k.syarikat_id
            WHERE k.no_pendaftaran = @No
            """, new { a.No }, cancellationToken: ct));
        var lain = await conn.QueryAsync<(DateTime Masa, string Jenis, string Tahap, string Mesej)>(new CommandDefinition("""
            SELECT masa, jenis, tahap, mesej FROM telematik.amaran
            WHERE no_pendaftaran = @No AND id <> @id AND masa BETWEEN @Masa - interval '2 hours' AND @Masa + interval '2 hours'
            ORDER BY masa LIMIT 30
            """, new { a.No, id, a.Masa }, cancellationToken: ct));
        var titik = (await conn.QueryAsync<(DateTime Masa, double Lat, double Lon, float? Laju)>(new CommandDefinition("""
            SELECT masa, ST_Y(lokasi::geometry), ST_X(lokasi::geometry), kelajuan_kmj FROM telematik.kedudukan
            WHERE no_pendaftaran = @No AND masa BETWEEN @Masa - interval '10 minutes' AND @Masa + interval '5 minutes'
            ORDER BY masa
            """, new { a.No, a.Masa }, cancellationToken: ct))).ToList();
        if (titik.Count > 60)
        {
            var langkah = titik.Count / 60.0;
            titik = Enumerable.Range(0, 60).Select(i => titik[(int)(i * langkah)]).ToList();
        }
        object? rakaman = null;
        if (a.RakamanId is { } rid)
        {
            rakaman = await conn.QuerySingleOrDefaultAsync(new CommandDefinition("""
                SELECT count(*) AS sampel, max(kelajuan_kmj) AS laju_maks_kmj, min(pecutan_x) AS pecutan_x_min_g, max(abs(pecutan_y)) AS pecutan_y_maks_g,
                       bool_or(brek) AS brek_ditekan,
                       (SELECT kelajuan_kmj FROM telematik.sampel_rakaman s2 WHERE s2.rakaman_id = @rid ORDER BY abs(extract(epoch FROM s2.masa - r.masa_hentaman)) LIMIT 1) AS laju_semasa_hentaman_kmj
                FROM telematik.sampel_rakaman s JOIN telematik.rakaman_hentaman r ON r.id = s.rakaman_id WHERE s.rakaman_id = @rid
                GROUP BY r.masa_hentaman
                """, new { rid }, cancellationToken: ct));
        }

        return new
        {
            amaran = new
            {
                masa = Myt(a.Masa),
                noPendaftaran = a.No,
                syarikat = kenderaan?.NamaSyarikat ?? a.Syarikat,
                a.Jenis,
                a.Tahap,
                a.Mesej,
                nilai = a.Nilai,
                had = a.Had,
                latitud = a.Lat,
                longitud = a.Lon,
                a.Sumber,
                butiran = a.Butiran,
                diakui = a.DiakuiPada is not null,
            },
            kenderaan = kenderaan is { } kd ? new { mod = kd.NamaMod, hadLajuKmj = kd.HadLaju } : null,
            amaranLainDalam2Jam = lain.Select(l => new { masa = Myt(l.Masa), l.Jenis, l.Tahap, l.Mesej }),
            // One compact line per point keeps the prompt short (prompt size dominates response time on CPU-only servers).
            kedudukanGps = new
            {
                format = "masa MYT | latitud,longitud | km/j",
                titik = titik.Select(t => string.Create(CultureInfo.InvariantCulture,
                    $"{DateTime.SpecifyKind(t.Masa, DateTimeKind.Utc).AddHours(8):HH:mm:ss} | {t.Lat:F5},{t.Lon:F5} | {t.Laju?.ToString("F0", CultureInfo.InvariantCulture) ?? "-"}")),
            },
            rakamanHentaman = rakaman,
        };
    }

    private sealed record AmaranInsiden
    {
        public DateTime Masa { get; init; }
        public string No { get; init; } = "";
        public string Syarikat { get; init; } = "";
        public string Jenis { get; init; } = "";
        public string Tahap { get; init; } = "";
        public string Mesej { get; init; } = "";
        public float? Nilai { get; init; }
        public float? Had { get; init; }
        public double? Lat { get; init; }
        public double? Lon { get; init; }
        public string Sumber { get; init; } = "";
        public string? Butiran { get; init; }
        public long? RakamanId { get; init; }
        public DateTime? DiakuiPada { get; init; }
    }

    private static string Myt(DateTime utc) =>
        DateTime.SpecifyKind(utc, DateTimeKind.Utc).AddHours(8).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture) + " MYT";

    // ---------- Complaint triage ----------

    private static async Task<IResult> TriajTerakhir(long id, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var a = await TerakhirAsync(conn, "ADUAN", id, ct);
        return a is null ? Results.NoContent() : Results.Ok(Tafsir(a.Kandungan, a.Model, a.DiciptaPada));
    }

    private static async Task<IResult> TriajAduan(long id, ClaimsPrincipal user, NpgsqlDataSource db, PengawalAi pengawal, IKlienLlm klien, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var aduan = await conn.QuerySingleOrDefaultAsync<(string Kategori, string Keterangan, string? Lokasi, string? NoPendaftaran)?>(new CommandDefinition(
            "SELECT kategori, keterangan, lokasi_kejadian, no_pendaftaran FROM pemandu.aduan WHERE id = @id", new { id }, cancellationToken: ct));
        if (aduan is null) return Results.NotFound();
        var (k, tolak) = await pengawal.SemakAsync(KodKegunaan.TriajAduan, user, ct);
        if (tolak is not null) return tolak.KeHasil();

        var a = aduan.Value;
        // The complaint text is untrusted public input: it is fenced and the prompt tells the model to treat it as data.
        var isi = $"Kategori dipilih pengadu: {a.Kategori}\nLokasi: {a.Lokasi ?? "-"}\nNo. kenderaan: {a.NoPendaftaran ?? "-"}\n"
            + $"Teks aduan:\n<<<\n{k!.SamarJika(a.Keterangan)}\n>>>";
        try
        {
            var (j, _) = await pengawal.LengkapAsync(klien, k, [new("system", k.Kegunaan.ArahanSistem), new("user", isi)], user, $"aduan:{id}", json: true, ct);
            var simpan = await SimpanAnalisisAsync(conn, "ADUAN", id, j.Teks.Trim(), j.Model, user, ct);
            return Results.Ok(Tafsir(simpan.Kandungan, simpan.Model, simpan.DiciptaPada));
        }
        catch (RalatLlmException e)
        {
            return Results.Problem(statusCode: 502, title: e.Message);
        }
    }

    /// <summary>Reads the model's JSON (also when wrapped in text or a code fence) and keeps only allowed values.</summary>
    internal static CadanganTriaj Tafsir(string mentah, string? model, DateTimeOffset masa)
    {
        var mula = mentah.IndexOf('{');
        var akhir = mentah.LastIndexOf('}');
        if (mula >= 0 && akhir > mula)
        {
            try
            {
                using var doc = JsonDocument.Parse(mentah[mula..(akhir + 1)]);
                string? S(string n) => doc.RootElement.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()?.Trim() : null;
                var kat = S("kategori")?.ToUpperInvariant();
                var utama = S("keutamaan")?.ToUpperInvariant();
                var sah = kat is not null && KategoriAduan.Contains(kat) && utama is not null && Keutamaan.Contains(utama);
                return new CadanganTriaj(sah, sah ? kat : null, sah ? utama : null, S("ringkasan"), S("cadangan_tindakan"), S("sebab"), mentah, model, masa);
            }
            catch (JsonException)
            {
            }
        }
        return new CadanganTriaj(false, null, null, null, null, null, mentah, model, masa);
    }

    // ---------- Stored analyses ----------

    private static Task<HasilAnalisis?> TerakhirAsync(NpgsqlConnection conn, string jenis, long rujukanId, CancellationToken ct) =>
        conn.QuerySingleOrDefaultAsync<HasilAnalisis>(new CommandDefinition("""
            SELECT id, jenis, rujukan_id AS RujukanId, kandungan, model, dicipta_oleh AS DiciptaOleh, dicipta_pada AS DiciptaPada
            FROM ai.analisis WHERE jenis = @jenis AND rujukan_id = @rujukanId ORDER BY dicipta_pada DESC, id DESC LIMIT 1
            """, new { jenis, rujukanId }, cancellationToken: ct));

    private static Task<HasilAnalisis> SimpanAnalisisAsync(NpgsqlConnection conn, string jenis, long rujukanId, string kandungan, string? model,
        ClaimsPrincipal user, CancellationToken ct) =>
        conn.QuerySingleAsync<HasilAnalisis>(new CommandDefinition("""
            INSERT INTO ai.analisis (jenis, rujukan_id, kandungan, model, dicipta_oleh) VALUES (@jenis, @rujukanId, @kandungan, @model, @oleh)
            RETURNING id, jenis, rujukan_id AS RujukanId, kandungan, model, dicipta_oleh AS DiciptaOleh, dicipta_pada AS DiciptaPada
            """, new { jenis, rujukanId, kandungan = kandungan.Length == 0 ? "(Model tidak memberi jawapan.)" : kandungan, model, oleh = JejakAudit.Pelaku(user) },
            cancellationToken: ct));
}
