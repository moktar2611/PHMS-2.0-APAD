using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using Dapper;
using Npgsql;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Telematik;

// DTOs of the provider-hosted API in /mnt/project-files/data-model-api/pmhs2-api-telematik.yaml (draft 0.1).
// Field names are the provider contract's (English), not PMHS's.
internal sealed record HalamanPenyedia<T>(List<T> Items, string? NextCursor, bool HasMore);

internal sealed record KenderaanPenyedia(string ProviderVehicleRef, string RegistrationNo, string? Status);

internal sealed record KedudukanPenyedia(
    string ProviderVehicleRef, DateTimeOffset RecordedAt, double Lat, double Lon, float? SpeedKmh, float? HeadingDeg,
    string? EngineStatus, float? OdometerKm, bool? GpsValid, string? DriverIdRef);

internal sealed record PeristiwaPenyedia(
    string EventId, string ProviderVehicleRef, string Type, DateTimeOffset OccurredAt, double Lat, double Lon,
    float? SpeedKmh, float? SpeedLimitKmh, float? GForce, int? DurationS, bool? HasRecording);

internal sealed record SampelPenyedia(
    DateTimeOffset T, double Lat, double Lon, float? SpeedKmh, float? HeadingDeg, float? AccelX, float? AccelY, float? AccelZ, bool? Brake);

internal sealed record RakamanPenyedia(string EventId, string ProviderVehicleRef, DateTimeOffset ImpactAt, List<SampelPenyedia> Samples);

internal sealed record TokenPenyedia([property: JsonPropertyName("access_token")] string AccessToken, [property: JsonPropertyName("expires_in")] int ExpiresIn);

public sealed record HasilTarik(int Kedudukan, int Peristiwa, int Amaran, int Rakaman, int TidakDikenali);

public sealed record Penyedia(
    string Kod, string Nama, string? KlienId, string? UrlTarik, string? UrlToken, string? KlienTarik, int SelangTarikSaat,
    bool Aktif, DateTimeOffset? TerakhirTarik, DateTimeOffset? TerakhirTarikOk, string? RalatTarik,
    DateTimeOffset? TerakhirDiterima, long RekodSejamLepas);

