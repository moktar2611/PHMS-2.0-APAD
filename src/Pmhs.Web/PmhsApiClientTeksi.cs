using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;

namespace Pmhs.Web;

// ---- Mod Teksi & Kereta Sewa (SF-TEK) and Mod E-Hailing (SF-EH), mirrors Pmhs.Api/Teksi and Pmhs.Api/Ehailing ----
public sealed record KategoriTeksi(string Kod, string Nama, string ModKod);

public sealed record KenderaanTeksi(string NoPendaftaran, string Kategori, string SyarikatId, string? NamaSyarikat, Guid? PemanduId, string? NamaPemandu,
    string? StatusPsv, DateOnly? PsvLuput, double? Latitud, double? Longitud, double? KelajuanKmj, DateTimeOffset? MasaKedudukan, string StatusGps,
    string? NegeriKod, string? Negeri, string? Daerah, string? NoPermit, DateOnly? PermitLuput, string StatusPermit, DateOnly? PuspakomLuput,
    string StatusPuspakom, int PerjalananHariIni, decimal KmHariIni, long TambangHariIniSen, int AmaranHariIni, string? AmaranTerakhirJenis,
    string? AmaranTerakhirMesej, long? AmaranTerakhirId);

public sealed record RingkasanTeksi(int Jumlah, int Teksi, int KeretaSewa, int GpsAktif, double? PeratusGpsAktif, int PsvSah,
    int PerjalananHariIni, long TambangHariIniSen, int AmaranHariIni, int KenderaanBeramaran);

public sealed record RepositoriTeksi(RingkasanTeksi Ringkasan, IReadOnlyList<KenderaanTeksi> Kenderaan);

public sealed record PerjalananSewa(long Id, string Modul, string Sumber, string Rujukan, string NoPendaftaran, string SyarikatId, string? NamaSyarikat,
    string? Kategori, Guid? PemanduId, string? NamaPemandu, DateTimeOffset Mula, DateTimeOffset Tamat, decimal JarakDilaporKm, decimal? JarakGpsKm,
    int? TambangSen, int? TambangJangkaanSen, string? KaedahBayaran, int? BilanganPenumpang, string? NegeriMula, string? DaerahMula, string? NegeriTamat,
    string? DaerahTamat, bool AdaLaluan, bool TambangBerlebihan, bool JarakTidakSepadan, bool PemanduTidakSah, bool EvpTidakSah);

public sealed record RingkasanPerjalananSewa(int Perjalanan, decimal Km, long TambangSen, int Kenderaan, int Pemandu,
    int TambangBerlebihan, int JarakTidakSepadan, int PemanduTidakSah, int EvpTidakSah);

public sealed record SenaraiPerjalananSewa(RingkasanPerjalananSewa Ringkasan, IReadOnlyList<PerjalananSewa> Perjalanan);

public sealed record TarifTeksi(int Id, string KategoriPermit, string? NamaKategori, string? NegeriKod, string? Negeri, int TambangPermulaanSen,
    decimal KmTermasuk, int SenPerKm, int SenPerMinitMenunggu, int SurcajMalamPeratus, DateOnly SahDari, string DikemasKiniOleh, DateTimeOffset DikemasKiniPada,
    string? Catatan = null, string Status = "");

public sealed record TarifMasuk(string KategoriPermit, string? NegeriKod, int TambangPermulaanSen, decimal KmTermasuk, int SenPerKm,
    int SenPerMinitMenunggu, int SurcajMalamPeratus, DateOnly? SahDari, string? Catatan = null);

public sealed record AnggaranTambang(int TambangSen, bool SurcajMalam, int Had);

public sealed record Kawasan(string Kod, string Jenis, string Nama, string? NegeriKod, double LuasKm2, string Sumber, DateTimeOffset DikemasKiniPada);

