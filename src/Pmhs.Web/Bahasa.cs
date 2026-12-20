using System.Globalization;

namespace Pmhs.Web;

/// <summary>
/// Portal language (BM default, English optional). The choice is kept in the <c>pmhs_bahasa</c> cookie, set by
/// <c>GET /bahasa/{kod}</c>. Text is written in BM in the markup and looked up in <see cref="TerjemahanEn"/> when the
/// visitor chose English; text without a translation stays in BM, so a missing entry never breaks a page.
/// Scope: the shared layout and the public pages. Staff pages, database content (FAQ, announcements, offices) and
/// API messages stay in BM.
/// </summary>
public sealed class Bahasa(IHttpContextAccessor http)
{
    public const string NamaKuki = "pmhs_bahasa";

    private bool? _en;

    /// <summary>True when the visitor chose English.</summary>
    public bool Inggeris => _en ??= http.HttpContext?.Request.Cookies[NamaKuki] == "en";

    /// <summary>HTML lang attribute value.</summary>
    public string Kod => Inggeris ? "en" : "ms";

    /// <summary>Translates a BM text (falls back to the BM text).</summary>
    public string T(string ms) => Inggeris && TerjemahanEn.Teks.TryGetValue(ms, out var en) ? en : ms;

    /// <summary>Translates a BM format string, then fills it.</summary>
    public string F(string ms, params object?[] nilai) => string.Format(CultureInfo.InvariantCulture, T(ms), nilai);

    /// <summary>Today's date in Malaysia time, in the chosen language.</summary>
    public string TarikhHariIni() => Inggeris
        ? DateTimeOffset.UtcNow.ToOffset(Label.Myt).ToString("dddd, d MMMM yyyy", CultureInfo.InvariantCulture)
        : Label.TarikhPenuhHariIni();

    /// <summary>True when <paramref name="kod"/> is a supported language code.</summary>
    public static bool Sah(string? kod) => kod is "ms" or "en";
}
