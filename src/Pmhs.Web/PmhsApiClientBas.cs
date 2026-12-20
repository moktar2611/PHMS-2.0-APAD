using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Pmhs.Web;

// ---- Mod Bas (SF-BAS) and Mod Barangan (SF-BRG), mirrors Pmhs.Api/Bas and Pmhs.Api/Barangan ----
public sealed record KategoriPermit(string Kod, string Nama, string Kumpulan, string ModKod, string? Keterangan = null, string? SumberUrl = null);

public sealed record Hentian(int Id, string Kod, string Nama, string Jenis, double Latitud, double Longitud, int RadiusM, bool Aktif, int BilanganLaluan,
    bool MesraOku = false, string StatusSemakan = "LULUS", string? DicadangOleh = null, string? CatatanSemakan = null);

public sealed record SemakanHentian(bool Lulus, string? Catatan);

public sealed record HentianMasuk(string Kod, string Nama, string Jenis, double Latitud, double Longitud, int RadiusM, bool Aktif, bool MesraOku = false);

public sealed record LaluanRingkas(int Id, string SyarikatId, string? NamaSyarikat, string Kod, string Nama, string KategoriPermit, bool Aktif,
    int BilanganHentian, int BilanganJadual, double? JarakKm);

public sealed record LaluanMasuk(string SyarikatId, string Kod, string Nama, string KategoriPermit, string? BentukGeoJson, bool Aktif);

public sealed record HentianLaluan(int Urutan, int HentianId, string Kod, string Nama, string Jenis, double Latitud, double Longitud, int MinitDariMula);

public sealed record HentianLaluanMasuk(string KodHentian, int MinitDariMula);

public sealed record Jadual(int Id, int LaluanId, string Kod, string MasaBertolak, short[] Hari, DateOnly SahDari, DateOnly? SahHingga,
    string? NoPendaftaranLalai, bool Aktif, string? Cuti = "BIASA");

public sealed record JadualMasuk(string Kod, string MasaBertolak, short[] Hari, DateOnly SahDari, DateOnly? SahHingga, string? NoPendaftaranLalai, bool Aktif,
    string? Cuti = null);

public sealed record LaluanButiran(LaluanRingkas Laluan, string? BentukGeoJson, IReadOnlyList<HentianLaluan> Hentian, IReadOnlyList<Jadual> Jadual);

public sealed record PerjalananRingkas(long Id, DateOnly Tarikh, int LaluanId, string KodLaluan, string NamaLaluan, string KategoriPermit, string SyarikatId,
    string KodJadual, DateTimeOffset RancangBertolak, DateTimeOffset RancangTiba, string? NoPendaftaran, Guid? PemanduId, string? NamaPemandu,
    string Status, DateTimeOffset? SebenarBertolak, DateTimeOffset? SebenarTiba, int? LewatBertolakSaat, int HentianJumlah, int HentianDilawati,
    double? JarakRancangKm, double? JarakSebenarKm, bool? TepatMasa, bool? Patuh, int? Penumpang, long? KutipanTambangSen, string? SumberPenumpang,
    string? SebabBatal, DateTimeOffset? DinilaiPada);

public sealed record HentianPerjalanan(int Urutan, string Kod, string Nama, double Latitud, double Longitud, DateTimeOffset Rancang,
    DateTimeOffset? Sebenar, int? BezaSaat);

public sealed record PerjalananButiran(PerjalananRingkas Perjalanan, IReadOnlyList<HentianPerjalanan> Hentian, string? BentukGeoJson);

public sealed record PematuhanLaluan(int LaluanId, string Kod, string Nama, string SyarikatId, string KategoriPermit, int Dirancang, int Dijalankan,
    int TidakDijalankan, int Dibatalkan, int TepatMasa, int Patuh, double? PeratusTepatMasa, double? PeratusPatuh, double JarakRancangKm,
    double JarakSebenarKm, long Penumpang, long KutipanTambangSen);

public sealed record LaporanPematuhan(DateOnly Dari, DateOnly Hingga, IReadOnlyList<PematuhanLaluan> Laluan);

public sealed record HasilImportGtfs(int HentianBaharu, int HentianSedia, int Laluan, int Jadual, IReadOnlyList<string> Dilangkau);

public sealed record PenghantaranMasuk(string NoPendaftaran, string JenisMuatan, int BeratMuatanKg, string AsalNama, double? AsalLatitud, double? AsalLongitud,
    string DestinasiNama, double DestinasiLatitud, double DestinasiLongitud, DateTimeOffset? RancangBertolak, DateTimeOffset? EtaRancang,
    string? KeteranganMuatan, string? NoUn, Guid? PemanduId);

