using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Pmhs.Web;

// ---- Journey Planner (SF-JP) and driver app oversight (SF-MOB), mirrors Pmhs.Api/Perancang and Pmhs.Api/AplikasiPemandu ----
public sealed record ModJp(string Kod, string Nama, string? NamaEn = null, string Kumpulan = "BAS", string Warna = "#1545B3");

public sealed record PilihanSambungan(string Kod, string Nama, string NamaEn, string Warna);

public sealed record PautanTempahan(string Nama, string Jenis, string TemplatUrl)
{
    /// <summary>The booking link for one leg, with the placeholders filled in.</summary>
    public string Url(double dariLat, double dariLon, string dariNama, double keLat, double keLon, string keNama) => TemplatUrl
        .Replace("{dari_lat}", dariLat.ToString("0.######", CultureInfo.InvariantCulture))
        .Replace("{dari_lon}", dariLon.ToString("0.######", CultureInfo.InvariantCulture))
        .Replace("{ke_lat}", keLat.ToString("0.######", CultureInfo.InvariantCulture))
        .Replace("{ke_lon}", keLon.ToString("0.######", CultureInfo.InvariantCulture))
        .Replace("{dari_nama}", Uri.EscapeDataString(dariNama))
        .Replace("{ke_nama}", Uri.EscapeDataString(keNama));
}

public sealed record LokasiCarian(string Jenis, string? Kod, int? Id, string Nama, string? Kategori, double Latitud, double Longitud);

public sealed record HentianBerdekatan(string Kod, string Nama, string Jenis, double Latitud, double Longitud, int JarakM, bool MesraOku);

public sealed record Ketibaan(long PerjalananId, string KodLaluan, string NamaLaluan, string Destinasi, DateTimeOffset Jadual, DateTimeOffset Jangkaan,
    int LewatMinit, string Status, string? NoPendaftaran, bool Langsung, string? Mod = null, string? Warna = null, string? Platform = null);

public sealed record NotisAwam(int Id, string Jenis, string NamaJenis, string Tajuk, string Isi, string? TajukEn, string? IsiEn, int? LaluanId,
    string? KodLaluan, string? KodHentian, DateTimeOffset Mula, DateTimeOffset? Tamat);

public sealed record PapanKetibaan(string Kod, string Nama, double Latitud, double Longitud, bool MesraOku, DateTimeOffset Masa,
    IReadOnlyList<Ketibaan> Ketibaan, IReadOnlyList<NotisAwam> Notis);

public sealed record HentianKaki(string Kod, string Nama, double Latitud, double Longitud, DateTimeOffset Rancang, DateTimeOffset Masa);

public sealed record Kaki(string Jenis, string DariNama, double DariLat, double DariLon, string KeNama, double KeLat, double KeLon,
    DateTimeOffset Mula, DateTimeOffset Tamat, int JarakM, long? PerjalananId, int? LaluanId, string? KodLaluan, string? NamaLaluan, string? Mod,
    string? NoPendaftaran, int LewatSaat, IReadOnlyList<HentianKaki>? Hentian, string? Sumber = null, string? Pengendali = null, string? Warna = null,
    string? WarnaTeks = null, string? PapanTanda = null, int? TambangSen = null, int MinitMenunggu = 0)
{
    /// <summary>A ride on a scheduled service: BAS (PMHS bus, live) or TRANSIT (imported timetable).</summary>
    public bool Kenderaan => Jenis is "BAS" or "TRANSIT";

    /// <summary>A taxi or e-hailing leg.</summary>
    public bool Kereta => Jenis is "TEKSI" or "EHAILING";
}

public sealed record Cadangan(DateTimeOffset Bertolak, DateTimeOffset Tiba, int MinitJumlah, int Pertukaran, int JalanM, IReadOnlyList<Kaki> Kaki,
    int? TambangKeretaSen = null);

public sealed record AnggaranTeksi(string Kategori, string Nama, int TambangSen, int Minit, double JarakKm);

