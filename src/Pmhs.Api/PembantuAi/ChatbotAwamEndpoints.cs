using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Npgsql;
using Pmhs.Api.Pemandu;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.PembantuAi;

/// <summary>Keys of the llm_awam.* rows in tadbir.parameter (V0015).</summary>
public static class KunciLlmAwam
{
    public const string Aktif = "llm_awam.aktif";
    public const string PaparPortal = "llm_awam.papar_portal";
    public const string PaparAplikasi = "llm_awam.papar_aplikasi";
    public const string HadSeminitPelawat = "llm_awam.had_seminit_pelawat";
    public const string HadSehariPelawat = "llm_awam.had_sehari_pelawat";
    public const string HadSehariSemua = "llm_awam.had_sehari_semua";
    public const string SerentakMaks = "llm_awam.serentak_maks";
    public const string PanjangMesejMaks = "llm_awam.panjang_mesej_maks";
    public const string MesejSesiMaks = "llm_awam.mesej_sesi_maks";
    public const string KonteksMesej = "llm_awam.konteks_mesej";
    public const string RagPetikan = "llm_awam.rag_petikan";
    public const string DataAduan = "llm_awam.data_aduan";
    public const string DataKetibaan = "llm_awam.data_ketibaan";
    public const string KetibaanBaris = "llm_awam.ketibaan_baris";
    public const string DataNotis = "llm_awam.data_notis";
    public const string SimpanTeks = "llm_awam.simpan_teks";
    public const string SimpanSesiHari = "llm_awam.simpan_sesi_hari";
}

/// <summary>Keys of ai.teks_awam.</summary>
public static class KunciTeksAwam
{
    public const string Salam = "SALAM";
    public const string Penafian = "PENAFIAN";
    public const string Dimatikan = "DIMATIKAN";
    public const string Sibuk = "SIBUK";
}

/// <summary>What the public widget and app need before the first question, in the visitor's language.</summary>
public sealed record StatusChatbotAwam(bool Aktif, bool PaparPortal, bool PaparAplikasi, string Bahasa, string Salam, string Penafian, string Dimatikan,
    string Sibuk, IReadOnlyList<string> Cadangan, int PanjangMesejMaks, int MesejSesiMaks);

public sealed record SembangAwamMasuk(Guid? SesiId, string? Mesej, string? Bahasa, string? Saluran);

public sealed record MaklumBalasAwamMasuk(Guid SesiId, long MesejId, int Nilai, string? Ulasan);

/// <summary>
/// Gatekeeper for the public chatbot: switches, per-visitor and all-visitor daily limits, and how many answers run at once.
/// A visitor is a salted SHA-256 of the client IP, so the database never holds IP addresses.
/// </summary>
public sealed class PengawalAwam
{
    private readonly byte[] _garam;
    private readonly bool _percayaIpPortal;
    private int _berjalan;

    public PengawalAwam(IConfiguration config)
    {
        _percayaIpPortal = config.GetValue("Awam:PercayaPengepalaIpPortal", false);
        // A fixed salt (from OpenBao in production) keeps daily limits across restarts; without one, a random salt per process.
        var garam = config["ChatbotAwam:GaramPelawat"];
        _garam = string.IsNullOrEmpty(garam) ? RandomNumberGenerator.GetBytes(32) : Encoding.UTF8.GetBytes(garam);
    }

    public int Berjalan => Volatile.Read(ref _berjalan);

    /// <summary>The visitor id used for limits: "awam:" plus 24 hex characters of HMAC-SHA256(salt, client IP).</summary>
    public string Pelawat(HttpContext http)
    {
        var ip = (_percayaIpPortal ? http.Request.Headers["X-Pmhs-Ip-Awam"].FirstOrDefault() : null)
            ?? http.Connection.RemoteIpAddress?.ToString() ?? "tiada";
        return "awam:" + Convert.ToHexStringLower(HMACSHA256.HashData(_garam, Encoding.UTF8.GetBytes(ip)))[..24];
    }

    /// <summary>Takes one of the llm_awam.serentak_maks slots; false when all are in use. Release with <see cref="Keluar"/>.</summary>
    public bool CubaMasuk(int maks)
    {
        if (Interlocked.Increment(ref _berjalan) <= maks) return true;
        Interlocked.Decrement(ref _berjalan);
        return false;
    }

