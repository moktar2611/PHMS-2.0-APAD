using System.Net;
using System.Net.Http.Headers;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Dapper;
using Npgsql;
using Pmhs.Api.AplikasiPemandu;
using Pmhs.Api.Auth;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.Sistem;

namespace Pmhs.Api.PetiNotifikasi;

public static class KunciPush
{
    public const string Aktif = "push.aktif";
    public const string Butiran = "push.butiran";
    public const string SelangSaat = "push.selang_saat";
    public const string PerantiTamatHari = "push.peranti_tamat_hari";
    public const string TopikAwam = "pmhs-awam";
}

/// <summary>Firebase Cloud Messaging settings (deployment config "Push:Fcm"; the service account comes from OpenBao).</summary>
public sealed class TetapanPush
{
    public string? ProjekId { get; set; }

    /// <summary>Path to the service-account JSON file, or the JSON itself.</summary>
    public string? AkaunPerkhidmatan { get; set; }

    public bool Dikonfigurasi => !string.IsNullOrWhiteSpace(ProjekId) && !string.IsNullOrWhiteSpace(AkaunPerkhidmatan);
}

/// <summary>One push message: to a device token or to a topic.</summary>
public sealed record MesejPush(string? Token, string? Topik, string Tajuk, string Isi, IReadOnlyDictionary<string, string> Data);

/// <summary>Outcome of one send. Tamat = the token is no longer valid and should be removed.</summary>
public enum KeputusanPush { Berjaya, Gagal, Tamat }

public interface IPosPush
{
    Task<KeputusanPush> HantarAsync(MesejPush mesej, CancellationToken ct);
}

/// <summary>FCM HTTP v1 with a service account (OAuth2 JWT bearer grant signed with its RS256 key).</summary>
public sealed class PosPushFcm(HttpClient http, TetapanPush tetapan, ILogger<PosPushFcm> log) : IPosPush
{
    private string? _akses;
    private DateTimeOffset _aksesTamat;
    private readonly SemaphoreSlim _kunci = new(1, 1);

    public async Task<KeputusanPush> HantarAsync(MesejPush m, CancellationToken ct)
    {
        var mesej = new JsonObject
        {
            ["notification"] = new JsonObject { ["title"] = m.Tajuk, ["body"] = m.Isi },
            ["data"] = new JsonObject(m.Data.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)JsonValue.Create(kv.Value)))),
            ["android"] = new JsonObject { ["priority"] = "high" },
        };
        if (m.Token is not null) mesej["token"] = m.Token;
        else mesej["topic"] = m.Topik;
        using var req = new HttpRequestMessage(HttpMethod.Post, $"https://fcm.googleapis.com/v1/projects/{tetapan.ProjekId}/messages:send")
        {
            Content = new StringContent(new JsonObject { ["message"] = mesej }.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await AksesAsync(ct));
        using var res = await http.SendAsync(req, ct);
        if (res.IsSuccessStatusCode) return KeputusanPush.Berjaya;
        var badan = await res.Content.ReadAsStringAsync(ct);
        if (res.StatusCode == HttpStatusCode.NotFound || badan.Contains("UNREGISTERED", StringComparison.Ordinal)) return KeputusanPush.Tamat;
        log.LogWarning("FCM {Status}: {Badan}", (int)res.StatusCode, badan.Length > 300 ? badan[..300] : badan);
        return KeputusanPush.Gagal;
    }

    private async Task<string> AksesAsync(CancellationToken ct)
    {
        await _kunci.WaitAsync(ct);
        try
        {
            if (_akses is not null && _aksesTamat > DateTimeOffset.UtcNow.AddMinutes(5)) return _akses;
            var json = tetapan.AkaunPerkhidmatan!.TrimStart().StartsWith('{') ? tetapan.AkaunPerkhidmatan : await File.ReadAllTextAsync(tetapan.AkaunPerkhidmatan!, ct);
            using var akaun = JsonDocument.Parse(json);
            var emel = akaun.RootElement.GetProperty("client_email").GetString()!;
            var uriToken = akaun.RootElement.TryGetProperty("token_uri", out var u) ? u.GetString()! : "https://oauth2.googleapis.com/token";
            using var rsa = RSA.Create();
            rsa.ImportFromPem(akaun.RootElement.GetProperty("private_key").GetString());
            var kini = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            static string B64(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var kepala = B64(JsonSerializer.SerializeToUtf8Bytes(new { alg = "RS256", typ = "JWT" }));
            var tuntutan = B64(JsonSerializer.SerializeToUtf8Bytes(new
            {
                iss = emel,
                scope = "https://www.googleapis.com/auth/firebase.messaging",
                aud = uriToken,
                iat = kini,
                exp = kini + 3600,
            }));
            var tandatangan = B64(rsa.SignData(Encoding.ASCII.GetBytes($"{kepala}.{tuntutan}"), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));
            using var res = await http.PostAsync(uriToken, new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "urn:ietf:params:oauth:grant-type:jwt-bearer",
                ["assertion"] = $"{kepala}.{tuntutan}.{tandatangan}",
            }), ct);
            res.EnsureSuccessStatusCode();
            using var d = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            _akses = d.RootElement.GetProperty("access_token").GetString();
            _aksesTamat = DateTimeOffset.UtcNow.AddSeconds(d.RootElement.GetProperty("expires_in").GetInt32());
            return _akses!;
        }
        finally
        {
            _kunci.Release();
        }
    }
}

