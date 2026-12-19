using System.Globalization;
using System.Net;
using System.Text.Json;

namespace Pmhs.Web;

// ---- Pengiraan Dana (SF-DANA) and Mod Pelancongan (SF-PEL), mirrors Pmhs.Api/Dana and Pmhs.Api/Pelancongan ----
public sealed record Kontrak(int Id, string NoKontrak, string SyarikatId, string? NamaSyarikat, string Skim, int KadarSenPerKm,
    int SasaranTepatMasaPeratus, int SasaranPatuhPeratus, bool TolakTambang, long? HadBulananSen, DateOnly SahDari, DateOnly? SahHingga,
    bool Aktif, int[] LaluanId, string[] KodLaluan, string AsasKm = "RANCANG", int? PenaltiTepatMasaBp = null, int? PenaltiPatuhBp = null,
    int? PenaltiKpiMaksPeratus = null, int? PenaltiTidakDijalankanSen = null);

/// <summary>Null targets / farebox / penalties = the system parameters (Pentadbiran > Parameter sistem).</summary>
public sealed record KontrakMasuk(string NoKontrak, string SyarikatId, string Skim, int KadarSenPerKm, string[] KodLaluan, DateOnly SahDari,
    DateOnly? SahHingga, int? SasaranTepatMasaPeratus, int? SasaranPatuhPeratus, bool? TolakTambang, long? HadBulananSen, bool Aktif,
    string? AsasKm = null, int? PenaltiTepatMasaBp = null, int? PenaltiPatuhBp = null, int? PenaltiKpiMaksPeratus = null,
    int? PenaltiTidakDijalankanSen = null);

public sealed record TuntutanRingkas(long Id, string NoTuntutan, int KontrakId, string NoKontrak, string SyarikatId, string? NamaSyarikat, string Skim,
    DateOnly Bulan, string Status, int PerjalananDirancang, int PerjalananLayak, decimal? PeratusTepatMasa, decimal? PeratusPatuh, decimal KmLayak,
    long AmaunAsasSen, long AmaunLayakSen, int PertikaianTerbuka, DateTimeOffset? DikiraPada, DateTimeOffset DikemasKiniPada);

public sealed record Tuntutan(long Id, string NoTuntutan, int KontrakId, string NoKontrak, string SyarikatId, string? NamaSyarikat, string Skim,
    DateOnly Bulan, string Status, int KadarSenPerKm, int PerjalananDirancang, int PerjalananDijalankan, int PerjalananTidakDijalankan,
    int PerjalananDibatalkan, int PerjalananLayak, int PerjalananTepatMasa, int PerjalananPatuh, decimal? PeratusTepatMasa, decimal? PeratusPatuh,
    decimal KmLayak, decimal KmSebenar, long Penumpang, long KutipanTambangSen, long AmaunAsasSen, long PenaltiTepatMasaSen, long PenaltiPatuhSen,
    long PenaltiTidakDijalankanSen, long PotonganTambangSen, long PotonganHadSen, long AmaunLayakSen, string Parameter, DateTimeOffset? DikiraPada,
    string? Catatan, string? DihantarOleh, DateTimeOffset? DihantarPada, string? DisahkanOleh, DateTimeOffset? DisahkanPada,
    string? DiluluskanOleh, DateTimeOffset? DiluluskanPada, string? RujukanBayaran, DateTimeOffset? DibayarPada, string DiciptaOleh, DateTimeOffset DiciptaPada);

public sealed record BarisTuntutan(long PerjalananId, DateOnly Tarikh, int LaluanId, string KodLaluan, DateTimeOffset RancangBertolak, string Status,
    bool? TepatMasa, bool? Patuh, decimal KmRancang, decimal KmSebenar, int Penumpang, long KutipanTambangSen, bool DiterimaPertikaian,
    bool Layak, string Sebab, decimal KmLayak);

public sealed record RingkasanLaluanTuntutan(int LaluanId, string KodLaluan, int Dirancang, int Layak, int TidakDijalankan, decimal KmLayak, long KutipanTambangSen);

public sealed record Pertikaian(long Id, long TuntutanId, long? PerjalananId, string Sebab, string Status, string? Keputusan, string DibukaOleh,
    DateTimeOffset DibukaPada, string? DiputuskanOleh, DateTimeOffset? DiputuskanPada);

public sealed record LogStatusTuntutan(DateTimeOffset Masa, string? Daripada, string Kepada, string Oleh, string? Catatan);

