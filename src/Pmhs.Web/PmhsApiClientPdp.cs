using System.Globalization;
using System.Net;
using System.Text.Json;

namespace Pmhs.Web;

// ---- Pangkalan Data Pemandu (SF-PDP), mirrors Pmhs.Api/Pemandu/Model.cs ----
public sealed record Lesen(string Jenis, string Kelas, DateOnly? TarikhLuput, string Status, string Sumber, DateTimeOffset DikemasKiniPada);

public sealed record RekodPemandu(long Id, string Jenis, string Sumber, DateOnly Tarikh, string? Rujukan, string Keputusan, string? Keterangan,
    DateTimeOffset DiciptaPada, string DiciptaOleh);

public sealed record Penugasan(long Id, Guid PemanduId, string? NamaPemandu, string NoPendaftaran, string SyarikatId,
    DateTimeOffset Mula, DateTimeOffset? Tamat, string DiciptaOleh);

public sealed record StatusLesen(string Status, DateOnly? TarikhLuput);

public sealed record Prestasi(int Skor, string KategoriRisiko, int TetingkapHari, Dictionary<string, int> AmaranMengikutJenis,
    int AduanBerasas, int SamanBelumSelesai, int Hentaman);

public sealed record RingkasanPemandu(Guid Id, string Nama, string NoKpBertopeng, string? SyarikatId, string? NamaSyarikat, string Status,
    StatusLesen? LesenPsv, StatusLesen? LesenGdl, string StatusSaringan, DateOnly? TarikhSaringan,
    Prestasi Prestasi, DateTimeOffset? AgensiDisemakPada, IReadOnlyList<string> AgensiGagal);

public sealed record AduanRingkas(long Id, string NoRujukan, string Kategori, string Status, bool? Berasas, Guid? PemanduId, string? NamaPemandu,
    string? SyarikatId, string? NoPendaftaran, DateTimeOffset DiciptaPada, DateTimeOffset DikemasKiniPada);

public sealed record ProfilPemandu(Guid Id, string NoKp, string Nama, string? NoTelefon, string? SyarikatId, string? NamaSyarikat, string Status, string KodQr,
    DateTimeOffset? AgensiDisemakPada, DateTimeOffset DiciptaPada, string DiciptaOleh,
    IReadOnlyList<Lesen> Lesen, IReadOnlyList<RekodPemandu> Rekod, IReadOnlyList<Penugasan> Penugasan,
    IReadOnlyList<AduanRingkas> Aduan, RingkasanPemandu Ringkasan);

public sealed record PemanduSenarai(Guid Id, string NoKp, string Nama, string? SyarikatId, string? NamaSyarikat, string Status,
    string? StatusPsv, DateOnly? PsvLuput, string? KenderaanSemasa, DateTimeOffset? AgensiDisemakPada);

public sealed record HalamanPemandu(int Halaman, bool AdaSeterusnya, IReadOnlyList<PemanduSenarai> Pemandu);

public sealed record PemanduMasuk(string NoKp, string Nama, string? NoTelefon, string? SyarikatId, string Status);

public sealed record PemanduPengendaliMasuk(string NoKp, string Nama, string? NoTelefon);

public sealed record RekodDisiplinMasuk(DateOnly Tarikh, string Keputusan, string? Keterangan, string? Rujukan);

public sealed record PenugasanMasuk(Guid PemanduId, string NoPendaftaran);

public sealed record HasilSegerak(DateTimeOffset? AgensiDisemakPada, IReadOnlyList<string> AgensiGagal);

public sealed record PemanduSaya(RingkasanPemandu Ringkasan, string NoKp, IReadOnlyList<Penugasan> Penugasan);

public sealed record CarianMasuk(string NoKp, string Tujuan, bool Akuan);

public sealed record HasilCarian(long CarianId, bool Dijumpai, int CajSen, bool CajBaharu, DateTimeOffset BolehDilihatHingga, RingkasanPemandu? Ringkasan);

public sealed record CarianSejarah(long Id, DateTimeOffset Masa, string Pengguna, string Tujuan, Guid? PemanduId, string? NamaPemandu,
    string? NoKpBertopeng, int CajSen, string? NoBil);

