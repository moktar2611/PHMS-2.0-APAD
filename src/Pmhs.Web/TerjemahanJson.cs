using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pmhs.Web;

/// <summary>
/// English for the API answers the portal passes straight to the browser scripts (live map, notification bell, replay).
/// Only texts meant for reading are looked up, by property name; codes, numbers and ids pass through unchanged. In BM the
/// answer is not parsed at all.
/// </summary>
public static class TerjemahanJson
{
    private static readonly HashSet<string> Medan = new(StringComparer.Ordinal)
        { "nama", "namaJenis", "namaMod", "modul", "tajuk", "isi", "mesej", "title", "detail" };

    /// <summary>Whether a JSON property holds text meant for reading.</summary>
    public static bool MedanTeks(string nama) => Medan.Contains(nama);

    public static string Kini(string json)
    {
        if (!Bahasa.KiniInggeris || string.IsNullOrWhiteSpace(json)) return json;
        try
        {
            var akar = JsonNode.Parse(json);
            Tukar(akar, semua: false);
            return akar?.ToJsonString() ?? json;
        }
        catch (JsonException)
        {
            return json;
        }
    }

    /// <summary>One line of a Server-Sent Events stream; only <c>data:</c> lines hold JSON.</summary>
    public static string BarisStrim(string baris) =>
        baris.StartsWith("data: ", StringComparison.Ordinal) ? "data: " + Kini(baris[6..]) : baris;

    private static void Tukar(JsonNode? nod, bool semua)
    {
        switch (nod)
        {
            case JsonObject o:
                foreach (var (kunci, nilai) in o.ToList())
                {
                    if (Teks(nilai) is { } t)
                    {
                        if ((semua || Medan.Contains(kunci)) && Bahasa.KiniD(t) is var en && en != t) o[kunci] = en;
                    }
                    else
                    {
                        Tukar(nilai, semua || kunci == "errors"); // validation problems: { "errors": { "medan": ["..."] } }
                    }
                }
                break;
            case JsonArray a:
                for (var i = 0; i < a.Count; i++)
                {
                    if (Teks(a[i]) is { } t)
                    {
                        if (semua && Bahasa.KiniD(t) is var en && en != t) a[i] = en;
                    }
                    else
                    {
                        Tukar(a[i], semua);
                    }
                }
                break;
        }
    }

    private static string? Teks(JsonNode? nod) => nod is JsonValue v && v.TryGetValue<string>(out var t) ? t : null;
}