/// <summary>
/// REST pull from providers (the integration model of the proposal, s.2 and s.9.1): PMHS calls each provider's
/// API with an opaque cursor, so late store-and-forward data still arrives. Data and cursor commit together.
/// </summary>
public sealed class PenarikTelematik(
    HttpClient http, NpgsqlDataSource db, IConfiguration config, ILogger<PenarikTelematik> log)
{
    public const int HadHalaman = 10;
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;
    private static readonly ConcurrentDictionary<string, (string Token, DateTimeOffset Tamat)> Token = new(StringComparer.Ordinal);

    private sealed record BarisPenyedia(string Kod, string UrlTarik, string? UrlToken, string? KlienTarik, string? KursorKedudukan, string? KursorPeristiwa);

    public async Task<HasilTarik> TarikAsync(string kod, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var p = await conn.QuerySingleOrDefaultAsync<BarisPenyedia>(new CommandDefinition("""
            SELECT kod AS Kod, url_tarik AS UrlTarik, url_token AS UrlToken, klien_tarik AS KlienTarik,
                   kursor_kedudukan AS KursorKedudukan, kursor_peristiwa AS KursorPeristiwa
            FROM telematik.penyedia WHERE kod = @kod AND url_tarik IS NOT NULL
            """, new { kod }, cancellationToken: ct))
            ?? throw new InvalidOperationException($"Penyedia {kod} tiada URL tarikan.");

        try
        {
            var hasil = await TarikSemuaAsync(conn, p, ct);
            await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE telematik.penyedia SET terakhir_tarik = now(), terakhir_tarik_ok = now(), ralat_tarik = NULL WHERE kod = @kod
                """, new { kod }, cancellationToken: ct));
            return hasil;
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or InvalidOperationException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            log.LogWarning(e, "Tarikan daripada penyedia {Kod} gagal", kod);
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE telematik.penyedia SET terakhir_tarik = now(), ralat_tarik = @Ralat WHERE kod = @kod",
                new { kod, Ralat = e.Message.Length > 500 ? e.Message[..500] : e.Message }, cancellationToken: ct));
            throw;
        }
    }

    private async Task<HasilTarik> TarikSemuaAsync(NpgsqlConnection conn, BarisPenyedia p, CancellationToken ct)
    {
        var pautan = await PautanAsync(conn, p.Kod, ct);
        if (pautan.Count == 0) pautan = await SegarkanKenderaanAsync(conn, p, ct);

        int kedudukan = 0, peristiwa = 0, amaran = 0, tidakDikenali = 0;
        var sudahSegar = false;

        // Positions, page by page. A page and its cursor commit in one transaction.
        var kursor = p.KursorKedudukan;
        for (var i = 0; i < HadHalaman; i++)
        {
            var halaman = await GetAsync<HalamanPenyedia<KedudukanPenyedia>>(p, "positions" + Kursor(kursor), ct);
            if (!sudahSegar && halaman.Items.Any(x => !pautan.ContainsKey(x.ProviderVehicleRef)))
            {
                pautan = await SegarkanKenderaanAsync(conn, p, ct);
                sudahSegar = true;
            }

            var kini = DateTimeOffset.UtcNow;
            var rekod = new List<KedudukanMasuk>();
            foreach (var x in halaman.Items.Where(x => x.GpsValid != false))
            {
                if (!pautan.TryGetValue(x.ProviderVehicleRef, out var k))
                {
                    tidakDikenali++;
                    continue;
                }
                var m = new KedudukanMasuk(x.RecordedAt, k.No, k.Syarikat, x.Lat, x.Lon, x.SpeedKmh, x.HeadingDeg,
                    x.EngineStatus, x.OdometerKm, x.DriverIdRef);
                if (PemprosesTelematik.Sahkan(m, kini).Count == 0) rekod.Add(PemprosesTelematik.Normalkan(m));
            }

            await using var tx = await conn.BeginTransactionAsync(ct);
            var h = await PemprosesTelematik.ProsesKedudukanAsync(conn, tx, p.Kod, rekod, ct);
            await conn.ExecuteAsync(new CommandDefinition("UPDATE telematik.penyedia SET kursor_kedudukan = @Kursor WHERE kod = @Kod",
                new { Kursor = halaman.NextCursor ?? kursor, p.Kod }, tx, cancellationToken: ct));
            await tx.CommitAsync(ct);
            kedudukan += h.Diterima;
            amaran += h.Amaran;
            kursor = halaman.NextCursor ?? kursor;
            if (!halaman.HasMore) break;
        }

        // Device events.
        kursor = p.KursorPeristiwa;
        for (var i = 0; i < HadHalaman; i++)
        {
            var halaman = await GetAsync<HalamanPenyedia<PeristiwaPenyedia>>(p, "events" + Kursor(kursor), ct);
            var kini = DateTimeOffset.UtcNow;
            var rekod = new List<PeristiwaMasuk>();
            foreach (var x in halaman.Items)
            {
                if (!pautan.TryGetValue(x.ProviderVehicleRef, out var k))
                {
                    tidakDikenali++;
                    continue;
                }
                var m = new PeristiwaMasuk(x.EventId, k.No, k.Syarikat, x.Type, x.OccurredAt, x.Lat, x.Lon, x.SpeedKmh, x.SpeedLimitKmh,
                    x.GForce, x.DurationS, x.HasRecording ?? false);
                if (PemprosesTelematik.Sahkan(m, kini).Count == 0) rekod.Add(m);
            }

            await using var tx = await conn.BeginTransactionAsync(ct);
            var h = await PemprosesTelematik.ProsesPeristiwaAsync(conn, tx, p.Kod, rekod, ct);
            await conn.ExecuteAsync(new CommandDefinition("UPDATE telematik.penyedia SET kursor_peristiwa = @Kursor WHERE kod = @Kod",
                new { Kursor = halaman.NextCursor ?? kursor, p.Kod }, tx, cancellationToken: ct));
            await tx.CommitAsync(ct);
            peristiwa += h.Diterima;
            amaran += h.Amaran;
            kursor = halaman.NextCursor ?? kursor;
            if (!halaman.HasMore) break;
        }

        var rakaman = await TarikRakamanAsync(conn, p, ct);
        return new HasilTarik(kedudukan, peristiwa, amaran, rakaman, tidakDikenali);
    }

    /// <summary>
    /// Crash recordings opened from this provider's events that have no device samples yet. The provider answers 202
    /// while the device is still uploading; we try again on the next cycle for up to an hour.
    /// </summary>
    private async Task<int> TarikRakamanAsync(NpgsqlConnection conn, BarisPenyedia p, CancellationToken ct)
    {
        var menunggu = await conn.QueryAsync<(long Id, string Rujukan)>(new CommandDefinition("""
            SELECT id, rujukan_penyedia FROM telematik.rakaman_hentaman
            WHERE penyedia_kod = @Kod AND rujukan_penyedia IS NOT NULL AND sampel_diterima_pada IS NULL
              AND dicipta_pada > now() - INTERVAL '1 hour'
            ORDER BY id LIMIT 20
            """, new { p.Kod }, cancellationToken: ct));

        var bil = 0;
        foreach (var (id, rujukan) in menunggu)
        {
            using var res = await HantarAsync(p, "accident-recordings/" + Uri.EscapeDataString(rujukan), ct);
            if (res.StatusCode is HttpStatusCode.Accepted or HttpStatusCode.NotFound) continue;
            res.EnsureSuccessStatusCode();
            var r = await res.Content.ReadFromJsonAsync<RakamanPenyedia>(Json, ct);
            if (r is null || r.Samples.Count == 0) continue;

            await using var tx = await conn.BeginTransactionAsync(ct);
            await PemprosesTelematik.SimpanSampelAsync(conn, tx, id, r.Samples
                .Select(s => new SampelMasuk(s.T, s.Lat, s.Lon, s.SpeedKmh, s.HeadingDeg, s.AccelX, s.AccelY, s.AccelZ, s.Brake)).ToList(), ct);
            await tx.CommitAsync(ct);
            bil++;
        }
        return bil;
    }

    private static async Task<Dictionary<string, (string No, string Syarikat)>> PautanAsync(NpgsqlConnection conn, string kod, CancellationToken ct) =>
        (await conn.QueryAsync<(string Rujukan, string No, string Syarikat)>(new CommandDefinition("""
            SELECT p.rujukan_penyedia, p.no_pendaftaran, k.syarikat_id
            FROM telematik.pautan_kenderaan p
            JOIN teras.kenderaan k ON k.no_pendaftaran = p.no_pendaftaran AND k.aktif
            WHERE p.penyedia_kod = @kod
            """, new { kod }, cancellationToken: ct)))
            .ToDictionary(x => x.Rujukan, x => (x.No, x.Syarikat), StringComparer.Ordinal);

    /// <summary>
    /// Refreshes the provider-reference to registration-number links from GET /vehicles. Only vehicles registered and
    /// active in the Modul Pentadbiran are accepted, because the company comes from that register.
    /// GUESS: pulled data for unregistered vehicles is dropped (counted as "tidak dikenali"), unlike pushed data.
    /// </summary>
    private async Task<Dictionary<string, (string No, string Syarikat)>> SegarkanKenderaanAsync(NpgsqlConnection conn, BarisPenyedia p, CancellationToken ct)
    {
        string? kursor = null;
        var semua = new List<KenderaanPenyedia>();
        for (var i = 0; i < HadHalaman; i++)
        {
            var halaman = await GetAsync<HalamanPenyedia<KenderaanPenyedia>>(p, "vehicles" + Kursor(kursor), ct);
            semua.AddRange(halaman.Items.Where(v => v.Status is null or "ACTIVE"));
            kursor = halaman.NextCursor;
            if (!halaman.HasMore || kursor is null) break;
        }

        await using var tx = await conn.BeginTransactionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO telematik.pautan_kenderaan (penyedia_kod, rujukan_penyedia, no_pendaftaran)
            SELECT @Kod, r, n FROM unnest(@Rujukan::text[], @No::text[]) AS u(r, n)
            ON CONFLICT (penyedia_kod, rujukan_penyedia) DO UPDATE SET no_pendaftaran = EXCLUDED.no_pendaftaran, dikemas_kini_pada = now()
            """, new
        {
            p.Kod,
            Rujukan = semua.Select(v => v.ProviderVehicleRef).ToArray(),
            No = semua.Select(v => RujukanEndpoints.NormalkanNoPendaftaran(v.RegistrationNo)).ToArray(),
        }, tx, cancellationToken: ct));
        await tx.CommitAsync(ct);
        return await PautanAsync(conn, p.Kod, ct);
    }

    private static string Kursor(string? kursor) =>
        "?limit=1000" + (string.IsNullOrEmpty(kursor) ? "" : "&cursor=" + Uri.EscapeDataString(kursor));

    private async Task<T> GetAsync<T>(BarisPenyedia p, string laluan, CancellationToken ct)
    {
        using var res = await HantarAsync(p, laluan, ct);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<T>(Json, ct) ?? throw new JsonException($"Respons kosong daripada {laluan}");
    }

    private async Task<HttpResponseMessage> HantarAsync(BarisPenyedia p, string laluan, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, new Uri(new Uri(p.UrlTarik.TrimEnd('/') + "/"), laluan));
        if (p.UrlToken is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await TokenAsync(p, ct));
        return await http.SendAsync(req, ct);
    }

    /// <summary>OAuth2 client credentials issued by the provider to APAD. The secret lives in configuration (OpenBao in production).</summary>
    private async Task<string> TokenAsync(BarisPenyedia p, CancellationToken ct)
    {
        if (Token.TryGetValue(p.Kod, out var t) && t.Tamat > DateTimeOffset.UtcNow.AddSeconds(30)) return t.Token;

        var rahsia = config[$"Telematik:RahsiaPenyedia:{p.Kod}"]
            ?? throw new InvalidOperationException($"Telematik:RahsiaPenyedia:{p.Kod} tidak ditetapkan.");
        using var res = await http.PostAsync(p.UrlToken, new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "client_credentials",
            ["client_id"] = p.KlienTarik ?? "pmhs",
            ["client_secret"] = rahsia,
            ["scope"] = "pmhs.read",
        }), ct);
        res.EnsureSuccessStatusCode();
        var token = await res.Content.ReadFromJsonAsync<TokenPenyedia>(Json, ct) ?? throw new JsonException("Token kosong");
        Token[p.Kod] = (token.AccessToken, DateTimeOffset.UtcNow.AddSeconds(Math.Max(60, token.ExpiresIn)));
        return token.AccessToken;
    }
}