public sealed record Penghantaran(long Id, string NoRujukan, string SyarikatId, string NoPendaftaran, Guid? PemanduId, string? NamaPemandu,
    string JenisMuatan, string? KeteranganMuatan, string? NoUn, int BeratMuatanKg, bool LebihMuatan, int? BtmKg, int? BdmKg,
    string AsalNama, double? AsalLatitud, double? AsalLongitud, string DestinasiNama, double DestinasiLatitud, double DestinasiLongitud,
    DateTimeOffset? RancangBertolak, DateTimeOffset? EtaRancang, string Status, DateTimeOffset? SebenarBertolak, DateTimeOffset? SebenarTiba,
    DateTimeOffset? EtaSemasa, double? JarakBakiKm, DateTimeOffset? EtaDikiraPada, string? SebabBatal, DateTimeOffset DiciptaPada);

public sealed record KenderaanPematuhan(string NoPendaftaran, string SyarikatId, string? NamaSyarikat, string ModKod, string? KategoriPermit,
    string? NoPermit, DateOnly? PermitLuput, int? KapasitiPenumpang, int? BtmKg, int? BdmKg, DateOnly? PuspakomLuput, string? PuspakomKeputusan,
    DateTimeOffset? PuspakomDisemakPada, string StatusPermit, string StatusPuspakom, string? PenghantaranSemasa);