public sealed record HasilPush(int Notifikasi, int Dihantar, int Gagal, int TokenDibuang);

/// <summary>
/// Hands new notifications to the push service. Driver notifications follow the same visibility rule as the app
/// inbox (about the driver, or a broadcast to all drivers or their company). New public announcements go to the
/// public app's topic. Only items from the last hour are sent, so switching push on never sends a backlog.
/// </summary>
public sealed class PenghantarPush(NpgsqlDataSource db, IPosPush pos, ILogger<PenghantarPush> log)
{
    private sealed class Calon
    {
        public long Id { get; init; }
        public string Jenis { get; init; } = "";
        public string Tajuk { get; init; } = "";
        public string Isi { get; init; } = "";
        public string Tahap { get; init; } = "";
        public string? SyarikatId { get; init; }
        public Guid? PemanduId { get; init; }
    }

    private sealed class Peranti
    {
        public long Id { get; init; }
        public string Token { get; init; } = "";
    }

    public async Task<HasilPush> JalankanAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var t = await ParameterSistem.BacaTetapanAsync(conn, ct);
        if (t.Integer(KunciPush.Aktif, 1) != 1) return new HasilPush(0, 0, 0, 0);
        if (!await conn.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT pg_try_advisory_lock(hashtext('pmhs-push'))", cancellationToken: ct)))
            return new HasilPush(0, 0, 0, 0);
        try
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "DELETE FROM notifikasi.peranti WHERE dilihat_pada < now() - make_interval(days => @h)",
                new { h = t.Integer(KunciPush.PerantiTamatHari, 60) }, cancellationToken: ct));
            var butiran = t.Integer(KunciPush.Butiran, 0) == 1;
            int n = 0, hantar = 0, gagal = 0, buang = 0;

            var calon = (await conn.QueryAsync<Calon>(new CommandDefinition("""
                SELECT n.id AS Id, n.jenis AS Jenis, n.tajuk AS Tajuk, n.isi AS Isi, n.tahap AS Tahap, n.syarikat_id AS SyarikatId, n.pemandu_id AS PemanduId
                FROM notifikasi.notifikasi n
                WHERE 'pemandu' = ANY (n.peranan) AND n.dicipta_pada > now() - interval '1 hour'
                  AND NOT EXISTS (SELECT 1 FROM notifikasi.push_proses p WHERE p.sumber = 'notifikasi' AND p.sumber_id = n.id)
                ORDER BY n.id LIMIT 200
                """, cancellationToken: ct))).ToList();
            foreach (var c in calon)
            {
                var peranti = (await conn.QueryAsync<Peranti>(new CommandDefinition("""
                    SELECT r.id AS Id, r.token AS Token
                    FROM notifikasi.peranti r JOIN pemandu.pemandu d ON d.id = r.pemandu_id
                    WHERE ((@pemandu::uuid IS NOT NULL AND r.pemandu_id = @pemandu)
                       OR (@pemandu::uuid IS NULL AND (@syarikat::text IS NULL OR d.syarikat_id = @syarikat)))
                      AND NOT notifikasi.disenyapkan(r.pengguna, @jenis, @tahap, 'APLIKASI')
                    """, new { pemandu = c.PemanduId, syarikat = c.SyarikatId, jenis = c.Jenis, tahap = c.Tahap }, cancellationToken: ct))).ToList();
                var data = new Dictionary<string, string> { ["jenis"] = "notifikasi", ["id"] = c.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) };
                var (tajuk, isi) = butiran ? (c.Tajuk, c.Isi) : ("PMHS APAD", "Anda ada notifikasi baharu. Buka aplikasi untuk membaca.");
                int ok = 0, salah = 0;
                foreach (var p in peranti)
                {
                    var k = await HantarSelamatAsync(new MesejPush(p.Token, null, tajuk, isi, data), ct);
                    if (k == KeputusanPush.Berjaya) ok++;
                    else if (k == KeputusanPush.Tamat)
                    {
                        buang += await conn.ExecuteAsync(new CommandDefinition("DELETE FROM notifikasi.peranti WHERE id = @id", new { p.Id }, cancellationToken: ct));
                    }
                    else salah++;
                }
                await RekodAsync(conn, "notifikasi", c.Id, ok, salah, ct);
                n++;
                hantar += ok;
                gagal += salah;
                MetrikPmhs.Push("pemandu", ok, salah);
            }

            var pengumuman = (await conn.QueryAsync<(int Id, string Tajuk, string Isi)>(new CommandDefinition("""
                SELECT p.id, p.tajuk, p.isi FROM tadbir.pengumuman p
                WHERE p.aktif AND p.mula <= now() AND p.mula > now() - interval '1 hour' AND (p.tamat IS NULL OR p.tamat > now())
                  AND NOT EXISTS (SELECT 1 FROM notifikasi.push_proses x WHERE x.sumber = 'pengumuman' AND x.sumber_id = p.id)
                ORDER BY p.id
                """, cancellationToken: ct))).ToList();
            foreach (var p in pengumuman)
            {
                var isi = p.Isi.Length > 180 ? p.Isi[..177] + "..." : p.Isi;
                var k = await HantarSelamatAsync(new MesejPush(null, KunciPush.TopikAwam, p.Tajuk, isi,
                    new Dictionary<string, string> { ["jenis"] = "pengumuman", ["id"] = p.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) }), ct);
                var ok = k == KeputusanPush.Berjaya ? 1 : 0;
                await RekodAsync(conn, "pengumuman", p.Id, ok, 1 - ok, ct);
                n++;
                hantar += ok;
                gagal += 1 - ok;
                MetrikPmhs.Push("awam", ok, 1 - ok);
            }
            return new HasilPush(n, hantar, gagal, buang);
        }
        finally
        {
            await conn.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_unlock(hashtext('pmhs-push'))", cancellationToken: CancellationToken.None));
        }
    }

    private async Task<KeputusanPush> HantarSelamatAsync(MesejPush m, CancellationToken ct)
    {
        try
        {
            return await pos.HantarAsync(m, ct);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or CryptographicException or IOException
                                      && !ct.IsCancellationRequested)
        {
            log.LogWarning(e, "Notifikasi tolak gagal dihantar");
            return KeputusanPush.Gagal;
        }
    }

    private static Task RekodAsync(NpgsqlConnection conn, string sumber, long id, int ok, int gagal, CancellationToken ct) =>
        conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO notifikasi.push_proses (sumber, sumber_id, bil_peranti, bil_gagal) VALUES (@sumber, @id, @ok, @gagal)
            ON CONFLICT DO NOTHING
            """, new { sumber, id, ok, gagal }, cancellationToken: ct));
}

public sealed class PerkhidmatanPush(IServiceScopeFactory skop, TetapanPush tetapan, NpgsqlDataSource db, PencatatKerja kerja, ILogger<PerkhidmatanPush> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!tetapan.Dikonfigurasi)
        {
            log.LogInformation("Notifikasi tolak tidak aktif: Push:Fcm:ProjekId / AkaunPerkhidmatan tidak ditetapkan.");
            return;
        }
        while (!stoppingToken.IsCancellationRequested)
        {
            var saat = 30;
            await kerja.JalankanAsync("PUSH_NOTIFIKASI", async ct =>
            {
                using var s = skop.CreateScope();
                var h = await s.ServiceProvider.GetRequiredService<PenghantarPush>().JalankanAsync(ct);
                if (h.Dihantar + h.Gagal > 0) log.LogInformation("Notifikasi tolak: {Hantar} dihantar, {Gagal} gagal", h.Dihantar, h.Gagal);
                await using var conn = await db.OpenConnectionAsync(ct);
                saat = (await ParameterSistem.BacaTetapanAsync(conn, ct)).Integer(KunciPush.SelangSaat, 30);
            }, stoppingToken);
            await Task.Delay(TimeSpan.FromSeconds(Math.Max(10, saat)), stoppingToken);
        }
    }
}

public sealed record PerantiMasuk(string Token, string Platform);

/// <summary>Driver app registers its push token after sign-in (and on every start, which keeps it fresh).</summary>
public static class PerantiEndpoints
{
    public static IEndpointRouteBuilder MapPeranti(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/aplikasi-pemandu/peranti").WithTags("Aplikasi pemandu").RequireAuthorization(p => p.RequireRole(Peranan.Pemandu));
        g.MapPost("", Daftar);
        g.MapPost("/buang", Buang);
        return app;
    }

    private static async Task<IResult> Daftar(PerantiMasuk p, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        if ((p.Token?.Length ?? 0) is < 20 or > 4096 || p.Platform is not ("android" or "ios"))
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["token"] = ["Token atau platform tidak sah."] });
        await using var conn = await db.OpenConnectionAsync(ct);
        if (await AplikasiPemanduEndpoints.PemanduAsync(conn, user, ct) is not { } d) return TypedResults.Forbid();
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO notifikasi.peranti (token, pengguna, pemandu_id, platform) VALUES (@Token, @sub, @pemandu, @Platform)
            ON CONFLICT (token) DO UPDATE SET pengguna = EXCLUDED.pengguna, pemandu_id = EXCLUDED.pemandu_id,
                platform = EXCLUDED.platform, dilihat_pada = now()
            """, new { p.Token, sub = user.FindFirstValue("sub") ?? "", pemandu = d.Id, p.Platform }, cancellationToken: ct));
        return TypedResults.NoContent();
    }

    /// <summary>On sign-out: the phone stops receiving this driver's notifications.</summary>
    private static async Task<IResult> Buang(PerantiMasuk p, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await conn.ExecuteAsync(new CommandDefinition("DELETE FROM notifikasi.peranti WHERE token = @Token AND pengguna = @sub",
            new { p.Token, sub = user.FindFirstValue("sub") ?? "" }, cancellationToken: ct));
        return TypedResults.NoContent();
    }
}
