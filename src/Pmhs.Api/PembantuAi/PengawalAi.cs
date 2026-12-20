using System.Diagnostics;
using System.Security.Claims;
using Dapper;
using Npgsql;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.PembantuAi;

/// <summary>Keys of the llm.* rows in tadbir.parameter (V0014).</summary>
public static class KunciLlm
{
    public const string Aktif = "llm.aktif";
    public const string Suhu = "llm.suhu";
    public const string TokenMaks = "llm.token_maks";
    public const string TamatMasaSaat = "llm.tamat_masa_saat";
    public const string HadSeminit = "llm.had_seminit_pengguna";
    public const string HadSehari = "llm.had_sehari_pengguna";
    public const string KonteksMesej = "llm.konteks_mesej";
    public const string RagPetikan = "llm.rag_petikan";
    public const string PanjangMesejMaks = "llm.panjang_mesej_maks";
    public const string SamarDataPeribadi = "llm.samar_data_peribadi";
    public const string SimpanPerbualanHari = "llm.simpan_perbualan_hari";
    public const string SimpanLogHari = "llm.simpan_log_hari";
}

/// <summary>Feature codes in ai.kegunaan.</summary>
public static class KodKegunaan
{
    public const string Sembang = "SEMBANG";
    public const string AnalisisInsiden = "ANALISIS_INSIDEN";
    public const string TriajAduan = "TRIAJ_ADUAN";
    public const string SembangAwam = "SEMBANG_AWAM";
}

// Property-style (not positional) because Dapper cannot pass text[] columns to a constructor.
public sealed record KegunaanAi
{
    public string Kod { get; init; } = "";
    public string Nama { get; init; } = "";
    public string Keterangan { get; init; } = "";
    public bool Aktif { get; init; }
    public string[] Peranan { get; init; } = [];
    public string[] PerananDibenarkan { get; init; } = [];
    public string? Model { get; init; }
    public string ArahanSistem { get; init; } = "";
    public decimal? Suhu { get; init; }
    public int? TokenMaks { get; init; }
    public DateTimeOffset DikemasKiniPada { get; init; }
    public string DikemasKiniOleh { get; init; } = "";

    public bool BolehDigunakan(ClaimsPrincipal user) => Aktif && Peranan.Any(user.IsInRole);
}

/// <summary>Everything a model call needs, decided once per request: the feature, the settings and the resolved model.</summary>
public sealed record KonteksPanggilan(KegunaanAi Kegunaan, Tetapan Tetapan, string Model, decimal Suhu, int TokenMaks, TimeSpan TamatMasa, bool Samar)
{
    public string SamarJika(string teks) => Samar ? PenyamarData.Samar(teks) : teks;
}

/// <summary>Why a call was refused before reaching the model.</summary>
public sealed record Penolakan(int Status, string Mesej)
{
    public IResult KeHasil() => Results.Problem(statusCode: Status, title: Mesej);
}

/// <summary>
/// Gatekeeper for every model call: module switch, feature switch and roles, per-user limits, and the usage log.
/// Settings are read per request so a change in the admin screen applies at once.
/// </summary>
public sealed class PengawalAi(NpgsqlDataSource db, TetapanLlm tetapan)
{
    public TetapanLlm TetapanPelayan => tetapan;

    public static async Task<IReadOnlyList<KegunaanAi>> SenaraiKegunaanAsync(NpgsqlConnection conn, CancellationToken ct) =>
        (await conn.QueryAsync<KegunaanAi>(new CommandDefinition("""
            SELECT kod, nama, keterangan, aktif, peranan, peranan_dibenarkan AS PerananDibenarkan, model, arahan_sistem AS ArahanSistem,
                   suhu, token_maks AS TokenMaks, dikemas_kini_pada AS DikemasKiniPada, dikemas_kini_oleh AS DikemasKiniOleh
            FROM ai.kegunaan ORDER BY susunan, kod
            """, cancellationToken: ct))).ToList();

    /// <summary>Checks everything before a model call. Returns the call context, or why it is refused.</summary>
    /// <param name="semakPeranan">False only where the caller is already authorised another way (the admin test screen
    /// trying the public chatbot, which has no roles).</param>
    public async Task<(KonteksPanggilan? Konteks, Penolakan? Tolak)> SemakAsync(string kod, ClaimsPrincipal user, CancellationToken ct,
        bool semakPeranan = true)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var t = await ParameterSistem.BacaTetapanAsync(conn, ct);
        var k = (await SenaraiKegunaanAsync(conn, ct)).FirstOrDefault(x => x.Kod == kod);
        if (!t.Ya(KunciLlm.Aktif, true)) return (null, new Penolakan(503, "Pembantu AI dimatikan oleh pentadbir."));
        if (k is null || !k.Aktif) return (null, new Penolakan(503, "Fungsi AI ini dimatikan oleh pentadbir."));
        if (semakPeranan && !k.Peranan.Any(user.IsInRole)) return (null, new Penolakan(403, "Peranan anda tidak dibenarkan menggunakan fungsi AI ini."));
        if (!tetapan.Dikonfigurasi) return (null, new Penolakan(503, "Pelayan model AI belum dikonfigurasi."));

