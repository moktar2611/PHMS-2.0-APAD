using System.Globalization;
using System.Net;
using System.Text.Json;

namespace Pmhs.Web;

// ---- Pelepasan & Kredit Karbon, mirrors Pmhs.Api/Karbon ----
public sealed record JenisTenaga(string Kod, string Nama, string Unit, decimal KgCo2ePerUnit, string? Keterangan, string? Sumber, bool Aktif, int Susunan,
    DateTimeOffset DikemasKiniPada, string DikemasKiniOleh);

public sealed record JenisTenagaMasuk(string Kod, string Nama, string Unit, decimal KgCo2ePerUnit, string? Keterangan, string? Sumber, bool Aktif, int Susunan);

public sealed record FaktorMod(string ModKod, string? NamaMod, string JenisTenaga, string? NamaTenaga, string? Unit, decimal PenggunaanPer100Km, decimal GPerKm,
    bool GarisDasar, DateTimeOffset DikemasKiniPada, string DikemasKiniOleh);

public sealed record FaktorKarbon(IReadOnlyList<JenisTenaga> JenisTenaga, IReadOnlyList<FaktorMod> Faktor);

public sealed record JumlahKarbon(int Kenderaan, decimal Km, decimal KgCo2e, decimal KgCo2eDasar, decimal KgPenjimatan, decimal? GPerKm, int KenderaanTanpaFaktor);

public sealed record PecahanKarbon(string Kod, string? Nama, int Kenderaan, decimal Km, decimal KgCo2e, decimal KgCo2eDasar, decimal KgPenjimatan, decimal? GPerKm);

public sealed record TitikKarbon(DateOnly Tarikh, decimal Km, decimal KgCo2e, decimal KgCo2eDasar);

public sealed record RingkasanKarbon(DateOnly Bulan, string? Syarikat, JumlahKarbon Jumlah, IReadOnlyList<PecahanKarbon> IkutMod,
    IReadOnlyList<PecahanKarbon> IkutTenaga, IReadOnlyList<PecahanKarbon> IkutSyarikat, IReadOnlyList<TitikKarbon> Trend,
    IReadOnlyList<TitikKarbon> Harian, int KenderaanBerdaftar, int KenderaanTanpaTenaga, int BakiKredit, int KreditDiterbitkanTahunIni,
    int KreditDitebusTahunIni, decimal HargaRujukanRmPerTan, int PenampanPeratus, DateTimeOffset? DikiraPada);

public sealed record KarbonKenderaan(string NoPendaftaran, string SyarikatId, string? NamaSyarikat, string ModKod, string? JenisTenaga, string? JenisTenagaDaftar,
    int? TahunDibuat, int Hari, decimal Km, decimal KgCo2e, decimal KgCo2eDasar, decimal KgPenjimatan, decimal? GPerKm, bool AdaFaktor);

public sealed record Penyata(long Id, string NoPenyata, string SyarikatId, string? NamaSyarikat, DateOnly Bulan, string Status, int Kenderaan,
    int KenderaanTanpaFaktor, decimal Km, decimal KgCo2e, decimal KgCo2eDasar, decimal KgPenjimatan, int PenampanPeratus, int UnitKredit, int UnitPenampan,
    string? SiriMula, string? SiriAkhir, string Parameter, DateTimeOffset? DikiraPada, string? Catatan, string? DisahkanOleh, DateTimeOffset? DisahkanPada,
    string? DiterbitkanOleh, DateTimeOffset? DiterbitkanPada, string? DibatalkanOleh, DateTimeOffset? DibatalkanPada, string DiciptaOleh, DateTimeOffset DiciptaPada);

public sealed record BarisPenyata(string NoPendaftaran, string ModKod, string? JenisTenaga, int Hari, decimal Km, decimal KgCo2e, decimal KgCo2eDasar,
    decimal KgPenjimatan, bool AdaFaktor);

public sealed record TransaksiKredit(long Id, string SyarikatId, string? NamaSyarikat, string Jenis, int Unit, long? PenyataId, string Rujukan,
    string? PihakLawan, string? Catatan, string Oleh, DateTimeOffset Masa);

public sealed record PenyataButiran(Penyata Penyata, IReadOnlyList<BarisPenyata> Kenderaan, IReadOnlyList<TransaksiKredit> Transaksi);

public sealed record BakiKredit(string SyarikatId, string? NamaSyarikat, int Diterbitkan, int Masuk, int Keluar, int Ditebus, int Dibatalkan, int Baki);