/// <summary>
/// Runs <see cref="PenarikTelematik"/> for every active provider whose interval has passed. A session advisory lock per
/// provider means several API instances never pull the same provider at once.
/// </summary>
public sealed class PerkhidmatanTarik(IServiceScopeFactory scopes, NpgsqlDataSource db, IConfiguration config, ILogger<PerkhidmatanTarik> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("Telematik:Tarik:Aktif", true)) return;
        var selang = TimeSpan.FromSeconds(Math.Max(1, config.GetValue("Telematik:Tarik:SelangSemakSaat", 5)));
        using var pemasa = new PeriodicTimer(selang);
        do
        {
            try
            {
                await KitaranAsync(stoppingToken);
            }
            catch (Exception e) when (e is NpgsqlException or HttpRequestException or InvalidOperationException or JsonException)
            {
                log.LogWarning(e, "Kitaran tarikan telematik gagal");
            }
        }
        while (await pemasa.WaitForNextTickAsync(stoppingToken));
    }

    private async Task KitaranAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var tiba = await conn.QueryAsync<string>(new CommandDefinition("""
            SELECT kod FROM telematik.penyedia
            WHERE aktif AND url_tarik IS NOT NULL
              AND (terakhir_tarik IS NULL OR terakhir_tarik + make_interval(secs => selang_tarik_saat) <= now())
            ORDER BY kod
            """, cancellationToken: ct));
        foreach (var kod in tiba)
        {
            if (!await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT pg_try_advisory_lock(hashtext('pmhs-tarik:' || @kod))", new { kod }, cancellationToken: ct))) continue;
            try
            {
                using var scope = scopes.CreateScope();
                var h = await scope.ServiceProvider.GetRequiredService<PenarikTelematik>().TarikAsync(kod, ct);
                log.LogInformation("Tarik {Kod}: {Kedudukan} kedudukan, {Peristiwa} peristiwa, {Amaran} amaran, {Tidak} tidak dikenali",
                    kod, h.Kedudukan, h.Peristiwa, h.Amaran, h.TidakDikenali);
            }
            catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException or InvalidOperationException && !ct.IsCancellationRequested)
            {
                // Already recorded on the provider row by TarikAsync.
            }
            finally
            {
                await conn.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_unlock(hashtext('pmhs-tarik:' || @kod))", new { kod }, cancellationToken: CancellationToken.None));
            }
        }
    }
}