public sealed record TuntutanButiran(Tuntutan Tuntutan, IReadOnlyList<RingkasanLaluanTuntutan> Laluan, IReadOnlyList<BarisTuntutan> Baris,
    IReadOnlyList<Pertikaian> Pertikaian, IReadOnlyList<LogStatusTuntutan> Log);

public sealed record LaporanDanaBaris(DateOnly Bulan, string Skim, int Tuntutan, int Dibayar, decimal KmLayak, long AmaunAsasSen, long PenaltiSen,
    long PotonganTambangSen, long AmaunLayakSen, long AmaunDiluluskanSen, long Penumpang, long KutipanTambangSen);

public sealed record LaporanDana(int Tahun, IReadOnlyList<LaporanDanaBaris> Baris);

public sealed record KenderaanPelancongan(string NoPendaftaran, string Kelas, string? NamaKelas, string SyarikatId, string? NamaSyarikat, string? NoLesenTobtab,
    string StatusTobtab, DateOnly? TobtabLuput, Guid? PemanduId, string? NamaPemandu, string? StatusPsv, DateOnly? PsvLuput, double? Latitud,
    double? Longitud, double? KelajuanKmj, DateTimeOffset? MasaKedudukan, string StatusGps, string? NoPermit, DateOnly? PermitLuput,
    string StatusPermit, DateOnly? PuspakomLuput, string StatusPuspakom, int AmaranHariIni, string? AmaranTerakhirJenis, string? AmaranTerakhirMesej,
    long? AmaranTerakhirId);

public sealed record KelasBilangan(string Kod, string Nama, int Bilangan);

public sealed record RingkasanPelancongan(int Jumlah, IReadOnlyList<KelasBilangan> IkutKelas, int GpsAktif, double? PeratusGpsAktif, int TobtabSah, double? PeratusTobtabSah,
    int AmaranHariIni, int KenderaanBeramaran);

public sealed record RepositoriPelancongan(RingkasanPelancongan Ringkasan, IReadOnlyList<KenderaanPelancongan> Kenderaan);

public sealed record LesenTobtab(string SyarikatId, string? NamaSyarikat, int BilanganKenderaan, string? NoLesen, string Status, string? NamaPemegang,
    DateOnly? TarikhLuput, DateTimeOffset? DisemakPada, string? DikemasKiniOleh);

public sealed record NotifikasiPel(long Id, string NoPendaftaran, string SyarikatId, string? NamaSyarikat, string Sasaran, string Mesej, long? AmaranId,
    string? RujukanLuar, string DihantarOleh, DateTimeOffset DihantarPada, string? DiakuiOleh, DateTimeOffset? DiakuiPada);

public sealed record HasilSemakTobtab(int Disemak, IReadOnlyList<string> Gagal);

public sealed partial class PmhsApiClient
{
    // ---- Mod kenderaan dan kategori permit (Modul Pentadbiran, editable master data) ----

    public Task<Hasil<bool>> SimpanModAsync(bool baru, ModKenderaan m, CancellationToken ct = default) =>
        baru ? HantarAsync<bool>(HttpMethod.Post, "api/pentadbiran/mod-kenderaan", m, ct)
             : HantarAsync<bool>(HttpMethod.Put, $"api/pentadbiran/mod-kenderaan/{Uri.EscapeDataString(m.Kod)}", m, ct);

    public Task<Hasil<bool>> SimpanKategoriPermitAsync(bool baru, KategoriPermit k, CancellationToken ct = default) =>
        baru ? HantarAsync<bool>(HttpMethod.Post, "api/pentadbiran/kategori-permit", k, ct)
             : HantarAsync<bool>(HttpMethod.Put, $"api/pentadbiran/kategori-permit/{Uri.EscapeDataString(k.Kod)}", k, ct);

    public Task<Hasil<bool>> PadamKategoriPermitAsync(string kod, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Delete, $"api/pentadbiran/kategori-permit/{Uri.EscapeDataString(kod)}", null, ct);

