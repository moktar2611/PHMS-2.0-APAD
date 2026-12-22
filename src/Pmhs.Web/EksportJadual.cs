using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;

namespace Pmhs.Web;

public sealed record HalamanLogEksport(int Halaman, bool AdaSeterusnya, IReadOnlyList<RekodEksport> Rekod);

public sealed record RekodEksport(long Id, DateTimeOffset Masa, string Pelaku, string Tajuk, string Sumber, string Format, int BilBaris, string? AlamatIp);

public sealed partial class PmhsApiClient
{
    public async Task<(HttpStatusCode Status, JsonDocument? Json)> JsonMentahAsync(string laluan, CancellationToken ct = default)
    {
        using var res = await http.GetAsync(laluan, ct);
        if (!res.IsSuccessStatusCode) return (res.StatusCode, null);
        await using var aliran = await res.Content.ReadAsStreamAsync(ct);
        return (res.StatusCode, await JsonDocument.ParseAsync(aliran, cancellationToken: ct));
    }

    public async Task<int> BarisMaksEksportAsync(CancellationToken ct = default)
    {
        try
        {
            var r = await http.GetFromJsonAsync<JsonElement>("api/eksport/tetapan", ct);
            return r.TryGetProperty("barisMaks", out var b) && b.TryGetInt32(out var n) ? n : 50000;
        }
        catch (HttpRequestException)
        {
            return 50000;
        }
    }

    public async Task LogEksportAsync(string tajuk, string sumber, string format, int bilBaris, CancellationToken ct = default)
    {
        using var res = await http.PostAsJsonAsync("api/eksport/log", new { tajuk, sumber, format, bilBaris }, ct);
        res.EnsureSuccessStatusCode();
    }

    public Task<HalamanLogEksport?> LogEksportSenaraiAsync(string? pelaku, int halaman, CancellationToken ct = default) =>
        http.GetFromJsonAsync<HalamanLogEksport>("api/pentadbiran/log-eksport" + Q(("pelaku", pelaku), ("halaman", halaman.ToString(CultureInfo.InvariantCulture))), ct);
}

/// <summary>
/// Shared report export for every list page (proposal: "API &amp; Pelaporan" in each module). The portal calls the same API
/// query the page shows, with the signed-in user's own token, so an export can never contain more than the user may see.
/// JSON rows become a CSV (UTF-8 with BOM, opens in Excel) or an .xlsx sheet. Paged APIs (a <c>halaman</c> parameter and an
/// <c>adaLagi</c> flag in the answer) are followed page by page up to eksport.baris_maks. Every export is written to the
/// export log through the API.
/// </summary>
public static class EksportJadual
{
    public sealed record Jadual(IReadOnlyList<string> Lajur, IReadOnlyList<IReadOnlyList<string?>> Baris, bool Terpotong);

    /// <summary>Only relative API paths: no scheme, host, traversal or fragment (the portal's HttpClient has a fixed base address).</summary>
    public static bool SumberSah(string? sumber) =>
        !string.IsNullOrWhiteSpace(sumber) && sumber.Length <= 500 && sumber.StartsWith("api/", StringComparison.Ordinal)
        && !sumber.Contains("..", StringComparison.Ordinal) && !sumber.Contains("://", StringComparison.Ordinal)
        && !sumber.Contains('#') && !sumber.Contains('\\')
        && !sumber.Contains(".csv", StringComparison.OrdinalIgnoreCase) && !sumber.Contains("/strim", StringComparison.Ordinal);

    public static async Task<(HttpStatusCode Status, Jadual? Jadual)> BacaAsync(PmhsApiClient api, string sumber, int barisMaks, CancellationToken ct)
    {
        var lajur = new List<string>();
        var indeks = new Dictionary<string, int>(StringComparer.Ordinal);
        var baris = new List<Dictionary<int, string?>>();
        var halaman = 1;
        var bersiri = false;
        while (true)
        {
            var laluan = bersiri ? TetapkanHalaman(sumber, halaman) : sumber;
            var (status, json) = await api.JsonMentahAsync(laluan, ct);
            if (json is null) return (status, null);
            using (json)
            {
                var (senarai, adaLagi) = CariSenarai(json.RootElement);
                foreach (var item in senarai)
                {
                    var b = new Dictionary<int, string?>();
                    Ratakan(item, "", b, lajur, indeks);
                    baris.Add(b);
                    if (baris.Count >= barisMaks) return (status, Bina(lajur, baris, terpotong: true));
                }
                if (adaLagi != true || halaman >= 1000) break;
                bersiri = true;
                halaman++;
            }
        }
        return (HttpStatusCode.OK, Bina(lajur, baris, terpotong: false));
    }

