using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Pmhs.Api.Tests;

/// <summary>Solves the public forms' proof-of-work challenge the way the portal script and the app do.</summary>
public static class BuktiUjian
{
    public static async Task<string?> DapatkanAsync(HttpClient awam)
    {
        var c = await awam.GetFromJsonAsync<JsonElement>("/api/awam/cabaran");
        if (!c.GetProperty("aktif").GetBoolean()) return null;
        var garam = c.GetProperty("salt").GetString()!;
        var cabaran = c.GetProperty("challenge").GetString()!;
        var maks = c.GetProperty("maxnumber").GetInt32();
        for (var n = 0; n <= maks; n++)
        {
            if (Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(garam + n))) != cabaran) continue;
            var json = JsonSerializer.Serialize(new
            {
                algorithm = "SHA-256",
                challenge = cabaran,
                number = n,
                salt = garam,
                signature = c.GetProperty("signature").GetString(),
            });
            return Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
        }
        throw new InvalidOperationException("Cabaran tidak dapat diselesaikan.");
    }
}
