using System.Globalization;
using System.Text.Json;

namespace Pmhs.Web;

// ---- Journey Planner (SF-JP) and driver app oversight (SF-MOB), mirrors Pmhs.Api/Perancang and Pmhs.Api/AplikasiPemandu ----
public sealed record ModJp(string Kod, string Nama);

public sealed record LokasiCarian(string Jenis, string? Kod, int? Id, string Nama, string? Kategori, double Latitud, double Longitud);

public sealed record HentianBerdekatan(string Kod, string Nama, string Jenis, double Latitud, double Longitud, int JarakM, bool MesraOku);

public sealed record Ketibaan(long PerjalananId, string KodLaluan, string NamaLaluan, string Destinasi, DateTimeOffset Jadual, DateTimeOffset Jangkaan,
    int LewatMinit, string Status, string? NoPendaftaran, bool Langsung);

public sealed record NotisAwam(int Id, string Jenis, string NamaJenis, string Tajuk, string Isi, string? TajukEn, string? IsiEn, int? LaluanId,
    string? KodLaluan, string? KodHentian, DateTimeOffset Mula, DateTimeOffset? Tamat);

public sealed record PapanKetibaan(string Kod, string Nama, double Latitud, double Longitud, bool MesraOku, DateTimeOffset Masa,
    IReadOnlyList<Ketibaan> Ketibaan, IReadOnlyList<NotisAwam> Notis);

public sealed record HentianKaki(string Kod, string Nama, double Latitud, double Longitud, DateTimeOffset Rancang, DateTimeOffset Masa);

public sealed record Kaki(string Jenis, string DariNama, double DariLat, double DariLon, string KeNama, double KeLat, double KeLon,
    DateTimeOffset Mula, DateTimeOffset Tamat, int JarakM, long? PerjalananId, int? LaluanId, string? KodLaluan, string? NamaLaluan, string? Mod,
    string? NoPendaftaran, int LewatSaat, IReadOnlyList<HentianKaki>? Hentian);

public sealed record Cadangan(DateTimeOffset Bertolak, DateTimeOffset Tiba, int MinitJumlah, int Pertukaran, int JalanM, IReadOnlyList<Kaki> Kaki);

public sealed record AnggaranTeksi(string Kategori, string Nama, int TambangSen, int Minit, double JarakKm);

public sealed record HasilPerancang(IReadOnlyList<Cadangan> Cadangan, IReadOnlyList<AnggaranTeksi> Teksi, IReadOnlyList<NotisAwam> Notis,
    DateTimeOffset DijanaPada);

public sealed record HentianGarisMasa(int Urutan, string Kod, string Nama, double Latitud, double Longitud, DateTimeOffset Rancang,
    DateTimeOffset Jangkaan, DateTimeOffset? Sebenar);

public sealed record GarisMasaPerjalanan(long Id, string KodLaluan, string NamaLaluan, string Status, string? NoPendaftaran, int LewatMinit,
    double? Latitud, double? Longitud, DateTimeOffset? MasaKedudukan, string? BentukGeoJson, IReadOnlyList<HentianGarisMasa> Hentian);

public sealed record StatusSuapan(int PerjalananBerjalan, int PerjalananDijadualkan, int KenderaanLangsung, DateTimeOffset? KedudukanTerkini,
    string Gtfs, string GtfsRtKedudukan, string GtfsRtPerjalanan);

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
        DateTimeOffset? masa, bool tiba, string? mod, string? keutamaan, CancellationToken ct = default)
    {
        using var res = await http.GetAsync("api/jp/v1/perancang" + Q(("dariLat", Inv(dariLat)), ("dariLon", Inv(dariLon)), ("dariNama", dariNama),
            ("keLat", Inv(keLat)), ("keLon", Inv(keLon)), ("keNama", keNama), ("masa", masa?.ToString("O", CultureInfo.InvariantCulture)),
            ("jenisMasa", tiba ? "TIBA" : null), ("mod", mod), ("keutamaan", keutamaan)), ct);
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
