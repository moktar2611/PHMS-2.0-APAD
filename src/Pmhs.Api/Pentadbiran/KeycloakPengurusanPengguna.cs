using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Pmhs.Api.Auth;

namespace Pmhs.Api.Pentadbiran;

public sealed class KeycloakPentadbiranOptions
{
    /// <summary>Realm URL, e.g. http://localhost:8080/realms/pmhs (same as Keycloak:Authority).</summary>
    public string Authority { get; set; } = "";
    public string AdminClientId { get; set; } = "";
    public string AdminClientSecret { get; set; } = "";

    /// <summary>http://host/realms/pmhs becomes http://host/admin/realms/pmhs/.</summary>
    public Uri AdminBase()
    {
        var a = Authority.TrimEnd('/');
        var i = a.LastIndexOf("/realms/", StringComparison.Ordinal);
        if (i < 0) throw new InvalidOperationException("Keycloak:Authority must end with /realms/<realm>.");
        return new Uri(a[..i] + "/admin" + a[i..] + "/");
    }
}

/// <summary>
/// Keycloak Admin REST API client. Authenticates as the pmhs-api-pentadbiran service account, which holds
/// only the realm-management roles it needs (view/query/manage-users, view-events, view-realm).
/// </summary>
public sealed class KeycloakPengurusanPengguna(
    HttpClient http, KeycloakPentadbiranOptions options, TokenPentadbirKeycloak token, ILogger<KeycloakPengurusanPengguna> log)
    : IPengurusanPengguna
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private Uri Admin(string path) => new(options.AdminBase(), path);

    private async Task<HttpResponseMessage> HantarAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, Admin(path));
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", await token.DapatkanAsync(http, ct));
        if (body is not null) req.Content = JsonContent.Create(body, options: Json);
        var res = await http.SendAsync(req, ct);
        if (res.StatusCode == HttpStatusCode.NotFound) throw new PenggunaTidakDijumpaiException();
        if (res.StatusCode == HttpStatusCode.Conflict) throw new PenggunaSudahWujudException();
        if (!res.IsSuccessStatusCode)
        {
            var text = await res.Content.ReadAsStringAsync(ct);
            log.LogWarning("Keycloak {Method} {Path} returned {Status}: {Body}", method, path, (int)res.StatusCode, text);
            throw new HttpRequestException($"Keycloak {method} {path} returned {(int)res.StatusCode}", null, res.StatusCode);
        }
        return res;
    }

    private async Task<T> GetAsync<T>(string path, CancellationToken ct)
    {
        using var res = await HantarAsync(HttpMethod.Get, path, null, ct);
        return (await res.Content.ReadFromJsonAsync<T>(Json, ct))!;
    }

    private async Task KirimAsync(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var _ = await HantarAsync(method, path, body, ct);
    }

    public async Task<IReadOnlyList<Pengguna>> SenaraiAsync(string? carian, int mula, int had, CancellationToken ct)
    {
        var q = $"users?first={mula}&max={had}&briefRepresentation=false";
        if (!string.IsNullOrWhiteSpace(carian)) q += "&search=" + Uri.EscapeDataString(carian.Trim());
        var users = await GetAsync<List<JsonObject>>(q, ct);
        users.RemoveAll(u => ((string?)u["username"])?.StartsWith("service-account-", StringComparison.Ordinal) == true);

        // The list endpoint does not return realm roles; fetch them per user (a page is at most 50).
        var peranan = await Task.WhenAll(users.Select(u => PerananAsync((string)u["id"]!, ct)));
        return users.Select((u, i) => KePengguna(u, peranan[i])).ToList();
    }

    public async Task<IReadOnlyList<Pengguna>> PenggunaPerananAsync(string peranan, CancellationToken ct)
    {
        var hasil = new List<Pengguna>();
        const int halaman = 200;
        for (var mula = 0; ; mula += halaman)
        {
            var users = await GetAsync<List<JsonObject>>(
                $"roles/{Uri.EscapeDataString(peranan)}/users?first={mula}&max={halaman}&briefRepresentation=false", ct);
            hasil.AddRange(users
                .Where(u => ((string?)u["username"])?.StartsWith("service-account-", StringComparison.Ordinal) != true)
                .Select(u => KePengguna(u, [peranan])));
            if (users.Count < halaman || hasil.Count >= 10_000) return hasil;
        }
    }

    public async Task<Pengguna?> DapatkanAsync(string id, CancellationToken ct)
    {
        try
        {
            var u = await GetAsync<JsonObject>($"users/{Uri.EscapeDataString(id)}", ct);
            return KePengguna(u, await PerananAsync(id, ct));
        }
        catch (PenggunaTidakDijumpaiException)
        {
            return null;
        }
    }

    public async Task<string> CiptaAsync(PenggunaMasuk p, string kataLaluanSementara, CancellationToken ct)
    {
        var body = new Dictionary<string, object?>
        {
            ["username"] = p.NamaPengguna,
            ["email"] = p.Emel,
            ["emailVerified"] = true,
            ["firstName"] = p.NamaPertama,
            ["lastName"] = p.NamaAkhir,
            ["enabled"] = p.Aktif,
            ["attributes"] = p.SyarikatId is null ? new Dictionary<string, string[]>() : new() { [PenggunaSemasa.SyarikatIdClaim] = [p.SyarikatId] },
            ["requiredActions"] = new[] { "CONFIGURE_TOTP", "UPDATE_PASSWORD" },
            ["credentials"] = new[] { new { type = "password", value = kataLaluanSementara, temporary = true } },
        };
        using var res = await HantarAsync(HttpMethod.Post, "users", body, ct);
        var id = res.Headers.Location?.Segments[^1]
            ?? throw new InvalidOperationException("Keycloak did not return the new user's location.");
        await TetapkanPerananAsync(id, p.Peranan, ct);
        return id;
    }

    public async Task KemasKiniAsync(string id, PenggunaMasuk p, CancellationToken ct)
    {
        var path = $"users/{Uri.EscapeDataString(id)}";
        var u = await GetAsync<JsonObject>(path, ct);
        u["email"] = p.Emel;
        u["firstName"] = p.NamaPertama;
        u["lastName"] = p.NamaAkhir;
        u["enabled"] = p.Aktif;
        var attrs = u["attributes"] as JsonObject ?? [];
        attrs.Remove(PenggunaSemasa.SyarikatIdClaim);
        if (p.SyarikatId is not null) attrs[PenggunaSemasa.SyarikatIdClaim] = new JsonArray(p.SyarikatId);
        u["attributes"] = attrs;
        await KirimAsync(HttpMethod.Put, path, u, ct);
        await TetapkanPerananAsync(id, p.Peranan, ct);
        if (!p.Aktif) await KirimAsync(HttpMethod.Post, path + "/logout", null, ct);
    }

    public async Task SetSemulaKataLaluanAsync(string id, string kataLaluanSementara, CancellationToken ct)
    {
        var path = $"users/{Uri.EscapeDataString(id)}";
        await KirimAsync(HttpMethod.Put, path + "/reset-password",
            new { type = "password", value = kataLaluanSementara, temporary = true }, ct);
        await KirimAsync(HttpMethod.Post, path + "/logout", null, ct);
    }

    public async Task SetSemula2FaAsync(string id, CancellationToken ct)
    {
        var path = $"users/{Uri.EscapeDataString(id)}";
        var creds = await GetAsync<List<JsonObject>>(path + "/credentials", ct);
        foreach (var c in creds.Where(c => (string?)c["type"] == "otp"))
        {
            await KirimAsync(HttpMethod.Delete, $"{path}/credentials/{Uri.EscapeDataString((string)c["id"]!)}", null, ct);
        }

        var u = await GetAsync<JsonObject>(path, ct);
        var tindakan = (u["requiredActions"] as JsonArray)?.Select(x => (string?)x).OfType<string>().ToList() ?? [];
        if (!tindakan.Contains("CONFIGURE_TOTP"))
        {
            tindakan.Add("CONFIGURE_TOTP");
            await KirimAsync(HttpMethod.Put, path, new { requiredActions = tindakan }, ct);
        }
        await KirimAsync(HttpMethod.Post, path + "/logout", null, ct);
    }

    public async Task<IReadOnlyList<PeristiwaLogMasuk>> PeristiwaLogMasukAsync(int mula, int had, CancellationToken ct)
    {
        var jenis = string.Join('&', new[] { "LOGIN", "LOGIN_ERROR", "LOGOUT", "UPDATE_TOTP", "REMOVE_TOTP", "UPDATE_PASSWORD", "CODE_TO_TOKEN_ERROR" }
            .Select(t => "type=" + t));
        var events = await GetAsync<List<JsonObject>>($"events?{jenis}&first={mula}&max={had}", ct);
        return events.Select(e => new PeristiwaLogMasuk(
            DateTimeOffset.FromUnixTimeMilliseconds((long?)e["time"] ?? 0),
            (string?)e["type"] ?? "?",
            (string?)e["userId"],
            (string?)e["details"]?["username"],
            (string?)e["ipAddress"],
            (string?)e["clientId"],
            (string?)e["error"])).ToList();
    }

    public async Task<bool> SediaAsync(CancellationToken ct)
    {
        try
        {
            await GetAsync<List<JsonObject>>("users?max=1&briefRepresentation=true", ct);
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            log.LogWarning(e, "Keycloak admin API not ready");
            return false;
        }
    }

    private async Task<IReadOnlyList<string>> PerananAsync(string id, CancellationToken ct)
    {
        var roles = await GetAsync<List<JsonObject>>($"users/{Uri.EscapeDataString(id)}/role-mappings/realm", ct);
        return roles.Select(r => (string)r["name"]!).Where(Peranan.BolehDiurusPentadbir.Contains).Order(StringComparer.Ordinal).ToList();
    }

    /// <summary>Makes the user's PMHS roles equal to <paramref name="peranan"/>; other realm roles are untouched.</summary>
    private async Task TetapkanPerananAsync(string id, IReadOnlyCollection<string> peranan, CancellationToken ct)
    {
        var path = $"users/{Uri.EscapeDataString(id)}/role-mappings/realm";
        var semasa = (await GetAsync<List<JsonObject>>(path, ct)).Select(r => (string)r["name"]!).ToHashSet(StringComparer.Ordinal);
        var tambah = peranan.Where(r => !semasa.Contains(r)).ToList();
        var buang = semasa.Where(r => Peranan.BolehDiurusPentadbir.Contains(r) && !peranan.Contains(r)).ToList();

        if (tambah.Count > 0) await KirimAsync(HttpMethod.Post, path, await RepresentasiPerananAsync(tambah, ct), ct);
        if (buang.Count > 0) await KirimAsync(HttpMethod.Delete, path, await RepresentasiPerananAsync(buang, ct), ct);
    }

    private async Task<List<JsonObject>> RepresentasiPerananAsync(IEnumerable<string> names, CancellationToken ct)
    {
        var list = new List<JsonObject>();
        foreach (var n in names)
        {
            var r = await GetAsync<JsonObject>($"roles/{Uri.EscapeDataString(n)}", ct);
            list.Add(new JsonObject { ["id"] = (string?)r["id"], ["name"] = (string?)r["name"] });
        }
        return list;
    }

    private static Pengguna KePengguna(JsonObject u, IReadOnlyList<string> peranan)
    {
        var attrs = u["attributes"] as JsonObject;
        var syarikat = (attrs?[PenggunaSemasa.SyarikatIdClaim] as JsonArray)?.FirstOrDefault()?.GetValue<string>();
        var dicipta = (long?)u["createdTimestamp"];
        return new Pengguna(
            (string)u["id"]!,
            (string)u["username"]!,
            (string?)u["firstName"],
            (string?)u["lastName"],
            (string?)u["email"],
            (bool?)u["enabled"] ?? false,
            syarikat,
            peranan,
            (bool?)u["totp"] ?? false,
            (u["requiredActions"] as JsonArray)?.Select(x => (string?)x).OfType<string>().ToList() ?? [],
            dicipta is null ? null : DateTimeOffset.FromUnixTimeMilliseconds(dicipta.Value));
    }
}

