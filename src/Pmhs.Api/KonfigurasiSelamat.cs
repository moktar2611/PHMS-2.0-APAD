namespace Pmhs.Api;

/// <summary>
/// Refuses to start outside Development with the repository's dev-only values (secrets, plain-HTTP Keycloak, anonymous MQTT).
/// Production values come from OpenBao / environment variables on MyGovCloud. Set Keselamatan:BenarkanNilaiDev=true only for a
/// throwaway demo server.
/// </summary>
public static class KonfigurasiSelamat
{
    public static void Semak(IConfiguration config, IHostEnvironment env)
    {
        if (env.IsDevelopment() || config.GetValue("Keselamatan:BenarkanNilaiDev", false)) return;
        var masalah = Masalah(config).ToList();
        if (masalah.Count > 0)
        {
            throw new InvalidOperationException("Konfigurasi tidak selamat untuk persekitaran " + env.EnvironmentName + ":\n - "
                + string.Join("\n - ", masalah));
        }
    }

    public static IEnumerable<string> Masalah(IConfiguration config)
    {
        foreach (var (kunci, nilai) in config.AsEnumerable())
        {
            if (nilai is not null && (nilai.Contains("dev-secret", StringComparison.OrdinalIgnoreCase)
                || nilai.Contains("dev-only", StringComparison.OrdinalIgnoreCase)))
            {
                yield return $"{kunci} masih nilai pembangunan.";
            }
        }
        if (!config.GetValue("Keycloak:RequireHttpsMetadata", true)) yield return "Keycloak:RequireHttpsMetadata mesti true.";
        if (config["Keycloak:Authority"] is { } a && a.StartsWith("http://", StringComparison.OrdinalIgnoreCase))
            yield return "Keycloak:Authority mesti https.";
        if (!string.IsNullOrEmpty(config["Mqtt:Hos"]))
        {
            if (!config.GetValue("Mqtt:Tls", false)) yield return "Mqtt:Tls mesti true.";
            if (string.IsNullOrEmpty(config["Mqtt:NamaPengguna"])) yield return "Mqtt:NamaPengguna/KataLaluan mesti ditetapkan (broker tanpa nama dilarang).";
        }
        if (!string.IsNullOrEmpty(config["Emel:Hos"]) && string.Equals(config["Emel:Tls"], "Tiada", StringComparison.OrdinalIgnoreCase))
            yield return "Emel:Tls tidak boleh Tiada (gunakan StartTls atau Ssl).";
    }
}