public sealed partial class PmhsApiClient
{
    private static string Hari(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public async Task<IReadOnlyList<KategoriPermit>> KategoriPermitAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<KategoriPermit>>("api/rujukan/kategori-permit", ct) ?? [];

    // ---- hentian / laluan / BOP ----
    public async Task<IReadOnlyList<Hentian>> SenaraiHentianAsync(string? carian = null, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<Hentian>>("api/bas/hentian" + Q(("carian", carian)), ct) ?? [];

    public Task<Hasil<bool>> SemakHentianAsync(int id, SemakanHentian s, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Post, $"api/bas/hentian/{id}/semakan", s, ct);

    public Task<Hasil<bool>> SimpanHentianAsync(int? id, HentianMasuk h, CancellationToken ct = default) =>
        id is null ? HantarAsync<bool>(HttpMethod.Post, "api/bas/hentian", h, ct) : HantarAsync<bool>(HttpMethod.Put, $"api/bas/hentian/{id}", h, ct);

    public async Task<IReadOnlyList<LaluanRingkas>> SenaraiLaluanAsync(string? syarikat, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<LaluanRingkas>>("api/bas/laluan" + Q(("syarikat", syarikat)), ct) ?? [];

    public async Task<LaluanButiran?> LaluanAsync(int id, CancellationToken ct = default)
    {
        using var res = await http.GetAsync($"api/bas/laluan/{id}", ct);
        if (res.StatusCode == HttpStatusCode.NotFound) return null;
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<LaluanButiran>(Json, ct);
    }

    public Task<Hasil<JsonElement>> CiptaLaluanAsync(LaluanMasuk l, CancellationToken ct = default) => HantarAsync<JsonElement>(HttpMethod.Post, "api/bas/laluan", l, ct);

    public Task<Hasil<bool>> KemasKiniLaluanAsync(int id, LaluanMasuk l, CancellationToken ct = default) => HantarAsync<bool>(HttpMethod.Put, $"api/bas/laluan/{id}", l, ct);

    public Task<Hasil<bool>> SimpanHentianLaluanAsync(int id, IReadOnlyList<HentianLaluanMasuk> h, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Put, $"api/bas/laluan/{id}/hentian", h, ct);

    public Task<Hasil<bool>> SimpanJadualAsync(int laluanId, int? id, JadualMasuk j, CancellationToken ct = default) =>
        id is null ? HantarAsync<bool>(HttpMethod.Post, $"api/bas/laluan/{laluanId}/jadual", j, ct) : HantarAsync<bool>(HttpMethod.Put, $"api/bas/jadual/{id}", j, ct);

    // ---- perjalanan ----
    public async Task<IReadOnlyList<PerjalananRingkas>> SenaraiPerjalananAsync(DateOnly tarikh, string? syarikat, int? laluan, string? status, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<PerjalananRingkas>>("api/bas/perjalanan" + Q(("tarikh", Hari(tarikh)), ("syarikat", syarikat),
            ("laluan", laluan?.ToString(CultureInfo.InvariantCulture)), ("status", status)), ct) ?? [];

    public async Task<PerjalananButiran?> PerjalananAsync(long id, CancellationToken ct = default)
    {
        using var res = await http.GetAsync($"api/bas/perjalanan/{id}", ct);
        if (res.StatusCode == HttpStatusCode.NotFound) return null;
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<PerjalananButiran>(Json, ct);
    }

    public Task<Hasil<JsonElement>> JanaPerjalananAsync(DateOnly tarikh, CancellationToken ct = default) =>
        HantarAsync<JsonElement>(HttpMethod.Post, $"api/bas/perjalanan/jana?tarikh={Hari(tarikh)}", null, ct);

    public Task<Hasil<bool>> TugaskanPerjalananAsync(long id, string? no, Guid? pemandu, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Put, $"api/bas/perjalanan/{id}/tugasan", new { noPendaftaran = no, pemanduId = pemandu }, ct);

    public Task<Hasil<bool>> BatalPerjalananAsync(long id, string sebab, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Post, $"api/bas/perjalanan/{id}/batal", new { sebab }, ct);

    public Task<Hasil<bool>> RekodPenumpangAsync(long id, int penumpang, long? kutipanSen, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Put, $"api/bas/perjalanan/{id}/penumpang", new { penumpang, kutipanTambangSen = kutipanSen }, ct);

    public Task<LaporanPematuhan?> PematuhanBasAsync(DateOnly dari, DateOnly hingga, string? syarikat, CancellationToken ct = default) =>
        http.GetFromJsonAsync<LaporanPematuhan>("api/bas/pematuhan" + Q(("dari", Hari(dari)), ("hingga", Hari(hingga)), ("syarikat", syarikat)), ct);

    /// <summary>Uploads a GTFS zip to the API on behalf of the signed-in user.</summary>
    public async Task<Hasil<HasilImportGtfs>> ImportGtfsAsync(Stream fail, string namaFail, string? syarikat, string? kategori, CancellationToken ct = default)
    {
        using var kandungan = new StreamContent(fail);
        kandungan.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        using var borang = new MultipartFormDataContent { { kandungan, "fail", namaFail } };
        using var res = await http.PostAsync("api/bas/gtfs/import" + Q(("syarikat", syarikat), ("kategori", kategori)), borang, ct);
        if (res.IsSuccessStatusCode) return new Hasil<HasilImportGtfs>(await res.Content.ReadFromJsonAsync<HasilImportGtfs>(Json, ct), []);
        if (res.StatusCode == HttpStatusCode.Unauthorized) throw new HttpRequestException("Unauthorized", null, res.StatusCode);
        return new Hasil<HasilImportGtfs>(null, await RalatAsync(res, ct));
    }

    /// <summary>Raw bytes of a public GTFS endpoint, passed through by the portal.</summary>
    public async Task<(HttpStatusCode Status, byte[] Body, string? Jenis)> BaitAsync(string laluan, CancellationToken ct = default)
    {
        using var res = await http.GetAsync(laluan, ct);
        return (res.StatusCode, await res.Content.ReadAsByteArrayAsync(ct), res.Content.Headers.ContentType?.ToString());
    }

    // ---- barangan ----
    public async Task<IReadOnlyList<Penghantaran>> SenaraiPenghantaranAsync(string? syarikat, string? status, bool semua, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<Penghantaran>>("api/barangan/penghantaran" + Q(("syarikat", syarikat), ("status", status), ("semua", semua ? "true" : null)), ct) ?? [];

    public Task<Hasil<JsonElement>> CiptaPenghantaranAsync(PenghantaranMasuk p, CancellationToken ct = default) =>
        HantarAsync<JsonElement>(HttpMethod.Post, "api/barangan/penghantaran", p, ct);

    public Task<Hasil<bool>> TindakanPenghantaranAsync(long id, string tindakan, string? sebab = null, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Post, $"api/barangan/penghantaran/{id}/{tindakan}", tindakan == "batal" ? new { sebab } : null, ct);

    public async Task<IReadOnlyList<KenderaanPematuhan>> PematuhanKenderaanAsync(string? syarikat, string? kumpulan, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<KenderaanPematuhan>>("api/barangan/pematuhan-kenderaan" + Q(("syarikat", syarikat), ("kumpulan", kumpulan)), ct) ?? [];

    public Task<Hasil<JsonElement>> SemakPuspakomAsync(string no, CancellationToken ct = default) =>
        HantarAsync<JsonElement>(HttpMethod.Post, $"api/barangan/kenderaan/{Uri.EscapeDataString(no)}/semak-puspakom", null, ct);
}
