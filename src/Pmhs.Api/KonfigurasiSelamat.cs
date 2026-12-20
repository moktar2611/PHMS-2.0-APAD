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

    /// <summary>
    /// Trusted reverse proxies for X-Forwarded-For/Proto: ProksiTerbalik:AlamatDipercayai (IP addresses) and
    /// ProksiTerbalik:RangkaianDipercayai (CIDR, e.g. the Kubernetes pod network "10.42.0.0/16").
    /// </summary>
    public static void ProksiDipercayai(Microsoft.AspNetCore.Builder.ForwardedHeadersOptions o, IConfiguration config)
    {
        o.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto;
        o.ForwardLimit = config.GetValue("ProksiTerbalik:HadLompatan", 1);
        foreach (var ip in config.GetSection("ProksiTerbalik:AlamatDipercayai").Get<string[]>() ?? [])
        {
            o.KnownProxies.Add(System.Net.IPAddress.Parse(ip));
        }
        foreach (var cidr in config.GetSection("ProksiTerbalik:RangkaianDipercayai").Get<string[]>() ?? [])
        {
            o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(cidr));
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
        if ((config["Kripto:KunciKp"]?.Length ?? 0) < 32)
            yield return "Kripto:KunciKp mesti ditetapkan (sekurang-kurangnya 32 aksara rawak) untuk penyulitan no. KP pemandu.";
        if (string.IsNullOrEmpty(config["Captcha:Kunci"]))
            yield return "Captcha:Kunci mesti ditetapkan (sama untuk semua pod API), atau cabaran anti-robot gagal antara pod.";
        if (!string.IsNullOrEmpty(config["Emel:Hos"]) && string.Equals(config["Emel:Tls"], "Tiada", StringComparison.OrdinalIgnoreCase))
            yield return "Emel:Tls tidak boleh Tiada (gunakan StartTls atau Ssl).";
    }
}