public sealed record Bil(long Id, string NoBil, string SyarikatId, string? NamaSyarikat, DateOnly Bulan, int BilanganCarian, int JumlahSen,
    string Status, string? RujukanGerbang, string? RujukanBayaran, DateTimeOffset DijanaPada, string DijanaOleh, DateTimeOffset? DibayarPada);

public sealed record JumlahBelumDibil(int Bilangan, int JumlahSen);

public sealed record BilSaya(IReadOnlyList<Bil> Bil, JumlahBelumDibil BelumDibil);

public sealed record BelumDibil(string SyarikatId, string Bulan, int Bilangan, int JumlahSen);

public sealed record SenaraiBil(IReadOnlyList<Bil> Bil, IReadOnlyList<BelumDibil> BelumDibil);

public sealed record HasilJanaBil(int BilDijana, IReadOnlyList<Bil> Bil, IReadOnlyList<string> GerbangGagal);

public sealed record PenilaianRingkas(double Purata, int Bilangan);

public sealed record PemanduAwam(string Nama, string Status, string? NamaSyarikat, string? SyarikatId, StatusLesen? LesenPsv, StatusLesen? LesenGdl,
    int Skor, string KategoriRisiko, int TetingkapHari, int AduanBerasas, int Hentaman, PenilaianRingkas? PenilaianSyarikat, DateTimeOffset? DisemakPada);

public sealed record AduanAwamMasuk(string? KodQr, string? NoPendaftaran, string Kategori, string Keterangan, DateTimeOffset? MasaKejadian,
    string? LokasiKejadian, string? NamaPengadu, string? TelefonPengadu, string? EmelPengadu, string? Bukti = null);

public sealed record AduanDiterima(string NoRujukan);

public sealed record StatusAduanAwam(string NoRujukan, string Kategori, string Status, DateTimeOffset DiciptaPada, DateTimeOffset DikemasKiniPada, string? CatatanPegawai);

public sealed record PenilaianMasuk(string? KodQr, string? SyarikatId, int Bintang, string? Ulasan, string? Bukti = null);

public sealed record Pengumuman(int Id, string Tajuk, string Isi, DateTimeOffset Mula, DateTimeOffset? Tamat, bool Aktif, DateTimeOffset DikemasKiniPada);

public sealed record PengumumanMasuk(string Tajuk, string Isi, DateTimeOffset? Mula, DateTimeOffset? Tamat, bool Aktif);

public sealed record AduanPenuh(long Id, string NoRujukan, string Kategori, string Keterangan, string Status, bool? Berasas,
    Guid? PemanduId, string? NamaPemandu, string? SyarikatId, string? NamaSyarikat, string? NoPendaftaran,
    DateTimeOffset? MasaKejadian, string? LokasiKejadian, string? NamaPengadu, string? TelefonPengadu, string? EmelPengadu,
    string? CatatanPegawai, string? DitugaskanKepada, DateTimeOffset DiciptaPada, DateTimeOffset DikemasKiniPada, string? DikemasKiniOleh);

public sealed record HalamanAduan(int Halaman, bool AdaSeterusnya, IReadOnlyList<AduanRingkas> Aduan);

public sealed record KemasKiniAduanMasuk(string Status, bool? Berasas, string? CatatanPegawai, string? DitugaskanKepada);

public sealed record StatusIntegrasi(string Arah, string Sistem, string? Nama, bool? Stub, DateTimeOffset? PanggilanTerakhir, DateTimeOffset? BerjayaTerakhir,
    string? RalatTerakhir, int Panggilan24j, int Gagal24j, int? PurataMs24j);

public sealed record HasilUjiCapaian(string Sistem, bool Berjaya, int TempohMs, string? Ralat);

public sealed partial class PmhsApiClient
{
    private static string Inv(int n) => n.ToString(CultureInfo.InvariantCulture);

    private async Task<T?> DapatkanAtauNullAsync<T>(string laluan, CancellationToken ct)
    {
        using var res = await http.GetAsync(laluan, ct);
        if (res.StatusCode is HttpStatusCode.NotFound) return default;
        if (res.StatusCode == HttpStatusCode.Unauthorized) throw new HttpRequestException("Unauthorized", null, res.StatusCode);
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<T>(JsonSerializerOptions.Web, ct);
    }

