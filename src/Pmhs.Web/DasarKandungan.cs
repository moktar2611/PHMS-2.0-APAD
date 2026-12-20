namespace Pmhs.Web;

/// <summary>
/// Content-Security-Policy for the portal. Scripts only from the portal itself (no inline scripts or handlers: the
/// pages use data-* attributes handled by js/notifikasi.js); MapLibre workers from blob:; map tiles from the portal or
/// the configured tile host; forms may post to the portal and Keycloak (login/logout redirects). Inline style
/// attributes stay allowed (layout widths, map popups), which cannot run code.
/// Settings: <c>Keselamatan:CspLaporSahaja</c> = true sends it as Report-Only while a new deployment is checked;
/// <c>Keselamatan:CspSumberTambahan</c> adds origins to img-src/connect-src (e.g. an extra tile server).
/// </summary>
public static class DasarKandungan
{
    public static string Bina(IConfiguration config)
    {
        var luar = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var url in new[] { config["Peta:UrlJubin"] is { Length: > 0 } r ? r : "https://tile.openstreetmap.org/{z}/{x}/{y}.png", config["Peta:Jubin"] })
        {
            if (Asal(url) is { } a) luar.Add(a);
        }
        foreach (var s in (config["Keselamatan:CspSumberTambahan"] ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (Asal(s) is { } a) luar.Add(a);
        }
        var tambah = luar.Count == 0 ? "" : " " + string.Join(' ', luar);
        var keycloak = Asal(config["Keycloak:Authority"]) is { } k ? " " + k : "";
        return string.Join("; ",
            "default-src 'self'",
            "script-src 'self'",
            "style-src 'self' 'unsafe-inline'",
            $"img-src 'self' data: blob:{tambah}",
            $"connect-src 'self'{tambah}",
            "font-src 'self'",
            "worker-src 'self' blob:",
            "child-src blob:",
            "frame-src 'none'",
            "frame-ancestors 'none'",
            "object-src 'none'",
            "base-uri 'self'",
            $"form-action 'self'{keycloak}",
            "manifest-src 'self'");
    }

    /// <summary>"https://host[:port]" of an absolute http(s) URL (template placeholders allowed), else null.</summary>
    public static string? Asal(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return null;
        var bersih = url.Replace("{z}", "0", StringComparison.Ordinal).Replace("{x}", "0", StringComparison.Ordinal)
            .Replace("{y}", "0", StringComparison.Ordinal).Replace("{s}", "a", StringComparison.Ordinal);
        return Uri.TryCreate(bersih, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp)
            ? u.GetLeftPart(UriPartial.Authority)
            : null;
    }
}