public sealed record LaporanKawasanBaris(string? Kod, string Nama, int Perjalanan, decimal Km, long TambangSen, int Kenderaan, int PerjalananBerbendera,
    long TitikGps, int KenderaanAktifKini);

public sealed record LaporanKawasan(string Modul, DateOnly Dari, DateOnly Hingga, string? Negeri, bool AdaKawasan, IReadOnlyList<LaporanKawasanBaris> Baris);

public sealed record HasilImportKawasan(int Negeri, int Daerah);

public sealed record NotifikasiTeksi(long Id, string Modul, string NoPendaftaran, string SyarikatId, string? NamaSyarikat, string Mesej, long? AmaranId,
    long? PerjalananId, string DihantarOleh, DateTimeOffset DihantarPada, string? DiakuiOleh, DateTimeOffset? DiakuiPada);

public sealed record PemanduEhailing(Guid PemanduId, string Nama, string NoKpTopeng, string SyarikatId, string? NamaPlatform, string NoPendaftaran,
    string Status, string? NoEvp, DateOnly? EvpLuput, string StatusEvp, string? StatusPsv, DateOnly? PsvLuput, string[] PlatformLain,
    int Perjalanan30Hari, decimal Km30Hari, int Berbendera30Hari, DateTimeOffset? PerjalananTerakhir);

public sealed record RingkasanEhailing(int Pendaftaran, int Pemandu, int Kenderaan, int EvpSah, double? PeratusEvpSah, int PsvSah, double? PeratusPsvSah,
    int PemanduBerbilangPlatform, int PerjalananHariIni);

public sealed record RepositoriEhailing(RingkasanEhailing Ringkasan, IReadOnlyList<PemanduEhailing> Pemandu);

public sealed record PlatformEhailing(string SyarikatId, string? NamaSyarikat, string NamaPlatform, string KlienId, string? NoLesenEho, DateOnly? LesenLuput,
    bool Aktif, DateTimeOffset? TerakhirTerima, int Pendaftaran, int Kumpulan24Jam, int Diterima24Jam, int Ditolak24Jam, string? RalatTerakhir,
    DateTimeOffset? RalatTerakhirPada);

public sealed record PlatformMasuk(string SyarikatId, string NamaPlatform, string KlienId, string? NoLesenEho, DateOnly? LesenLuput, bool Aktif);

public sealed partial class PmhsApiClient
{
    private static string? HariQ(DateOnly? d) => d?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public Task<RepositoriTeksi?> RepositoriTeksiAsync(string? syarikat, string? kategori, string? negeri, string? gps, bool amaran, string? carian,
        CancellationToken ct = default) =>
        http.GetFromJsonAsync<RepositoriTeksi>("api/teksi/kenderaan" + Q(("syarikat", syarikat), ("kategori", kategori), ("negeri", negeri), ("gps", gps),
            ("amaran", amaran ? "true" : null), ("carian", carian)), ct);

    public Task<SenaraiPerjalananSewa?> PerjalananSewaAsync(string modul, DateOnly? dari, DateOnly? hingga, string? syarikat, string? no, string? negeri,
        string? bendera, CancellationToken ct = default) =>
        http.GetFromJsonAsync<SenaraiPerjalananSewa>("api/teksi/perjalanan" + Q(("modul", modul), ("dari", HariQ(dari)), ("hingga", HariQ(hingga)),
            ("syarikat", syarikat), ("no", no), ("negeri", negeri), ("bendera", bendera)), ct);

    public async Task<IReadOnlyList<KategoriTeksi>> KategoriTeksiAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<KategoriTeksi>>("api/teksi/kategori", ct) ?? [];

    public async Task<IReadOnlyList<TarifTeksi>> SenaraiTarifAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<TarifTeksi>>("api/teksi/tarif", ct) ?? [];