    // ---- Repository (APAD) ----
    public Task<HalamanPemandu?> SenaraiPemanduAsync(string? carian, string? syarikat, string? status, int halaman, CancellationToken ct = default) =>
        http.GetFromJsonAsync<HalamanPemandu>("api/pemandu" + Q(("carian", carian), ("syarikat", syarikat), ("status", status), ("halaman", Inv(halaman))), ct);

    public Task<ProfilPemandu?> ProfilPemanduAsync(Guid id, CancellationToken ct = default) => DapatkanAtauNullAsync<ProfilPemandu>($"api/pemandu/{id}", ct);

    public Task<Hasil<JsonElement>> CiptaPemanduAsync(PemanduMasuk p, CancellationToken ct = default) => HantarAsync<JsonElement>(HttpMethod.Post, "api/pemandu", p, ct);

    public Task<Hasil<bool>> KemasKiniPemanduAsync(Guid id, PemanduMasuk p, CancellationToken ct = default) => HantarAsync<bool>(HttpMethod.Put, $"api/pemandu/{id}", p, ct);

    public Task<Hasil<HasilSegerak>> SegerakPemanduAsync(Guid id, CancellationToken ct = default) => HantarAsync<HasilSegerak>(HttpMethod.Post, $"api/pemandu/{id}/segerak", null, ct);

    public Task<Hasil<bool>> KodQrBaharuAsync(Guid id, CancellationToken ct = default) => HantarAsync<bool>(HttpMethod.Post, $"api/pemandu/{id}/kod-qr", null, ct);

    public Task<Hasil<bool>> TambahDisiplinAsync(Guid id, RekodDisiplinMasuk r, CancellationToken ct = default) => HantarAsync<bool>(HttpMethod.Post, $"api/pemandu/{id}/rekod", r, ct);

    public Task<Hasil<bool>> TugaskanAsync(PenugasanMasuk p, CancellationToken ct = default) => HantarAsync<bool>(HttpMethod.Post, "api/penugasan", p, ct);

    public Task<Hasil<bool>> TamatTugasAsync(long id, CancellationToken ct = default) => HantarAsync<bool>(HttpMethod.Post, $"api/penugasan/{id}/tamat", null, ct);

    // ---- Modul Pengendali ----
    public async Task<IReadOnlyList<PemanduSenarai>> PemanduSyarikatSayaAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<PemanduSenarai>>("api/pengendali/pemandu", ct) ?? [];

    public Task<PemanduSaya?> PemanduSayaAsync(Guid id, CancellationToken ct = default) => DapatkanAtauNullAsync<PemanduSaya>($"api/pengendali/pemandu/{id}", ct);

    public Task<Hasil<JsonElement>> DaftarPemanduSayaAsync(PemanduPengendaliMasuk p, CancellationToken ct = default) =>
        HantarAsync<JsonElement>(HttpMethod.Post, "api/pengendali/pemandu", p, ct);

    public Task<Hasil<bool>> LepasPemanduAsync(Guid id, CancellationToken ct = default) => HantarAsync<bool>(HttpMethod.Post, $"api/pengendali/pemandu/{id}/lepas", null, ct);

    public Task<Hasil<HasilCarian>> CariPemanduAsync(CarianMasuk c, CancellationToken ct = default) => HantarAsync<HasilCarian>(HttpMethod.Post, "api/pengendali/carian", c, ct);

    public async Task<Hasil<HasilCarian>> LihatCarianAsync(long id, CancellationToken ct = default)
    {
        using var res = await http.GetAsync($"api/pengendali/carian/{id}", ct);
        if (res.IsSuccessStatusCode) return new Hasil<HasilCarian>(await res.Content.ReadFromJsonAsync<HasilCarian>(JsonSerializerOptions.Web, ct), []);
        return new Hasil<HasilCarian>(null, await RalatAsync(res, ct));
    }

