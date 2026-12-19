namespace Pmhs.Web;

// ---- Maklumat awam APAD (offices, helplines, FAQ), mirrors Pmhs.Api/Pentadbiran/MaklumatAwamEndpoints ----
public sealed record Pejabat(int Id, string Nama, string Wilayah, string Alamat, string? Telefon, string? Faks, string? WaktuOperasi,
    short Susunan, bool Aktif, string? SumberUrl, DateTimeOffset DikemasKiniPada);

public sealed record PejabatMasuk(string Nama, string Wilayah, string Alamat, string? Telefon, string? Faks, string? WaktuOperasi,
    short Susunan, bool Aktif, string? SumberUrl);

public sealed record TalianAwam(int Id, string Label, string Nilai, string? Pautan, bool DiKaki, short Susunan, bool Aktif, string? SumberUrl,
    DateTimeOffset DikemasKiniPada);

public sealed record TalianAwamMasuk(string Label, string Nilai, string? Pautan, bool DiKaki, short Susunan, bool Aktif, string? SumberUrl);

public sealed record SoalanLazim(int Id, string Kategori, string Soalan, string Jawapan, short Susunan, bool Aktif, string? SumberUrl,
    DateTimeOffset DikemasKiniPada);

public sealed record SoalanLazimMasuk(string Kategori, string Soalan, string Jawapan, short Susunan, bool Aktif, string? SumberUrl);

public sealed record MaklumatAwam(IReadOnlyList<Pejabat> Pejabat, IReadOnlyList<TalianAwam> Talian, IReadOnlyList<SoalanLazim> SoalanLazim)
{
    public static readonly MaklumatAwam Kosong = new([], [], []);
}

public sealed partial class PmhsApiClient
{
    public async Task<MaklumatAwam> MaklumatAwamAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<MaklumatAwam>("api/awam/maklumat", ct) ?? MaklumatAwam.Kosong;

    public async Task<IReadOnlyList<KategoriPermit>> KategoriLesenAwamAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<KategoriPermit>>("api/awam/kategori-lesen", ct) ?? [];

    public async Task<MaklumatAwam> MaklumatAwamPentadbirAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<MaklumatAwam>("api/pentadbiran/maklumat-awam", ct) ?? MaklumatAwam.Kosong;

    public Task<Hasil<bool>> SimpanPejabatAsync(int? id, PejabatMasuk p, CancellationToken ct = default) =>
        id is null ? HantarAsync<bool>(HttpMethod.Post, "api/pentadbiran/pejabat", p, ct)
                   : HantarAsync<bool>(HttpMethod.Put, $"api/pentadbiran/pejabat/{id}", p, ct);

    public Task<Hasil<bool>> SimpanTalianAwamAsync(int? id, TalianAwamMasuk t, CancellationToken ct = default) =>
        id is null ? HantarAsync<bool>(HttpMethod.Post, "api/pentadbiran/talian-awam", t, ct)
                   : HantarAsync<bool>(HttpMethod.Put, $"api/pentadbiran/talian-awam/{id}", t, ct);

    public Task<Hasil<bool>> SimpanSoalanLazimAsync(int? id, SoalanLazimMasuk s, CancellationToken ct = default) =>
        id is null ? HantarAsync<bool>(HttpMethod.Post, "api/pentadbiran/soalan-lazim", s, ct)
                   : HantarAsync<bool>(HttpMethod.Put, $"api/pentadbiran/soalan-lazim/{id}", s, ct);
}