    // ---- dana ----
    public async Task<IReadOnlyList<Kontrak>> SenaraiKontrakAsync(string? syarikat, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<Kontrak>>("api/dana/kontrak" + Q(("syarikat", syarikat)), ct) ?? [];

    public Task<Hasil<bool>> SimpanKontrakAsync(int? id, KontrakMasuk k, CancellationToken ct = default) =>
        id is null ? HantarAsync<bool>(HttpMethod.Post, "api/dana/kontrak", k, ct) : HantarAsync<bool>(HttpMethod.Put, $"api/dana/kontrak/{id}", k, ct);

    public async Task<IReadOnlyList<TuntutanRingkas>> SenaraiTuntutanAsync(string? syarikat, string? status, int? tahun, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<TuntutanRingkas>>("api/dana/tuntutan" + Q(("syarikat", syarikat), ("status", status),
            ("tahun", tahun?.ToString(CultureInfo.InvariantCulture))), ct) ?? [];

    public async Task<TuntutanButiran?> TuntutanAsync(long id, CancellationToken ct = default)
    {
        using var res = await http.GetAsync($"api/dana/tuntutan/{id}", ct);
        if (res.StatusCode == HttpStatusCode.NotFound) return null;
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<TuntutanButiran>(Json, ct);
    }

    public Task<Hasil<JsonElement>> JanaTuntutanAsync(int kontrakId, string bulan, CancellationToken ct = default) =>
        HantarAsync<JsonElement>(HttpMethod.Post, "api/dana/tuntutan", new { kontrakId, bulan }, ct);

    /// <summary>tindakan: kira, hantar, sahkan, luluskan, kembalikan, bayar.</summary>
    public Task<Hasil<bool>> TindakanTuntutanAsync(long id, string tindakan, object? badan = null, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Post, $"api/dana/tuntutan/{id}/{tindakan}", badan ?? new { }, ct);

    public Task<Hasil<JsonElement>> BukaPertikaianAsync(long id, long? perjalananId, string sebab, CancellationToken ct = default) =>
        HantarAsync<JsonElement>(HttpMethod.Post, $"api/dana/tuntutan/{id}/pertikaian", new { perjalananId, sebab }, ct);

    public Task<Hasil<bool>> PutusPertikaianAsync(long id, bool terima, string keputusan, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Post, $"api/dana/pertikaian/{id}/putus", new { terima, keputusan }, ct);

    public Task<LaporanDana?> LaporanDanaAsync(int tahun, string? syarikat, CancellationToken ct = default) =>
        http.GetFromJsonAsync<LaporanDana>("api/dana/laporan" + Q(("tahun", tahun.ToString(CultureInfo.InvariantCulture)), ("syarikat", syarikat)), ct);

    // ---- pelancongan ----
    public Task<RepositoriPelancongan?> RepositoriPelanconganAsync(string? syarikat, string? kelas, string? tobtab, string? gps, bool amaran, string? carian,
        CancellationToken ct = default) =>
        http.GetFromJsonAsync<RepositoriPelancongan>("api/pelancongan/kenderaan" + Q(("syarikat", syarikat), ("kelas", kelas), ("tobtab", tobtab),
            ("gps", gps), ("amaran", amaran ? "true" : null), ("carian", carian)), ct);

    public async Task<IReadOnlyList<LesenTobtab>> SenaraiTobtabAsync(string? syarikat, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<LesenTobtab>>("api/pelancongan/tobtab" + Q(("syarikat", syarikat)), ct) ?? [];

    public Task<Hasil<JsonElement>> SimpanTobtabAsync(string syarikat, string noLesen, CancellationToken ct = default) =>
        HantarAsync<JsonElement>(HttpMethod.Put, $"api/pelancongan/tobtab/{Uri.EscapeDataString(syarikat)}", new { noLesen }, ct);

    public Task<Hasil<HasilSemakTobtab>> SemakTobtabAsync(string? syarikat, CancellationToken ct = default) =>
        HantarAsync<HasilSemakTobtab>(HttpMethod.Post, "api/pelancongan/tobtab/semak" + Q(("syarikat", syarikat)), null, ct);

    public async Task<IReadOnlyList<NotifikasiPel>> SenaraiNotifikasiPelAsync(bool semua, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<NotifikasiPel>>("api/pelancongan/notifikasi" + Q(("semua", semua ? "true" : null)), ct) ?? [];

    public Task<Hasil<JsonElement>> HantarNotifikasiPelAsync(string noPendaftaran, string sasaran, string mesej, long? amaranId, CancellationToken ct = default) =>
        HantarAsync<JsonElement>(HttpMethod.Post, "api/pelancongan/notifikasi", new { noPendaftaran, sasaran, mesej, amaranId }, ct);

    public Task<Hasil<bool>> AkuiNotifikasiPelAsync(long id, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Post, $"api/pelancongan/notifikasi/{id}/akui", null, ct);
}