public sealed record HasilPerancang(IReadOnlyList<Cadangan> Cadangan, IReadOnlyList<AnggaranTeksi> Teksi, IReadOnlyList<NotisAwam> Notis,
    DateTimeOffset DijanaPada, IReadOnlyList<PautanTempahan>? Tempahan = null, IReadOnlyList<string>? Atribusi = null);

public sealed record HentianGarisMasa(int Urutan, string Kod, string Nama, double Latitud, double Longitud, DateTimeOffset Rancang,
    DateTimeOffset Jangkaan, DateTimeOffset? Sebenar);

public sealed record GarisMasaPerjalanan(long Id, string KodLaluan, string NamaLaluan, string Status, string? NoPendaftaran, int LewatMinit,
    double? Latitud, double? Longitud, DateTimeOffset? MasaKedudukan, string? BentukGeoJson, IReadOnlyList<HentianGarisMasa> Hentian);

public sealed record StatusSuapan(int PerjalananBerjalan, int PerjalananDijadualkan, int KenderaanLangsung, DateTimeOffset? KedudukanTerkini,
    string Gtfs, string GtfsRtKedudukan, string GtfsRtPerjalanan, int SuapanJadual = 0, int PerjalananJadual = 0);

// ---- Rangkaian & mod (GTFS feeds for the planner) ----
public sealed record SuapanGtfs(int Id, string Kod, string Nama, string? Pengendali, string? Url, bool MuatAuto, bool Aktif, string? Atribusi,
    DateTimeOffset? DiimportPada, DateTimeOffset? DisemakPada, string? StatusImport, string? MesejImport, int BilHentian, int BilLaluan,
    int BilPerjalanan, DateOnly? SahDari, DateOnly? SahHingga, int LaluanTanpaMod, DateTimeOffset DikemasKiniPada, string DikemasKiniOleh);

public sealed record SuapanMasuk(string Kod, string Nama, string? Pengendali, string? Url, bool MuatAuto, bool Aktif, string? Atribusi);

public sealed record HasilImportRangkaian(bool Berjaya, string Mesej, int Hentian, int Laluan, int Perjalanan, bool TiadaPerubahan);

public sealed record LaluanGtfsSenarai(int Id, string RouteId, string? NamaPendek, string? NamaPanjang, int JenisGtfs, string? Warna, string? Mod,
    int BilPerjalanan);

public sealed record PeraturanMod(int Id, int? SuapanId, string? KodSuapan, int? JenisLaluan, string? Corak, string Mod, int Susunan, bool Aktif);

public sealed record PeraturanMasuk(int? SuapanId, int? JenisLaluan, string? Corak, string Mod, int Susunan, bool Aktif);

public sealed record PaparanModMasuk(string Kumpulan, string Warna, string? NamaEn);

public sealed record PautanTempahanAdmin(int Id, string Nama, string Jenis, string TemplatUrl, int Susunan, bool Aktif);

public sealed record PautanTempahanMasuk(string Nama, string Jenis, string TemplatUrl, int Susunan, bool Aktif);

public sealed record Poi(int Id, string Nama, string Kategori, double Latitud, double Longitud, string? Alamat, bool Aktif,
    DateTimeOffset DikemasKiniPada, string DikemasKiniOleh);

public sealed record PoiMasuk(string Nama, string Kategori, double Latitud, double Longitud, string? Alamat, bool Aktif);

public sealed record NotisMasuk(string Jenis, string Tajuk, string Isi, DateTimeOffset Mula, DateTimeOffset? Tamat, string? KodLaluan,
    string? KodHentian, string? TajukEn, string? IsiEn);