        var pengguna = Pengguna(user);
        var (seminit, sehari) = await conn.QuerySingleAsync<(long, long)>(new CommandDefinition("""
            SELECT count(*) FILTER (WHERE masa > now() - interval '1 minute'), count(*)
            FROM ai.log_panggilan WHERE pengguna = @pengguna AND masa > now() - interval '1 day'
            """, new { pengguna }, cancellationToken: ct));
        if (seminit >= t.Integer(KunciLlm.HadSeminit, 10)) return (null, new Penolakan(429, "Terlalu banyak permintaan AI. Cuba lagi sebentar."));
        if (sehari >= t.Integer(KunciLlm.HadSehari, 200)) return (null, new Penolakan(429, "Had harian permintaan AI anda telah dicapai."));

        var konteks = new KonteksPanggilan(k, t,
            string.IsNullOrWhiteSpace(k.Model) ? tetapan.ModelLalai : k.Model!,
            k.Suhu ?? t.Perpuluhan(KunciLlm.Suhu, 0.3m),
            k.TokenMaks ?? t.Integer(KunciLlm.TokenMaks, 1024),
            TimeSpan.FromSeconds(t.Integer(KunciLlm.TamatMasaSaat, 120)),
            t.Ya(KunciLlm.SamarDataPeribadi, true));
        return (konteks, null);
    }

    /// <summary>Records one model call (counts and timings only, never the text).</summary>
    public Task LogAsync(string kegunaan, ClaimsPrincipal user, string? model, string status, int? tokenMasuk, int? tokenKeluar,
        long tempohMs, string? ralat, string? rujukan) =>
        LogAsync(kegunaan, Pengguna(user), JejakAudit.Pelaku(user), model, status, tokenMasuk, tokenKeluar, tempohMs, ralat, rujukan);

    /// <summary>Same, for callers without a signed-in user (the public chatbot logs "awam:&lt;visitor hash&gt;").</summary>
    public async Task LogAsync(string kegunaan, string pengguna, string nama, string? model, string status, int? tokenMasuk, int? tokenKeluar,
        long tempohMs, string? ralat, string? rujukan)
    {
        await using var conn = await db.OpenConnectionAsync(CancellationToken.None);
        await conn.ExecuteAsync("""
            INSERT INTO ai.log_panggilan (kegunaan, pengguna, nama_pengguna, model, status, token_masuk, token_keluar, tempoh_ms, ralat, rujukan)
            VALUES (@kegunaan, @pengguna, @nama, @model, @status, @tokenMasuk, @tokenKeluar, @tempoh, @ralat, @rujukan)
            """, new
        {
            kegunaan,
            pengguna,
            nama,
            model,
            status,
            tokenMasuk,
            tokenKeluar,
            tempoh = (int)Math.Min(tempohMs, int.MaxValue),
            ralat = ralat is null ? null : KlienLlm.Potong(ralat, 500),
            rujukan,
        });
    }

    /// <summary>
    /// Runs one non-streamed call with the feature's timeout and logs it. Throws <see cref="RalatLlmException"/> on failure
    /// (already logged), so callers turn it into a 502/504.
    /// </summary>
    public async Task<(JawapanLlm Jawapan, long TempohMs)> LengkapAsync(IKlienLlm klien, KonteksPanggilan k, IReadOnlyList<MesejLlm> mesej,
        ClaimsPrincipal user, string? rujukan, bool json, CancellationToken ct)
    {
        using var had = CancellationTokenSource.CreateLinkedTokenSource(ct);
        had.CancelAfter(k.TamatMasa);
        var jam = Stopwatch.StartNew();
        try
        {
            var j = await klien.LengkapAsync(new PermintaanLlm(k.Model, mesej, k.Suhu, k.TokenMaks, json), had.Token);
            await LogAsync(k.Kegunaan.Kod, user, j.Model, "OK", j.TokenMasuk, j.TokenKeluar, jam.ElapsedMilliseconds, null, rujukan);
            return (j, jam.ElapsedMilliseconds);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            await LogAsync(k.Kegunaan.Kod, user, k.Model, "TAMAT_MASA", null, null, jam.ElapsedMilliseconds, null, rujukan);
            throw new RalatLlmException("Pelayan model tidak menjawab dalam tempoh yang ditetapkan.");
        }
        catch (RalatLlmException e)
        {
            await LogAsync(k.Kegunaan.Kod, user, k.Model, "RALAT", null, null, jam.ElapsedMilliseconds, e.Message, rujukan);
            throw;
        }
    }

    public static string Pengguna(ClaimsPrincipal user) => user.FindFirstValue("sub") ?? user.Identity?.Name ?? "tidak-diketahui";
}