    public async Task<IReadOnlyList<CarianSejarah>> SejarahCarianAsync(string? bulan, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<CarianSejarah>>("api/pengendali/carian" + Q(("bulan", bulan)), ct) ?? [];

    public Task<BilSaya?> BilSayaAsync(CancellationToken ct = default) => http.GetFromJsonAsync<BilSaya>("api/pengendali/bil", ct);

    public async Task<IReadOnlyList<AduanRingkas>> AduanSyarikatSayaAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<AduanRingkas>>("api/pengendali/aduan", ct) ?? [];

    // ---- Modul Awam (anonymous) ----
    public Task<PemanduAwam?> SemakPemanduAwamAsync(string kodQr, CancellationToken ct = default) =>
        DapatkanAtauNullAsync<PemanduAwam>($"api/awam/pemandu/{Uri.EscapeDataString(kodQr)}", ct);

    public Task<Hasil<AduanDiterima>> HantarAduanAsync(AduanAwamMasuk a, CancellationToken ct = default) => HantarAsync<AduanDiterima>(HttpMethod.Post, "api/awam/aduan", a, ct);

    public Task<StatusAduanAwam?> StatusAduanAsync(string noRujukan, CancellationToken ct = default) =>
        DapatkanAtauNullAsync<StatusAduanAwam>($"api/awam/aduan/{Uri.EscapeDataString(noRujukan)}", ct);

    public Task<Hasil<bool>> HantarPenilaianAsync(PenilaianMasuk p, CancellationToken ct = default) => HantarAsync<bool>(HttpMethod.Post, "api/awam/penilaian", p, ct);

    public async Task<IReadOnlyList<Pengumuman>> PengumumanAwamAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<Pengumuman>>("api/awam/pengumuman", ct) ?? [];

    // ---- Aduan (officers) ----
    public Task<HalamanAduan?> SenaraiAduanAsync(string? status, string? carian, int halaman, CancellationToken ct = default) =>
        http.GetFromJsonAsync<HalamanAduan>("api/aduan" + Q(("status", status), ("carian", carian), ("halaman", Inv(halaman))), ct);

    public Task<AduanPenuh?> AduanAsync(long id, CancellationToken ct = default) => DapatkanAtauNullAsync<AduanPenuh>($"api/aduan/{id}", ct);

    public Task<Hasil<bool>> KemasKiniAduanAsync(long id, KemasKiniAduanMasuk a, CancellationToken ct = default) => HantarAsync<bool>(HttpMethod.Put, $"api/aduan/{id}", a, ct);

    // ---- Pentadbiran PDP ----
    public Task<SenaraiBil?> SenaraiBilAsync(string? bulan, CancellationToken ct = default) =>
        http.GetFromJsonAsync<SenaraiBil>("api/pentadbiran/bil" + Q(("bulan", bulan)), ct);

    public Task<Hasil<HasilJanaBil>> JanaBilAsync(string bulan, CancellationToken ct = default) =>
        HantarAsync<HasilJanaBil>(HttpMethod.Post, "api/pentadbiran/bil/jana", new { bulan }, ct);

    public Task<Hasil<bool>> TandaBilDibayarAsync(long id, string rujukan, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Post, $"api/pentadbiran/bil/{id}/bayar", new { rujukanBayaran = rujukan }, ct);

    public Task<Hasil<bool>> BatalBilAsync(long id, CancellationToken ct = default) => HantarAsync<bool>(HttpMethod.Post, $"api/pentadbiran/bil/{id}/batal", null, ct);

    public async Task<IReadOnlyList<Pengumuman>> SenaraiPengumumanAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<Pengumuman>>("api/pentadbiran/pengumuman", ct) ?? [];

    public Task<Hasil<bool>> SimpanPengumumanAsync(int? id, PengumumanMasuk p, CancellationToken ct = default) =>
        id is null ? HantarAsync<bool>(HttpMethod.Post, "api/pentadbiran/pengumuman", p, ct) : HantarAsync<bool>(HttpMethod.Put, $"api/pentadbiran/pengumuman/{id}", p, ct);

    public async Task<IReadOnlyList<StatusIntegrasi>> StatusIntegrasiAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<StatusIntegrasi>>("api/pentadbiran/integrasi", ct) ?? [];

    public Task<Hasil<HasilUjiCapaian>> UjiCapaianAsync(string sistem, CancellationToken ct = default) =>
        HantarAsync<HasilUjiCapaian>(HttpMethod.Post, $"api/pentadbiran/integrasi/{Uri.EscapeDataString(sistem)}/uji", null, ct);
}