/// <summary>Caches the service account's access token across requests (the typed HttpClient is transient).</summary>
public sealed class TokenPentadbirKeycloak(KeycloakPentadbiranOptions options)
{
    private readonly SemaphoreSlim _kunci = new(1, 1);
    private string? _token;
    private DateTimeOffset _tamat;

    public async Task<string> DapatkanAsync(HttpClient http, CancellationToken ct)
    {
        if (_token is not null && DateTimeOffset.UtcNow < _tamat) return _token;
        await _kunci.WaitAsync(ct);
        try
        {
            if (_token is not null && DateTimeOffset.UtcNow < _tamat) return _token;
            using var res = await http.PostAsync(options.Authority.TrimEnd('/') + "/protocol/openid-connect/token",
                new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "client_credentials",
                    ["client_id"] = options.AdminClientId,
                    ["client_secret"] = options.AdminClientSecret,
                }), ct);
            res.EnsureSuccessStatusCode();
            var body = await res.Content.ReadFromJsonAsync<JsonObject>(ct) ?? throw new InvalidOperationException("Empty token response.");
            _token = (string?)body["access_token"] ?? throw new InvalidOperationException("No access_token.");
            var umur = (int?)body["expires_in"] ?? 60;
            _tamat = DateTimeOffset.UtcNow.AddSeconds(Math.Max(5, umur - 30));
            return _token;
        }
        finally
        {
            _kunci.Release();
        }
    }
}
