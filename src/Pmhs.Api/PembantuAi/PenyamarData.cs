using System.Text.RegularExpressions;

namespace Pmhs.Api.PembantuAi;

/// <summary>
/// Masks personal identifiers before text goes to the model (setting llm.samar_data_peribadi). The model runs on premise,
/// but prompts can end up in server logs and the model does not need them to summarise or classify, so they are removed
/// at the door (data minimisation, Akta 709).
/// </summary>
public static partial class PenyamarData
{
    // MyKad: YYMMDD-PB-###G with or without dashes or spaces.
    [GeneratedRegex(@"(?<!\d)\d{6}[-\s]?\d{2}[-\s]?\d{4}(?!\d)")]
    private static partial Regex NoKp();

    // E-mail addresses.
    [GeneratedRegex(@"[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}")]
    private static partial Regex Emel();

    // Malaysian mobile and fixed-line numbers: +6012-345 6789, 012-3456789, 03-8888 1234, 6019 1234567.
    [GeneratedRegex(@"(?<![\d+])(?:\+?6)?0\d{1,2}[-\s]?\d{3,4}[-\s]?\d{4}(?!\d)")]
    private static partial Regex Telefon();

    public static string Samar(string teks)
    {
        if (string.IsNullOrEmpty(teks)) return teks;
        teks = Emel().Replace(teks, "[E-MEL]");
        teks = NoKp().Replace(teks, "[NO-KP]");
        return Telefon().Replace(teks, "[TELEFON]");
    }
}