public sealed record AkaunKredit(IReadOnlyList<BakiKredit> Baki, IReadOnlyList<TransaksiKredit> Transaksi, decimal HargaRujukanRmPerTan);

public sealed partial class PmhsApiClient
{
    public async Task<FaktorKarbon> FaktorKarbonAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<FaktorKarbon>("api/karbon/faktor", ct) ?? new FaktorKarbon([], []);

    public Task<Hasil<bool>> SimpanJenisTenagaAsync(JenisTenagaMasuk t, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Put, $"api/pentadbiran/karbon/jenis-tenaga/{Uri.EscapeDataString(t.Kod)}", t, ct);

    public Task<Hasil<bool>> SimpanFaktorKarbonAsync(string mod, string tenaga, decimal penggunaan, bool garisDasar, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Put, $"api/pentadbiran/karbon/faktor/{Uri.EscapeDataString(mod)}/{Uri.EscapeDataString(tenaga)}",
            new { penggunaanPer100Km = penggunaan, garisDasar }, ct);

    public Task<Hasil<bool>> PadamFaktorKarbonAsync(string mod, string tenaga, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Delete, $"api/pentadbiran/karbon/faktor/{Uri.EscapeDataString(mod)}/{Uri.EscapeDataString(tenaga)}", null, ct);

    public Task<RingkasanKarbon?> RingkasanKarbonAsync(string? bulan, string? syarikat, CancellationToken ct = default) =>
        http.GetFromJsonAsync<RingkasanKarbon>("api/karbon/ringkasan" + Q(("bulan", bulan), ("syarikat", syarikat)), ct);

    public async Task<IReadOnlyList<KarbonKenderaan>> KarbonKenderaanAsync(string? bulan, string? syarikat, string? mod, string? tenaga, string? carian,
        CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<KarbonKenderaan>>("api/karbon/kenderaan" + Q(("bulan", bulan), ("syarikat", syarikat), ("mod", mod),
            ("tenaga", tenaga), ("carian", carian)), ct) ?? [];

    public Task<Hasil<JsonElement>> KiraSemulaKarbonAsync(DateOnly dari, DateOnly hingga, CancellationToken ct = default) =>
        HantarAsync<JsonElement>(HttpMethod.Post, "api/karbon/kira-semula", new { dari, hingga }, ct);

    public async Task<IReadOnlyList<Penyata>> SenaraiPenyataAsync(string? syarikat, string? status, int? tahun, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<Penyata>>("api/karbon/penyata" + Q(("syarikat", syarikat), ("status", status),
            ("tahun", tahun?.ToString(CultureInfo.InvariantCulture))), ct) ?? [];

    public async Task<PenyataButiran?> PenyataAsync(long id, CancellationToken ct = default)
    {
        using var res = await http.GetAsync($"api/karbon/penyata/{id}", ct);
        if (res.StatusCode == HttpStatusCode.NotFound) return null;
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<PenyataButiran>(Json, ct);
    }

    public Task<Hasil<JsonElement>> JanaPenyataAsync(string bulan, string? syarikatId, CancellationToken ct = default) =>
        HantarAsync<JsonElement>(HttpMethod.Post, "api/karbon/penyata", new { bulan, syarikatId }, ct);

    /// <summary>tindakan: kira, sahkan, terbitkan, batal.</summary>
    public Task<Hasil<bool>> TindakanPenyataAsync(long id, string tindakan, string? catatan, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Post, $"api/karbon/penyata/{id}/{tindakan}", new { catatan }, ct);

    public Task<AkaunKredit?> AkaunKreditAsync(string? syarikat, CancellationToken ct = default) =>
        http.GetFromJsonAsync<AkaunKredit>("api/karbon/kredit" + Q(("syarikat", syarikat)), ct);

    public Task<Hasil<JsonElement>> PindahKreditAsync(string? dari, string kepada, int unit, string? catatan, CancellationToken ct = default) =>
        HantarAsync<JsonElement>(HttpMethod.Post, "api/karbon/kredit/pindah", new { dari, kepada, unit, catatan }, ct);

    public Task<Hasil<JsonElement>> TebusKreditAsync(string? syarikatId, int unit, string tujuan, CancellationToken ct = default) =>
        HantarAsync<JsonElement>(HttpMethod.Post, "api/karbon/kredit/tebus", new { syarikatId, unit, tujuan }, ct);
}
