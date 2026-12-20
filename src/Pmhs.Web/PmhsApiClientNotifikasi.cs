namespace Pmhs.Web;

// ---- In-app notifications, mirrors Pmhs.Api/Notifikasi/NotifikasiEndpoints ----
public sealed record ItemNotifikasi(long Id, string Jenis, string NamaJenis, string Modul, string Tahap, string Tajuk, string Isi,
    string? Pautan, DateTimeOffset DiciptaPada, bool Dibaca);

public sealed record SenaraiNotifikasi(int BelumDibaca, long TerkiniId, int SelangSaat, IReadOnlyList<ItemNotifikasi> Item)
{
    public static readonly SenaraiNotifikasi Kosong = new(0, 0, 15, []);
}

public sealed record JenisNotifikasi(string Kod, string Modul, string Nama, string Keterangan, bool Aktif, string[] Peranan,
    string[] PerananDibenarkan, string Tahap, string? TahapMinimum, string TajukTemplat, string IsiTemplat, string PembolehUbah,
    string? PautanPegawai, string? PautanPengendali, DateTimeOffset DikemasKiniPada, string DikemasKiniOleh, bool Emel = false);

public sealed record JenisNotifikasiMasuk(bool Aktif, string[] Peranan, string Tahap, string? TahapMinimum, string TajukTemplat, string IsiTemplat, bool? Emel = null);

public sealed record PengumumanDalamanMasuk(string Tajuk, string Isi, string[] Peranan, string? SyarikatId, string Tahap);

public sealed record NotifikasiDihantar(long Id, string Jenis, string NamaJenis, string Tahap, string Tajuk, string[] Peranan, string? SyarikatId,
    DateTimeOffset DiciptaPada, string DiciptaOleh, long Dibaca);

public sealed partial class PmhsApiClient
{
    public async Task<SenaraiNotifikasi> NotifikasiAsync(int had, long? sebelum, bool belumDibaca, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<SenaraiNotifikasi>("api/notifikasi" + Q(("had", had.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            ("sebelum", sebelum?.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("belumDibaca", belumDibaca ? "true" : null)), ct)
        ?? SenaraiNotifikasi.Kosong;

    public Task<Hasil<bool>> TandaNotifikasiDibacaAsync(long id, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Post, $"api/notifikasi/{id}/dibaca", null, ct);

    public Task<Hasil<bool>> TandaSemuaNotifikasiDibacaAsync(CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Post, "api/notifikasi/dibaca-semua", null, ct);

    public async Task<IReadOnlyList<JenisNotifikasi>> SenaraiJenisNotifikasiAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<JenisNotifikasi>>("api/pentadbiran/notifikasi/jenis", ct) ?? [];

    public Task<Hasil<bool>> SimpanJenisNotifikasiAsync(string kod, JenisNotifikasiMasuk j, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Put, $"api/pentadbiran/notifikasi/jenis/{Uri.EscapeDataString(kod)}", j, ct);

    public Task<Hasil<bool>> HantarPengumumanDalamanAsync(PengumumanDalamanMasuk p, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Post, "api/pentadbiran/notifikasi/pengumuman", p, ct);

    public async Task<IReadOnlyList<NotifikasiDihantar>> NotifikasiTerkiniAsync(string? jenis, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<NotifikasiDihantar>>("api/pentadbiran/notifikasi/terkini" + Q(("jenis", jenis)), ct) ?? [];
}
