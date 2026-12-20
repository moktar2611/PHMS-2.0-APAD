using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Dapper;
using Npgsql;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Sistem;

public static class KunciCaptcha
{
    public const string Aktif = "captcha.aktif";
    public const string NomborMaks = "captcha.nombor_maks";
    public const string SahMinit = "captcha.sah_minit";
}

/// <summary>A challenge as the browser or app receives it (ALTCHA-compatible field names).</summary>
public sealed record Cabaran(string Algorithm, string Challenge, int Maxnumber, string Salt, string Signature);

/// <summary>The solved challenge sent back, base64(JSON) in the form field "bukti" (ALTCHA "payload").</summary>
public sealed record BuktiDihantar(string? Algorithm, string? Challenge, long? Number, string? Salt, string? Signature);

/// <summary>
/// Self-hosted anti-robot check for public forms (complaints, ratings): proof of work, no third-party service, no
/// cookies, nothing about the citizen sent anywhere. Same scheme as ALTCHA (MIT): the server picks a random number n
/// up to captcha.nombor_maks and sends SHA-256(salt + n) with an HMAC signature; the browser or app tries numbers until
/// it finds n (about a second on a phone), and the server checks the answer, the signature, the expiry in the salt and
/// that the answer was not used before. It makes bulk spam expensive; the per-IP rate limit stays in front of it.
/// </summary>
public sealed class PengesahBukti
{
    private readonly byte[] _kunci;

    public PengesahBukti(IConfiguration config, ILogger<PengesahBukti> log)
    {
        var kunci = config["Captcha:Kunci"];
        if (string.IsNullOrEmpty(kunci))
        {
            // One process only: with several API pods a challenge from one pod would fail on another.
            log.LogWarning("Captcha:Kunci tidak ditetapkan; kunci rawak sementara digunakan untuk proses ini sahaja.");
            _kunci = RandomNumberGenerator.GetBytes(32);
        }
        else
        {
            _kunci = Encoding.UTF8.GetBytes(kunci);
        }
    }

    public Cabaran Cipta(int nomborMaks, int sahMinit, DateTimeOffset kini)
    {
        var tamat = kini.AddMinutes(sahMinit).ToUnixTimeSeconds();
        var garam = $"{Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(12))}?expires={tamat}";
        var nombor = RandomNumberGenerator.GetInt32(0, nomborMaks + 1);
        var cabaran = Sha256Hex(garam + nombor.ToString(CultureInfo.InvariantCulture));
        return new Cabaran("SHA-256", cabaran, nomborMaks, garam, Tandatangan(cabaran));
    }

    /// <summary>Checks a solved challenge without using it up. Null = valid, otherwise the reason (for logs).</summary>
    public string? Semak(string? bukti, DateTimeOffset kini) => Baca(bukti, kini, out _, out _);

    private string? Baca(string? bukti, DateTimeOffset kini, out string cabaran, out DateTimeOffset tamat)
    {
        cabaran = "";
        tamat = default;
        if (string.IsNullOrWhiteSpace(bukti) || bukti.Length > 2000) return "tiada";
        BuktiDihantar? b;
        try
        {
            b = JsonSerializer.Deserialize<BuktiDihantar>(Convert.FromBase64String(bukti.Trim()), JsonSerializerOptions.Web);
        }
        catch (Exception e) when (e is FormatException or JsonException)
        {
            return "format";
        }
        if (b is not { Algorithm: "SHA-256", Challenge: { } c, Number: { } n, Salt: { } s, Signature: { } sig }) return "format";
        if (!CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(Tandatangan(c)), Encoding.ASCII.GetBytes(sig))) return "tandatangan";
        if (Sha256Hex(s + n.ToString(CultureInfo.InvariantCulture)) != c) return "jawapan";
        var i = s.IndexOf("?expires=", StringComparison.Ordinal);
        if (i < 0 || !long.TryParse(s[(i + 9)..], NumberStyles.None, CultureInfo.InvariantCulture, out var t)) return "format";
        tamat = DateTimeOffset.FromUnixTimeSeconds(t);
        if (tamat < kini) return "tamat";
        cabaran = c;
        return null;
    }

    /// <summary>Validates and consumes the proof (each solved challenge works once). Null = accepted.</summary>
    public async Task<string?> GunakanAsync(NpgsqlConnection conn, string? bukti, CancellationToken ct)
    {
        if (Baca(bukti, DateTimeOffset.UtcNow, out var cabaran, out var tamat) is { } sebab) return sebab;
        var baru = await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO tadbir.cabaran_digunakan (cabaran, tamat) VALUES (@cabaran, @tamat) ON CONFLICT DO NOTHING
            """, new { cabaran, tamat }, cancellationToken: ct));
        return baru == 1 ? null : "digunakan";
    }

    /// <summary>Whether public forms need the proof (parameter captcha.aktif), and the challenge settings.</summary>
    public static async Task<(bool Aktif, int NomborMaks, int SahMinit)> TetapanAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var p = await ParameterSistem.BacaAsync(conn, ct);
        return (p.GetValueOrDefault(KunciCaptcha.Aktif, 1) == 1, Math.Max(1000, p.GetValueOrDefault(KunciCaptcha.NomborMaks, 50000)),
            Math.Max(1, p.GetValueOrDefault(KunciCaptcha.SahMinit, 10)));
    }

    /// <summary>The 400 response for a missing or bad proof.</summary>
    public static IResult Ditolak() => TypedResults.ValidationProblem(new Dictionary<string, string[]>
    {
        ["bukti"] = ["Pengesahan anti-robot gagal atau tamat tempoh. Sila cuba hantar semula."],
    });

    private string Tandatangan(string cabaran) => Convert.ToHexStringLower(HMACSHA256.HashData(_kunci, Encoding.UTF8.GetBytes(cabaran)));

    private static string Sha256Hex(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(s)));
}
