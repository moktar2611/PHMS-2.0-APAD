using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Pmhs.Web;

/// <summary>
/// Portal language (BM default, English optional). The choice is kept in the <c>pmhs_bahasa</c> cookie, set by
/// <c>GET /bahasa/{kod}</c>. Text is written in BM in the markup and looked up in <see cref="TerjemahanEn"/> when the
/// user chose English; text without a translation stays in BM, so a missing entry never breaks a page.
/// <list type="bullet">
/// <item><see cref="T"/> and <see cref="F"/>: text written in the portal's own source.</item>
/// <item><see cref="D"/>: text that comes from the API or the database (system-written messages, names and descriptions
/// delivered with the system). Once an administrator rewords such a text it no longer matches and is shown as typed.</item>
/// </list>
/// Text people typed (announcements, remarks, company names) is never translated.
/// </summary>
public sealed class Bahasa(IHttpContextAccessor http)
{
    public const string NamaKuki = "pmhs_bahasa";

    // The language of the request being served, for static helpers (Label) that cannot have this service injected.
    private static readonly AsyncLocal<bool> InggerisSemasa = new();

    private bool? _en;

    /// <summary>True when the user chose English.</summary>
    public bool Inggeris => _en ??= PilihInggeris(http.HttpContext);

    /// <summary>HTML lang attribute value.</summary>
    public string Kod => Inggeris ? "en" : "ms";

    /// <summary>Translates a BM text (falls back to the BM text).</summary>
    public string T(string ms) => Teks(Inggeris, ms);

    /// <summary>Translates a BM format string, then fills it.</summary>
    public string F(string ms, params object?[] nilai) => string.Format(CultureInfo.InvariantCulture, T(ms), nilai);

    /// <summary>Translates a text that came from the API or the database, including messages with values filled in.</summary>
    [return: NotNullIfNotNull(nameof(ms))]
    public string? D(string? ms) => Inggeris ? TerjemahanMesej.Cari(ms) : ms;

    /// <summary>True when the current request is shown in English (static code; components use <see cref="Inggeris"/>).</summary>
    public static bool KiniInggeris => InggerisSemasa.Value;

    /// <summary><see cref="T"/> in the language of the current request, for static code.</summary>
    public static string Kini(string ms) => Teks(InggerisSemasa.Value, ms);

    /// <summary><see cref="F"/> in the language of the current request, for static code.</summary>
    public static string KiniF(string ms, params object?[] nilai) => string.Format(CultureInfo.InvariantCulture, Kini(ms), nilai);

    /// <summary><see cref="D"/> in the language of the current request, for static code.</summary>
    [return: NotNullIfNotNull(nameof(ms))]
    public static string? KiniD(string? ms) => InggerisSemasa.Value ? TerjemahanMesej.Cari(ms) : ms;

    /// <summary>
    /// A label from a code list. The same BM label can need another English word in one list, so an entry
    /// <c>"status_tuntutan_dana:Dihantar"</c> comes before the plain <c>"Dihantar"</c>.
    /// </summary>
    public static string KiniKod(string kategori, string nama) =>
        InggerisSemasa.Value && TerjemahanEn.Mesej.TryGetValue(kategori + ":" + nama, out var t) ? t : KiniD(nama);

    /// <summary>Today's date in Malaysia time, in the chosen language.</summary>
    public string TarikhHariIni() => Inggeris
        ? DateTimeOffset.UtcNow.ToOffset(Label.Myt).ToString("dddd, d MMMM yyyy", CultureInfo.InvariantCulture)
        : Label.TarikhPenuhHariIni();

    /// <summary>True when <paramref name="kod"/> is a supported language code.</summary>
    public static bool Sah(string? kod) => kod is "ms" or "en";

    /// <summary>Middleware step: remembers the request's language. Must run before the exception handler so /Error is covered too.</summary>
    public static void Tetapkan(HttpContext ctx) => InggerisSemasa.Value = PilihInggeris(ctx);

    private static bool PilihInggeris(HttpContext? ctx) => ctx?.Request.Cookies[NamaKuki] == "en";

    private static string Teks(bool en, string ms) => en && TerjemahanEn.Teks.TryGetValue(ms, out var t) ? t : ms;
}

/// <summary>
/// English for messages written by the API or seeded in the database. Keys may hold values: <c>"Zon {0} tidak wujud."</c>
/// matches "Zon KLCC tidak wujud." and puts "KLCC" into the English text. A value is itself looked up, so a label inside a
/// message is translated too.
/// </summary>
public static partial class TerjemahanMesej
{
    private sealed record Corak(string Awal, Regex Padan, string En);

    private static readonly Lazy<Corak[]> Senarai = new(() =>
        [.. TerjemahanEn.Mesej.Where(kv => Lubang().IsMatch(kv.Key))
            .OrderByDescending(kv => Lubang().Replace(kv.Key, "").Length) // the most specific pattern first
            .Select(kv => new Corak(kv.Key[..kv.Key.IndexOf('{', StringComparison.Ordinal)], Bina(kv.Key), kv.Value))]);

    [return: NotNullIfNotNull(nameof(ms))]
    public static string? Cari(string? ms) => Cari(ms, 0);

    [return: NotNullIfNotNull(nameof(ms))]
    private static string? Cari(string? ms, int aras)
    {
        if (string.IsNullOrWhiteSpace(ms)) return ms;
        if (TerjemahanEn.Mesej.TryGetValue(ms, out var t) || TerjemahanEn.Teks.TryGetValue(ms, out t)) return t;
        if (aras > 2 || ms.Length > 1000) return ms;
        foreach (var c in Senarai.Value)
        {
            if (!ms.StartsWith(c.Awal, StringComparison.Ordinal)) continue;
            Match m;
            try { m = c.Padan.Match(ms); }
            catch (RegexMatchTimeoutException) { continue; }
            if (!m.Success) continue;
            return Lubang().Replace(c.En, l => Cari(m.Groups["n" + l.Groups[1].Value].Value, aras + 1) ?? "");
        }
        return ms;
    }

    private static Regex Bina(string ms)
    {
        var sb = new StringBuilder("^");
        var i = 0;
        foreach (Match l in Lubang().Matches(ms))
        {
            sb.Append(Regex.Escape(ms[i..l.Index])).Append("(?<n").Append(l.Groups[1].Value).Append(">.*?)");
            i = l.Index + l.Length;
        }
        sb.Append(Regex.Escape(ms[i..])).Append('$');
        return new Regex(sb.ToString(), RegexOptions.CultureInvariant | RegexOptions.Singleline, TimeSpan.FromMilliseconds(50));
    }

    [GeneratedRegex(@"\{(\d{1,2})\}")]
    private static partial Regex Lubang();
}