public sealed record SemakanSenarai(long Id, string Jenis, DateOnly Tarikh, DateTimeOffset MasaKlien, Guid PemanduId, string NamaPemandu,
    string? SyarikatId, string? NoPendaftaran, bool Lulus, string ItemJson, string CincangSha256, DateTimeOffset DiterimaPada)
{
    public IReadOnlyList<(string Nama, bool Ok, string? Catatan)> Item
    {
        get
        {
            using var d = JsonDocument.Parse(ItemJson);
            return d.RootElement.EnumerateArray().Select(e => (e.GetProperty("nama").GetString() ?? "", e.GetProperty("ok").GetBoolean(),
                e.TryGetProperty("catatan", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null)).ToList();
        }
    }
}

public sealed record KesediaanPemandu(Guid PemanduId, string Nama, string? SyarikatId, string? NoPendaftaran, bool? Kenderaan, bool? Pemandu,
    DateTimeOffset? MasaTerakhir);

public sealed record SosSenarai(long Id, Guid PemanduId, string NamaPemandu, string? SyarikatId, string? NoPendaftaran, DateTimeOffset MasaKlien,
    double? Latitud, double? Longitud, string? Catatan, long? AmaranId, long? RakamanId, DateTimeOffset? DitanganiPada, string? DitanganiOleh,
    string? Tindakan);

public sealed record BenangMesej(Guid PemanduId, string NamaPemandu, string? SyarikatId, string IsiTerakhir, DateTimeOffset MasaTerakhir, int BelumDibaca);

public sealed record MesejApl(long Id, string Arah, string Pihak, string Pengirim, string Isi, DateTimeOffset Masa, DateTimeOffset? DibacaPada);

public sealed record PerbualanPemandu(string Nama, IReadOnlyList<MesejApl> Mesej);

public sealed record KedudukanGanjaran(Guid PemanduId, string Nama, string? SyarikatId, int MataBulan, int MataJumlah);

public sealed partial class PmhsApiClient
{
    private static string Inv(double v) => v.ToString(CultureInfo.InvariantCulture);

    public async Task<IReadOnlyList<ModJp>> ModJpAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<ModJp>>("api/jp/v1/mod", ct) ?? [];

    public async Task<IReadOnlyList<HentianBerdekatan>> HentianUtamaAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<HentianBerdekatan>>("api/jp/v1/hentian/utama", ct) ?? [];

    public async Task<IReadOnlyList<HentianBerdekatan>> HentianBerdekatanAsync(double lat, double lon, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<HentianBerdekatan>>("api/jp/v1/hentian/berdekatan" + Q(("lat", Inv(lat)), ("lon", Inv(lon))), ct) ?? [];

    public async Task<PapanKetibaan?> PapanKetibaanAsync(string kod, CancellationToken ct = default)
    {
        using var res = await http.GetAsync($"api/jp/v1/hentian/{Uri.EscapeDataString(kod)}/ketibaan", ct);
        return res.IsSuccessStatusCode ? await res.Content.ReadFromJsonAsync<PapanKetibaan>(Json, ct) : null;
    }

    public async Task<Hasil<HasilPerancang>> RancangAsync(double dariLat, double dariLon, string? dariNama, double keLat, double keLon, string? keNama,
        DateTimeOffset? masa, bool tiba, string? mod, string? keutamaan, string? sambungan = null, CancellationToken ct = default)
    {
        using var res = await http.GetAsync("api/jp/v1/perancang" + Q(("dariLat", Inv(dariLat)), ("dariLon", Inv(dariLon)), ("dariNama", dariNama),
            ("keLat", Inv(keLat)), ("keLon", Inv(keLon)), ("keNama", keNama), ("masa", masa?.ToString("O", CultureInfo.InvariantCulture)),
            ("jenisMasa", tiba ? "TIBA" : null), ("mod", mod), ("keutamaan", keutamaan), ("sambungan", sambungan)), ct);
        if (res.IsSuccessStatusCode) return new Hasil<HasilPerancang>(await res.Content.ReadFromJsonAsync<HasilPerancang>(Json, ct), []);
        return new Hasil<HasilPerancang>(default, await RalatAsync(res, ct));
    }

    public async Task<GarisMasaPerjalanan?> GarisMasaAsync(long id, CancellationToken ct = default)
    {
        using var res = await http.GetAsync($"api/jp/v1/perjalanan/{id}", ct);
        return res.IsSuccessStatusCode ? await res.Content.ReadFromJsonAsync<GarisMasaPerjalanan>(Json, ct) : null;
    }

    public async Task<IReadOnlyList<NotisAwam>> NotisJpAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<NotisAwam>>("api/jp/v1/notis", ct) ?? [];

    public Task<StatusSuapan?> StatusSuapanAsync(CancellationToken ct = default) => http.GetFromJsonAsync<StatusSuapan>("api/jp/v1/status", ct);

    public async Task<IReadOnlyList<PilihanSambungan>> SambunganJpAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<PilihanSambungan>>("api/jp/v1/sambungan", ct) ?? [];

    // ---- Rangkaian & mod ----

    public async Task<IReadOnlyList<SuapanGtfs>> SuapanGtfsAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<SuapanGtfs>>("api/jp/urus/rangkaian/suapan", ct) ?? [];

    public Task<Hasil<JsonElement>> SimpanSuapanAsync(int? id, SuapanMasuk s, CancellationToken ct = default) =>
        HantarAsync<JsonElement>(id is null ? HttpMethod.Post : HttpMethod.Put, id is null ? "api/jp/urus/rangkaian/suapan" : $"api/jp/urus/rangkaian/suapan/{id}", s, ct);

    public Task<Hasil<bool>> PadamSuapanAsync(int id, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Delete, $"api/jp/urus/rangkaian/suapan/{id}", null, ct);

    /// <summary>Imports an uploaded zip, or downloads the feed's URL when <paramref name="fail"/> is null.</summary>
    public async Task<HasilImportRangkaian> ImportSuapanAsync(int id, Stream? fail, string? namaFail, CancellationToken ct = default)
    {
        HttpResponseMessage res;
        if (fail is null)
        {
            res = await http.PostAsync($"api/jp/urus/rangkaian/suapan/{id}/import", null, ct);
        }
        else
        {
            using var kandungan = new StreamContent(fail);
            kandungan.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
            using var borang = new MultipartFormDataContent { { kandungan, "fail", namaFail ?? "gtfs.zip" } };
            res = await http.PostAsync($"api/jp/urus/rangkaian/suapan/{id}/import", borang, ct);
        }
        using (res)
        {
            if (res.StatusCode == HttpStatusCode.Unauthorized) throw new HttpRequestException("Unauthorized", null, res.StatusCode);
            if (res.StatusCode is HttpStatusCode.OK or HttpStatusCode.UnprocessableEntity)
                return await res.Content.ReadFromJsonAsync<HasilImportRangkaian>(Json, ct) ?? new HasilImportRangkaian(false, "-", 0, 0, 0, false);
            return new HasilImportRangkaian(false, string.Join(" ", await RalatAsync(res, ct)), 0, 0, 0, false);
        }
    }

    public async Task<IReadOnlyList<LaluanGtfsSenarai>> LaluanSuapanAsync(int id, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<LaluanGtfsSenarai>>($"api/jp/urus/rangkaian/suapan/{id}/laluan", ct) ?? [];

    public async Task<IReadOnlyList<PeraturanMod>> PeraturanModAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<PeraturanMod>>("api/jp/urus/rangkaian/peraturan", ct) ?? [];

    public Task<Hasil<JsonElement>> SimpanPeraturanAsync(int? id, PeraturanMasuk p, CancellationToken ct = default) =>
        HantarAsync<JsonElement>(id is null ? HttpMethod.Post : HttpMethod.Put, id is null ? "api/jp/urus/rangkaian/peraturan" : $"api/jp/urus/rangkaian/peraturan/{id}", p, ct);

    public Task<Hasil<bool>> PadamPeraturanAsync(int id, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Delete, $"api/jp/urus/rangkaian/peraturan/{id}", null, ct);

    public async Task<IReadOnlyList<ModJp>> PaparanModAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<ModJp>>("api/jp/urus/rangkaian/paparan", ct) ?? [];

    public Task<Hasil<bool>> SimpanPaparanModAsync(string kod, PaparanModMasuk p, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Put, $"api/jp/urus/rangkaian/paparan/{Uri.EscapeDataString(kod)}", p, ct);

    public async Task<IReadOnlyList<PautanTempahanAdmin>> PautanTempahanAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<PautanTempahanAdmin>>("api/jp/urus/rangkaian/tempahan", ct) ?? [];

    public Task<Hasil<JsonElement>> SimpanPautanTempahanAsync(int? id, PautanTempahanMasuk p, CancellationToken ct = default) =>
        HantarAsync<JsonElement>(id is null ? HttpMethod.Post : HttpMethod.Put, id is null ? "api/jp/urus/rangkaian/tempahan" : $"api/jp/urus/rangkaian/tempahan/{id}", p, ct);

    public Task<Hasil<bool>> PadamPautanTempahanAsync(int id, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Delete, $"api/jp/urus/rangkaian/tempahan/{id}", null, ct);

    public async Task<IReadOnlyList<Poi>> SenaraiPoiAsync(string? kategori, string? carian, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<Poi>>("api/jp/urus/poi" + Q(("kategori", kategori), ("carian", carian)), ct) ?? [];

    public Task<Hasil<JsonElement>> SimpanPoiAsync(int? id, PoiMasuk p, CancellationToken ct = default) =>
        HantarAsync<JsonElement>(id is null ? HttpMethod.Post : HttpMethod.Put, id is null ? "api/jp/urus/poi" : $"api/jp/urus/poi/{id}", p, ct);

    public async Task<IReadOnlyList<NotisAwam>> SenaraiNotisUrusAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<NotisAwam>>("api/jp/urus/notis", ct) ?? [];

    public Task<Hasil<JsonElement>> SimpanNotisAsync(int? id, NotisMasuk n, CancellationToken ct = default) =>
        HantarAsync<JsonElement>(id is null ? HttpMethod.Post : HttpMethod.Put, id is null ? "api/jp/urus/notis" : $"api/jp/urus/notis/{id}", n, ct);

    // ---- driver app oversight ----

    public async Task<IReadOnlyList<KesediaanPemandu>> KesediaanAsync(DateOnly? tarikh, string? syarikat, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<KesediaanPemandu>>("api/aplikasi-pemandu/urus/kesediaan" + Q(("tarikh", HariQ(tarikh)), ("syarikat", syarikat)), ct) ?? [];

    public async Task<IReadOnlyList<SemakanSenarai>> SemakanHarianAsync(DateOnly? tarikh, string? syarikat, bool gagal, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<SemakanSenarai>>("api/aplikasi-pemandu/urus/semakan" + Q(("tarikh", HariQ(tarikh)), ("syarikat", syarikat),
            ("gagal", gagal ? "true" : null)), ct) ?? [];

    public async Task<IReadOnlyList<SosSenarai>> SosAsync(bool semua, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<SosSenarai>>("api/aplikasi-pemandu/urus/sos" + Q(("semua", semua ? "true" : null)), ct) ?? [];

    public Task<Hasil<bool>> TanganiSosAsync(long id, string tindakan, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Post, $"api/aplikasi-pemandu/urus/sos/{id}/tangani", new { tindakan }, ct);

    public async Task<IReadOnlyList<BenangMesej>> BenangMesejAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<BenangMesej>>("api/aplikasi-pemandu/urus/mesej", ct) ?? [];

    public async Task<PerbualanPemandu?> PerbualanAsync(Guid pemanduId, CancellationToken ct = default)
    {
        using var res = await http.GetAsync($"api/aplikasi-pemandu/urus/mesej/{pemanduId}", ct);
        return res.IsSuccessStatusCode ? await res.Content.ReadFromJsonAsync<PerbualanPemandu>(Json, ct) : null;
    }

    public Task<Hasil<JsonElement>> BalasPemanduAsync(Guid pemanduId, string isi, CancellationToken ct = default) =>
        HantarAsync<JsonElement>(HttpMethod.Post, $"api/aplikasi-pemandu/urus/mesej/{pemanduId}", new { isi }, ct);

    public async Task<IReadOnlyList<KedudukanGanjaran>> GanjaranAsync(DateOnly? bulan, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<KedudukanGanjaran>>("api/aplikasi-pemandu/urus/ganjaran" + Q(("bulan", HariQ(bulan))), ct) ?? [];
}