    private static Jadual Bina(List<string> lajur, List<Dictionary<int, string?>> baris, bool terpotong) =>
        new(lajur.Select(TajukLajur).ToList(),
            baris.Select(b => (IReadOnlyList<string?>)Enumerable.Range(0, lajur.Count).Select(i => b.GetValueOrDefault(i)).ToList()).ToList(),
            terpotong);

    private static string TetapkanHalaman(string sumber, int halaman)
    {
        var (laluan, q) = sumber.IndexOf('?') is var i and >= 0 ? (sumber[..i], sumber[(i + 1)..]) : (sumber, "");
        var bahagian = q.Split('&', StringSplitOptions.RemoveEmptyEntries).Where(p => !p.StartsWith("halaman=", StringComparison.Ordinal)).ToList();
        bahagian.Add("halaman=" + halaman.ToString(CultureInfo.InvariantCulture));
        return laluan + "?" + string.Join('&', bahagian);
    }

    /// <summary>The rows: the root array, or the first array of objects inside the root object (e.g. rekod, senarai, baris).</summary>
    private static (IEnumerable<JsonElement> Senarai, bool? AdaLagi) CariSenarai(JsonElement akar)
    {
        if (akar.ValueKind == JsonValueKind.Array) return (akar.EnumerateArray(), null);
        if (akar.ValueKind != JsonValueKind.Object) return ([], null);
        bool? adaLagi = null;
        foreach (var nama in (string[])["adaSeterusnya", "adaLagi"])
        {
            if (akar.TryGetProperty(nama, out var a) && a.ValueKind is JsonValueKind.True or JsonValueKind.False) adaLagi = a.GetBoolean();
        }
        foreach (var p in akar.EnumerateObject())
        {
            if (p.Value.ValueKind == JsonValueKind.Array && p.Value.EnumerateArray().Any(e => e.ValueKind == JsonValueKind.Object))
            {
                return (p.Value.EnumerateArray(), adaLagi);
            }
        }
        return ([akar], null); // a single record
    }