    public async Task<AnggaranTambang?> KiraTambangAsync(string kategori, decimal km, int minitMenunggu, string? negeri, DateTimeOffset? masa, CancellationToken ct = default)
    {
        using var res = await http.GetAsync("api/teksi/tarif/kira" + Q(("kategori", kategori), ("km", km.ToString(CultureInfo.InvariantCulture)),
            ("minitMenunggu", minitMenunggu.ToString(CultureInfo.InvariantCulture)), ("negeri", negeri), ("masa", masa?.ToString("O", CultureInfo.InvariantCulture))), ct);
        return res.IsSuccessStatusCode ? await res.Content.ReadFromJsonAsync<AnggaranTambang>(Json, ct) : null;
    }

    public Task<Hasil<JsonElement>> SimpanTarifAsync(TarifMasuk t, CancellationToken ct = default) =>
        HantarAsync<JsonElement>(HttpMethod.Put, "api/teksi/tarif", t, ct);

    public Task<Hasil<bool>> PadamTarifAsync(int id, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Delete, $"api/teksi/tarif/{id}", null, ct);

    public async Task<IReadOnlyList<Kawasan>> SenaraiKawasanAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<Kawasan>>("api/teksi/kawasan", ct) ?? [];

    public Task<LaporanKawasan?> LaporanKawasanAsync(string modul, DateOnly? dari, DateOnly? hingga, string? negeri, CancellationToken ct = default) =>
        http.GetFromJsonAsync<LaporanKawasan>("api/teksi/kawasan/laporan" + Q(("modul", modul), ("dari", HariQ(dari)), ("hingga", HariQ(hingga)), ("negeri", negeri)), ct);

    public async Task<Hasil<HasilImportKawasan>> ImportKawasanAsync(Stream geojson, string? sumber, CancellationToken ct = default)
    {
        using var kandungan = new StreamContent(geojson);
        kandungan.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        using var res = await http.PutAsync("api/pentadbiran/kawasan" + Q(("sumber", sumber)), kandungan, ct);
        if (res.IsSuccessStatusCode) return new Hasil<HasilImportKawasan>(await res.Content.ReadFromJsonAsync<HasilImportKawasan>(Json, ct), []);
        return new Hasil<HasilImportKawasan>(default, await RalatAsync(res, ct));
    }

    public Task<Hasil<bool>> PadamKawasanAsync(string kod, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Delete, $"api/pentadbiran/kawasan/{Uri.EscapeDataString(kod)}", null, ct);

    public async Task<IReadOnlyList<NotifikasiTeksi>> SenaraiNotifikasiTeksiAsync(bool semua, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<NotifikasiTeksi>>("api/teksi/notifikasi" + Q(("semua", semua ? "true" : null)), ct) ?? [];

    public Task<Hasil<JsonElement>> HantarNotifikasiTeksiAsync(string noPendaftaran, string mesej, long? amaranId, long? perjalananId, CancellationToken ct = default) =>
        HantarAsync<JsonElement>(HttpMethod.Post, "api/teksi/notifikasi", new { noPendaftaran, mesej, amaranId, perjalananId }, ct);

    public Task<Hasil<bool>> AkuiNotifikasiTeksiAsync(long id, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Post, $"api/teksi/notifikasi/{id}/akui", null, ct);

    public Task<RepositoriEhailing?> RepositoriEhailingAsync(string? syarikat, string? evp, string? psv, string? carian, CancellationToken ct = default) =>
        http.GetFromJsonAsync<RepositoriEhailing>("api/ehailing/pemandu" + Q(("syarikat", syarikat), ("evp", evp), ("psv", psv), ("carian", carian)), ct);

    public async Task<IReadOnlyList<PlatformEhailing>> SenaraiPlatformAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<PlatformEhailing>>("api/ehailing/platform", ct) ?? [];

    public Task<Hasil<JsonElement>> SimpanPlatformAsync(PlatformMasuk p, CancellationToken ct = default) =>
        HantarAsync<JsonElement>(HttpMethod.Put, "api/ehailing/platform", p, ct);
}