    public void Keluar() => Interlocked.Decrement(ref _berjalan);

    /// <summary>True when every switch the public chatbot depends on is on, for the given channel.</summary>
    public static bool Aktif(Tetapan t, KegunaanAi? k, TetapanLlm pelayan) =>
        t.Ya(KunciLlm.Aktif, true) && t.Ya(KunciLlmAwam.Aktif, true) && k is { Aktif: true } && pelayan.Dikonfigurasi;
}

/// <summary>
/// "Tanya APAD", the public chatbot: anonymous, rate limited, answers from public material and live public data only.
/// Same model server and SSE format as the officer chat (<see cref="PembantuAiEndpoints"/>).
/// </summary>
public static class ChatbotAwamEndpoints
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    public static IEndpointRouteBuilder MapChatbotAwam(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/awam/sembang").WithTags("Chatbot awam").AllowAnonymous();
        g.MapGet("/status", Status);
        g.MapPost("/", Sembang).RequireRateLimiting(AwamEndpoints.PolisiHadKadar);
        g.MapPost("/maklum-balas", MaklumBalas).RequireRateLimiting(AwamEndpoints.PolisiHadKadar);
        return app;
    }

    internal static string Bahasa(string? b) => string.Equals(b?.Trim(), "en", StringComparison.OrdinalIgnoreCase) ? "en" : "ms";

    internal static async Task<IReadOnlyDictionary<string, (string Ms, string En)>> TeksAsync(NpgsqlConnection conn, CancellationToken ct) =>
        (await conn.QueryAsync<(string Kunci, string Ms, string En)>(new CommandDefinition(
            "SELECT kunci, teks_ms, teks_en FROM ai.teks_awam", cancellationToken: ct))).ToDictionary(x => x.Kunci, x => (x.Ms, x.En));

    private static async Task<StatusChatbotAwam> Status(string? bahasa, NpgsqlDataSource db, TetapanLlm pelayan, CancellationToken ct)
    {
        var b = Bahasa(bahasa);
        await using var conn = await db.OpenConnectionAsync(ct);
        var t = await ParameterSistem.BacaTetapanAsync(conn, ct);
        var k = (await PengawalAi.SenaraiKegunaanAsync(conn, ct)).FirstOrDefault(x => x.Kod == KodKegunaan.SembangAwam);
        var teks = await TeksAsync(conn, ct);
        string T(string kunci) => teks.TryGetValue(kunci, out var v) ? (b == "en" ? v.En : v.Ms) : "";
        var cadangan = await conn.QueryAsync<string>(new CommandDefinition(
            $"SELECT {(b == "en" ? "teks_en" : "teks_ms")} FROM ai.cadangan_awam WHERE aktif ORDER BY susunan, id LIMIT 8", cancellationToken: ct));
        var aktif = PengawalAwam.Aktif(t, k, pelayan);
        return new StatusChatbotAwam(aktif, aktif && t.Ya(KunciLlmAwam.PaparPortal, true), aktif && t.Ya(KunciLlmAwam.PaparAplikasi, true), b,
            T(KunciTeksAwam.Salam), T(KunciTeksAwam.Penafian), T(KunciTeksAwam.Dimatikan), T(KunciTeksAwam.Sibuk), cadangan.ToList(),
            t.Integer(KunciLlmAwam.PanjangMesejMaks, 500), t.Integer(KunciLlmAwam.MesejSesiMaks, 30));
    }

    /// <summary>
    /// The system prompt for one public question: the feature's instructions, the language to answer in, today's date,
    /// public passages and live data. Shared with the admin test screen so officers see exactly what the model gets.
    /// </summary>
    internal static async Task<(string Arahan, IReadOnlyList<Petikan> Petikan, IReadOnlyList<DataLangsung> Data)> BinaArahanAsync(
        NpgsqlConnection conn, KegunaanAi k, Tetapan t, string soalan, string bahasa, DateTimeOffset kini, CancellationToken ct)
    {
        var petikan = await PangkalanPengetahuan.CariAwamAsync(conn, soalan, t.Integer(KunciLlmAwam.RagPetikan, 4), ct);
        var data = await DataLangsungAwam.KumpulAsync(conn, soalan, t, kini, petikan.Count + 1, ct);
        // The app runs with invariant globalization, so the Malay day name is spelt out here.
        var myt = kini.ToOffset(TimeSpan.FromHours(8));
        string[] hari = ["Ahad", "Isnin", "Selasa", "Rabu", "Khamis", "Jumaat", "Sabtu"];
        var tarikh = $"{hari[(int)myt.DayOfWeek]} {myt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)}";
        var arahan = k.ArahanSistem
            + (bahasa == "en" ? "\n\nThe visitor chose English: answer in English." : "\n\nPengguna memilih Bahasa Melayu: jawab dalam Bahasa Melayu.")
            + $"\nTarikh dan masa sekarang (waktu Malaysia): {tarikh}."
            + PangkalanPengetahuan.BlokRujukan(petikan)
            + DataLangsungAwam.Blok(data);
        return (arahan, petikan, data);
    }

    private static IResult Tolak(int status, string kod, string mesej) =>
        Results.Problem(statusCode: status, title: mesej, extensions: new Dictionary<string, object?> { ["kod"] = kod });

    /// <summary>
    /// Streams the answer as server-sent events, like the officer chat: "mula" (session id, passages and live data used),
    /// "token" (text deltas), then "tamat" (saved message id, for feedback) or "ralat". Refusals before the stream starts are
    /// problem responses whose "kod" is DIMATIKAN, SIBUK or SESI_PENUH, so the client can show the admin's text for it.
    /// </summary>
    private static async Task Sembang(SembangAwamMasuk masuk, HttpContext http, NpgsqlDataSource db, PengawalAi pengawal, PengawalAwam awam,
        TetapanLlm pelayan, IKlienLlm klien, TimeProvider jam, ILoggerFactory log, CancellationToken ct)
    {
        var bahasa = Bahasa(masuk.Bahasa);
        var saluran = string.Equals(masuk.Saluran?.Trim(), "APLIKASI", StringComparison.OrdinalIgnoreCase) ? "APLIKASI" : "PORTAL";
        await using var conn = await db.OpenConnectionAsync(ct);
        var t = await ParameterSistem.BacaTetapanAsync(conn, ct);
        var k = (await PengawalAi.SenaraiKegunaanAsync(conn, ct)).FirstOrDefault(x => x.Kod == KodKegunaan.SembangAwam);
        var teksAdmin = await TeksAsync(conn, ct);
        string T(string kunci) => teksAdmin.TryGetValue(kunci, out var v) ? (bahasa == "en" ? v.En : v.Ms) : kunci;

        if (!PengawalAwam.Aktif(t, k, pelayan) || !t.Ya(saluran == "PORTAL" ? KunciLlmAwam.PaparPortal : KunciLlmAwam.PaparAplikasi, true))
        {
            await Tolak(503, KunciTeksAwam.Dimatikan, T(KunciTeksAwam.Dimatikan)).ExecuteAsync(http);
            return;
        }
        var teks = (masuk.Mesej ?? "").Trim();
        var maks = t.Integer(KunciLlmAwam.PanjangMesejMaks, 500);
        if (teks.Length == 0 || teks.Length > maks)
        {
            await Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["mesej"] = [bahasa == "en" ? $"A question must be 1 to {maks} characters." : $"Soalan mesti antara 1 dan {maks} aksara."],
            }).ExecuteAsync(http);
            return;
        }

        var pelawat = awam.Pelawat(http);
        var (seminit, sehari, semua) = await conn.QuerySingleAsync<(long, long, long)>(new CommandDefinition("""
            SELECT count(*) FILTER (WHERE pengguna = @pelawat AND masa > now() - interval '1 minute'),
                   count(*) FILTER (WHERE pengguna = @pelawat),
                   count(*)
            FROM ai.log_panggilan WHERE kegunaan = @kod AND masa > now() - interval '1 day'
            """, new { pelawat, kod = KodKegunaan.SembangAwam }, cancellationToken: ct));
        if (seminit >= t.Integer(KunciLlmAwam.HadSeminitPelawat, 5) || sehari >= t.Integer(KunciLlmAwam.HadSehariPelawat, 50)
            || semua >= t.Integer(KunciLlmAwam.HadSehariSemua, 5000))
        {
            await Tolak(429, KunciTeksAwam.Sibuk, T(KunciTeksAwam.Sibuk)).ExecuteAsync(http);
            return;
        }

        Guid sesiId;
        if (masuk.SesiId is { } sid)
        {
            var bil = await conn.ExecuteScalarAsync<long?>(new CommandDefinition("""
                SELECT (SELECT count(*) FROM ai.mesej_awam m WHERE m.sesi_id = s.id AND m.peranan = 'user')
                FROM ai.sesi_awam s WHERE s.id = @sid
                """, new { sid }, cancellationToken: ct));
            if (bil is null)
            {
                // Expired and cleaned up, or never existed: start afresh rather than fail.
                sesiId = await SesiBaharuAsync(conn, saluran, bahasa, pelawat, ct);
            }
            else if (bil >= t.Integer(KunciLlmAwam.MesejSesiMaks, 30))
            {
                await Tolak(409, "SESI_PENUH", bahasa == "en"
                    ? "This conversation has reached its question limit. Please start a new conversation."
                    : "Perbualan ini telah mencapai had soalan. Sila mulakan perbualan baharu.").ExecuteAsync(http);
                return;
            }
            else
            {
                sesiId = sid;
            }
        }
        else
        {
            sesiId = await SesiBaharuAsync(conn, saluran, bahasa, pelawat, ct);
        }

        if (!awam.CubaMasuk(t.Integer(KunciLlmAwam.SerentakMaks, 4)))
        {
            await Tolak(429, KunciTeksAwam.Sibuk, T(KunciTeksAwam.Sibuk)).ExecuteAsync(http);
            return;
        }
        try
        {
            await JawabAsync(http, conn, db, pengawal, klien, jam, log, k!, t, sesiId, pelawat, bahasa, PenyamarData.Samar(teks), ct);
        }
        finally
        {
            awam.Keluar();
        }
    }

    private static Task<Guid> SesiBaharuAsync(NpgsqlConnection conn, string saluran, string bahasa, string pelawat, CancellationToken ct) =>
        conn.ExecuteScalarAsync<Guid>(new CommandDefinition(
            "INSERT INTO ai.sesi_awam (saluran, bahasa, pelawat) VALUES (@saluran, @bahasa, @pelawat) RETURNING id",
            new { saluran, bahasa, pelawat }, cancellationToken: ct));

    private static async Task JawabAsync(HttpContext http, NpgsqlConnection conn, NpgsqlDataSource db, PengawalAi pengawal, IKlienLlm klien,
        TimeProvider jamSistem, ILoggerFactory log, KegunaanAi k, Tetapan t, Guid sesiId, string pelawat, string bahasa, string teks, CancellationToken ct)
    {
        var simpanTeks = t.Ya(KunciLlmAwam.SimpanTeks, true);
        var model = string.IsNullOrWhiteSpace(k.Model) ? pengawal.TetapanPelayan.ModelLalai : k.Model!;
        var suhu = k.Suhu ?? t.Perpuluhan(KunciLlm.Suhu, 0.3m);
        var tokenMaks = k.TokenMaks ?? t.Integer(KunciLlm.TokenMaks, 1024);

        // Earlier turns (stored masked); empty when transcripts are not kept.
        var sejarah = (await conn.QueryAsync<(string Peranan, string Kandungan)>(new CommandDefinition("""
            SELECT peranan, kandungan FROM (
                SELECT id, peranan, kandungan FROM ai.mesej_awam WHERE sesi_id = @sesiId AND kandungan <> '' ORDER BY id DESC LIMIT @had
            ) x ORDER BY id
            """, new { sesiId, had = t.Integer(KunciLlmAwam.KonteksMesej, 6) }, cancellationToken: ct))).ToList();
        var (arahan, petikan, data) = await BinaArahanAsync(conn, k, t, teks, bahasa, jamSistem.GetUtcNow(), ct);
        var rujukan = new
        {
            rujukan = petikan.Select(p => new { p.No, p.Tajuk, p.Sumber }),
            data = data.Select(d => new { d.No, d.Jenis, d.Tajuk, d.Pautan }),
        };
        var rujukanJson = JsonSerializer.Serialize(rujukan, Json);

        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO ai.mesej_awam (sesi_id, peranan, kandungan) VALUES (@sesiId, 'user', @kandungan);
            UPDATE ai.sesi_awam SET dikemas_kini_pada = now(), bahasa = @bahasa WHERE id = @sesiId;
            """, new { sesiId, kandungan = simpanTeks ? teks : "", bahasa }, cancellationToken: ct));

        var mesej = new List<MesejLlm> { new("system", arahan) };
        mesej.AddRange(sejarah.Select(m => new MesejLlm(m.Peranan, m.Kandungan)));
        mesej.Add(new MesejLlm("user", teks));

        http.Response.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-cache";
        http.Response.Headers["X-Accel-Buffering"] = "no";
        await PeristiwaAsync(http, "mula", new { sesiId, rujukan.rujukan, rujukan.data }, ct);

        using var had = CancellationTokenSource.CreateLinkedTokenSource(ct);
        had.CancelAfter(TimeSpan.FromSeconds(t.Integer(KunciLlm.TamatMasaSaat, 120)));
        var jam = Stopwatch.StartNew();
        var jawapan = new StringBuilder();
        int? tokenMasuk = null, tokenKeluar = null;
        var status = "OK";
        string? ralat = null;
        try
        {
            await foreach (var c in klien.StrimAsync(new PermintaanLlm(model, mesej, suhu, tokenMaks), had.Token))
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
            status = "DIBATALKAN";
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
            log.CreateLogger(nameof(ChatbotAwamEndpoints)).LogWarning(e, "Panggilan model chatbot awam gagal");
        }

        await pengawal.LogAsync(KodKegunaan.SembangAwam, pelawat, "Orang awam", model, status, tokenMasuk, tokenKeluar, jam.ElapsedMilliseconds, ralat,
            $"sesi-awam:{sesiId}");

        long? mesejId = null;
        if (jawapan.Length > 0)
        {
            await using var c2 = await db.OpenConnectionAsync(CancellationToken.None);
            mesejId = await c2.ExecuteScalarAsync<long>("""
                INSERT INTO ai.mesej_awam (sesi_id, peranan, kandungan, rujukan, model, tempoh_ms)
                VALUES (@sesiId, 'assistant', @kandungan, @rujukan::jsonb, @model, @tempoh) RETURNING id
                """, new { sesiId, kandungan = simpanTeks ? jawapan.ToString() : "", rujukan = rujukanJson, model, tempoh = (int)jam.ElapsedMilliseconds });
        }

        if (status == "DIBATALKAN") return;
        if (ralat is not null)
        {
            // Visitors get a plain message; the technical reason is in the call log for administrators.
            await PeristiwaAsync(http, "ralat", new
            {
                mesej = bahasa == "en" ? "Sorry, the assistant could not answer just now. Please try again." : "Maaf, pembantu tidak dapat menjawab sekarang. Sila cuba lagi.",
            }, CancellationToken.None);
            return;
        }
        await PeristiwaAsync(http, "tamat", new { mesejId, tempohMs = jam.ElapsedMilliseconds }, CancellationToken.None);
    }

    private static async Task PeristiwaAsync(HttpContext http, string nama, object data, CancellationToken ct)
    {
        await http.Response.WriteAsync($"event: {nama}\ndata: {JsonSerializer.Serialize(data, Json)}\n\n", ct);
        await http.Response.Body.FlushAsync(ct);
    }

    /// <summary>Thumbs up (1) or down (-1) on one answer, with an optional comment (masked, at most 500 characters).</summary>
    private static async Task<IResult> MaklumBalas(MaklumBalasAwamMasuk m, NpgsqlDataSource db, CancellationToken ct)
    {
        if (m.Nilai is not (1 or -1) || (m.Ulasan?.Length ?? 0) > 500)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]> { ["nilai"] = ["Nilai mesti 1 atau -1; ulasan paling banyak 500 aksara."] });
        }
        await using var conn = await db.OpenConnectionAsync(ct);
        var ulasan = string.IsNullOrWhiteSpace(m.Ulasan) ? null : PenyamarData.Samar(m.Ulasan.Trim());
        var n = await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE ai.mesej_awam SET maklum_balas = @Nilai, ulasan = @ulasan, maklum_balas_pada = now()
            WHERE id = @MesejId AND sesi_id = @SesiId AND peranan = 'assistant'
            """, new { m.Nilai, ulasan, m.MesejId, m.SesiId }, cancellationToken: ct));
        return n == 0 ? Results.NotFound() : Results.NoContent();
    }
}