    private static void Ratakan(JsonElement e, string awalan, Dictionary<int, string?> b, List<string> lajur, Dictionary<string, int> indeks)
    {
        if (e.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in e.EnumerateObject())
            {
                // Geometry and other bulky blobs are not report columns.
                if (p.Name is "geoJson" or "geometri" or "laluanGeoJson" or "tandatangan") continue;
                var kunci = awalan.Length == 0 ? p.Name : $"{awalan}.{p.Name}";
                if (p.Value.ValueKind == JsonValueKind.Object && awalan.Length == 0) Ratakan(p.Value, kunci, b, lajur, indeks);
                else Letak(kunci, TerjemahanJson.MedanTeks(p.Name) ? Bahasa.KiniD(Nilai(p.Value)) : Nilai(p.Value), b, lajur, indeks);
            }
            return;
        }
        Letak(awalan.Length == 0 ? "nilai" : awalan, Nilai(e), b, lajur, indeks);
    }

    private static void Letak(string kunci, string? nilai, Dictionary<int, string?> b, List<string> lajur, Dictionary<string, int> indeks)
    {
        if (!indeks.TryGetValue(kunci, out var i))
        {
            i = lajur.Count;
            indeks[kunci] = i;
            lajur.Add(kunci);
        }
        b[i] = nilai;
    }

    private static string? Nilai(JsonElement v) => v.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.True => Bahasa.Kini("Ya"),
        JsonValueKind.False => Bahasa.Kini("Tidak"),
        JsonValueKind.String => MasaTempatan(v.GetString()),
        JsonValueKind.Number => v.GetRawText(),
        JsonValueKind.Array => string.Join("; ", v.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Object ? x.GetRawText() : Nilai(x))),
        _ => v.GetRawText(),
    };

    // ISO timestamps in Malaysian time, the way the screens show them.
    private static string? MasaTempatan(string? s)
    {
        if (s is { Length: >= 20 } && s[4] == '-' && s[10] == 'T'
            && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t))
        {
            return t.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }
        return s;
    }

    /// <summary>camelCase / dotted keys to "Sentence case" headings, e.g. noPendaftaran -> "No pendaftaran".</summary>
    public static string Tajuk(string kunci)
    {
        var sb = new StringBuilder();
        foreach (var c in kunci)
        {
            if (c == '.') sb.Append(" · ");
            else if (char.IsUpper(c) && sb.Length > 0) sb.Append(' ').Append(char.ToLowerInvariant(c));
            else sb.Append(sb.Length == 0 ? char.ToUpperInvariant(c) : c);
        }
        return sb.ToString();
    }

    private static string TajukLajur(string kunci) =>
        Tajuk(kunci) is var ms && Bahasa.KiniInggeris && TerjemahanEn.Lajur.TryGetValue(ms, out var en) ? en : ms;

    public static byte[] Csv(Jadual j)
    {
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(',', j.Lajur.Select(SelCsv)));
        foreach (var b in j.Baris) sb.AppendLine(string.Join(',', b.Select(SelCsv)));
        return [.. Encoding.UTF8.GetPreamble(), .. Encoding.UTF8.GetBytes(sb.ToString())];
    }

    // Quotes when needed, and defuses spreadsheet formulas (CSV injection): a cell starting with = + - @ gets a leading quote.
    private static string SelCsv(string? s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        if (s[0] is '=' or '+' or '-' or '@' or '\t' or '\r' && !double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) s = "'" + s;
        return s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : s;
    }

    public static byte[] Xlsx(Jadual j, string tajuk, string pengguna)
    {
        using var buku = new XLWorkbook();
        var helaian = buku.AddWorksheet(Bahasa.Kini("Laporan"));
        helaian.Cell(1, 1).Value = tajuk;
        helaian.Cell(1, 1).Style.Font.Bold = true;
        helaian.Cell(1, 1).Style.Font.FontSize = 14;
        helaian.Cell(2, 1).Value = Bahasa.KiniF("{0} · Agensi Pengangkutan Awam Darat · dijana {1:dd/MM/yyyy HH:mm} oleh {2}", "PMHS 2.0", DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)), pengguna)
            + (j.Terpotong ? " · " + Bahasa.KiniF("DIPOTONG pada {0:N0} baris", j.Baris.Count) : "");
        for (var c = 0; c < j.Lajur.Count; c++)
        {
            var sel = helaian.Cell(4, c + 1);
            sel.Value = j.Lajur[c];
            sel.Style.Font.Bold = true;
            sel.Style.Fill.BackgroundColor = XLColor.FromHtml("#DCE6F1");
        }
        for (var r = 0; r < j.Baris.Count; r++)
        {
            for (var c = 0; c < j.Lajur.Count; c++)
            {
                var v = j.Baris[r][c];
                if (v is null) continue;
                var sel = helaian.Cell(r + 5, c + 1);
                // Numbers stay numbers (sums and filters work); identifiers with leading zeros or 12-digit ICs stay text.
                if (v.Length is > 0 and < 12 && v[0] != '0' && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) sel.Value = d;
                else if (v == "0") sel.Value = 0;
                else sel.Value = v;
            }
        }
        if (j.Lajur.Count > 0)
        {
            helaian.Range(4, 1, Math.Max(4, j.Baris.Count + 4), j.Lajur.Count).SetAutoFilter();
            helaian.SheetView.FreezeRows(4);
            helaian.Columns(1, j.Lajur.Count).AdjustToContents(4, Math.Min(j.Baris.Count + 4, 500), 8, 60);
        }
        using var ms = new MemoryStream();
        buku.SaveAs(ms);
        return ms.ToArray();
    }

    public static string NamaFail(string tajuk, string sambungan)
    {
        var asas = new string(tajuk.ToLowerInvariant().Select(c => char.IsLetterOrDigit(c) ? c : '-').ToArray()).Trim('-');
        while (asas.Contains("--", StringComparison.Ordinal)) asas = asas.Replace("--", "-", StringComparison.Ordinal);
        if (asas.Length == 0) asas = "laporan";
        if (asas.Length > 60) asas = asas[..60];
        return $"{asas}-{DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)):yyyyMMdd-HHmm}.{sambungan}";
    }
}
