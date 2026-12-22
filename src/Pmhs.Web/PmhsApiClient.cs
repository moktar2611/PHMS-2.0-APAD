using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;

namespace Pmhs.Web;

public sealed record ProfilSaya(string? Nama, IReadOnlyList<string> Peranan, string? SyarikatId);

public sealed record KedudukanTerkini(
    string NoPendaftaran, string SyarikatId, DateTimeOffset Masa, double Latitud, double Longitud, float? KelajuanKmj);

// ---- Dashboard ----
public sealed record KenderaanPapan(
    string NoPendaftaran, string SyarikatId, string? NamaSyarikat, string? ModKod, bool Berdaftar,
    DateTimeOffset? Masa, double? Latitud, double? Longitud, float? KelajuanKmj, string Status, int AmaranAktif);

public sealed record Ringkasan(
    int JumlahKenderaan, int Bergerak, int Berhenti, int TiadaIsyarat, int TidakBerdaftar, int AmaranBelumDiakui, int Syarikat, int MinitAktif);

public sealed record Amaran(
    long Id, DateTimeOffset Masa, string NoPendaftaran, string SyarikatId, string Jenis, string Tahap, string Mesej,
    double? Latitud, double? Longitud, float? Nilai, float? Had, DateTimeOffset? DiakuiPada, string? DiakuiOleh,
    string Sumber = "PMHS", long? RakamanId = null);

public sealed record PapanPemukaData(DateTimeOffset Masa, Ringkasan Ringkasan, IReadOnlyList<KenderaanPapan> Kenderaan, IReadOnlyList<Amaran> Amaran,
    int SelangSaat = 30);

// ---- Pentadbiran ----
public sealed record Pengguna(
    string Id, string NamaPengguna, string? NamaPertama, string? NamaAkhir, string? Emel, bool Aktif,
    string? SyarikatId, IReadOnlyList<string> Peranan, bool Ada2Fa, IReadOnlyList<string> TindakanWajib, DateTimeOffset? DiciptaPada);

public sealed record PenggunaMasuk(string NamaPengguna, string NamaPertama, string NamaAkhir, string Emel, string? SyarikatId, string[] Peranan, bool Aktif);

public sealed record HalamanPengguna(int Halaman, bool AdaSeterusnya, IReadOnlyList<Pengguna> Pengguna);

public sealed record PenggunaDicipta(string Id, string KataLaluanSementara);

public sealed record KataLaluanSementara(string KataLaluan);

public sealed record Syarikat(string Id, string Nama, string? NoLesen, bool Aktif, int BilanganKenderaan, DateTimeOffset DiciptaPada, DateTimeOffset DikemasKiniPada);

public sealed record SyarikatMasuk(string Id, string Nama, string? NoLesen, bool Aktif);

public sealed record ModKenderaan(string Kod, string Nama, int HadLajuLalaiKmj, bool Aktif = true, int Susunan = 100);

public sealed record ModKenderaanMasuk(string Kod, string Nama, int HadLajuLalaiKmj, bool Aktif, int Susunan);

public sealed record Kenderaan(string NoPendaftaran, string SyarikatId, string? NamaSyarikat, string ModKod,
    int? HadLajuKmj, int HadLajuBerkesanKmj, bool Aktif, DateTimeOffset DiciptaPada, DateTimeOffset DikemasKiniPada,
    string? KategoriPermit = null, string? NoPermit = null, DateOnly? PermitLuput = null, int? KapasitiPenumpang = null,
    int? BtmKg = null, int? BdmKg = null, DateOnly? PuspakomLuput = null, string? PuspakomKeputusan = null,
    string? JenisTenaga = null, int? TahunDibuat = null);

public sealed record KenderaanMasuk(string NoPendaftaran, string SyarikatId, string ModKod, int? HadLajuKmj, bool Aktif,
    string? KategoriPermit = null, string? NoPermit = null, DateOnly? PermitLuput = null, int? KapasitiPenumpang = null,
    int? BtmKg = null, int? BdmKg = null, DateOnly? PuspakomLuput = null, string? PuspakomKeputusan = null,
    string? JenisTenaga = null, int? TahunDibuat = null);

public sealed record Parameter(string Kunci, int Nilai, int Minimum, int Maksimum, string Unit, string Keterangan,
    DateTimeOffset DikemasKiniPada, string DikemasKiniOleh, int Skala = 0, IReadOnlyDictionary<string, string>? Pilihan = null,
    string? Kumpulan = null, string? NamaKumpulan = null, decimal NilaiPapar = 0, decimal MinimumPapar = 0, decimal MaksimumPapar = 0);

public sealed record KategoriKod(string Kod, string Nama, string? Keterangan, bool BolehTambah);

public sealed record ItemKod(string Kategori, string Kod, string Nama, string? Keterangan, int Susunan, bool Aktif,
    DateTimeOffset DikemasKiniPada, string DikemasKiniOleh);

public sealed record KodMasuk(string Kod, string Nama, string? Keterangan, int Susunan, bool Aktif);

public sealed record RekodAudit(long Id, DateTimeOffset Masa, string Pelaku, string Tindakan, string? Sasaran, string? Butiran, string? AlamatIp);

public sealed record HalamanAudit(int Halaman, bool AdaSeterusnya, IReadOnlyList<RekodAudit> Rekod);

public sealed record PeristiwaLogMasuk(DateTimeOffset Masa, string Jenis, string? IdPengguna, string? NamaPengguna, string? AlamatIp, string? Klien, string? Ralat);

public sealed record HalamanLogMasuk(int Halaman, bool AdaSeterusnya, IReadOnlyList<PeristiwaLogMasuk> Peristiwa);

public sealed record StatusSumber(string Sumber, DateTimeOffset TerakhirDiterima, long RekodSejamLepas, long KenderaanSejamLepas);

public sealed record StatusKerja(string Kod, string Contoh, DateTimeOffset? MulaTerakhir, DateTimeOffset? BerjayaTerakhir,
    DateTimeOffset? GagalTerakhir, string? RalatTerakhir, long BilBerjaya, long BilGagal, int? TempohMs, DateTimeOffset DikemasKiniPada);

public sealed record RekodSandaran(string Jenis, DateTimeOffset Mula, DateTimeOffset Tamat, bool Berjaya, long? SaizBait, string? Label, string? Mesej);

public sealed record StatusSandaran(string? ModArkib, DateTimeOffset? WalTerakhirDiarkib, long WalGagal, DateTimeOffset? WalGagalTerakhir,
    int Replika, double? LewatReplikaSaat, RekodSandaran? PenuhTerakhir, RekodSandaran? SandaranTerakhir, RekodSandaran? UjiPulihTerakhir);

public sealed record StatusEmel(bool Dikonfigurasi, long Menunggu, long Gagal24Jam, long Dihantar24Jam);

public sealed record StatusSistem(DateTimeOffset Masa, bool PangkalanData, bool Keycloak, string? MigrasiTerakhir,
    string? VersiPostgres, string? VersiTimescale, string? VersiPostgis, IReadOnlyList<StatusSumber> SumberTelematik,
    string PerananProses = "", IReadOnlyList<StatusKerja>? Kerja = null, StatusSandaran? Sandaran = null, StatusEmel? Emel = null);

// ---- Telematik Berpusat ----
public sealed record Zon(int Id, string Nama, string Jenis, string[]? ModKod, int? HadLajuKmj, bool Aktif, string GeoJson, double LuasKm2,
    DateTimeOffset DiciptaPada, DateTimeOffset DikemasKiniPada, int? BdmMinimumKg = null, bool MuatanBerbahayaSahaja = false,
    string? WaktuMula = null, string? WaktuTamat = null, short[]? Hari = null, DateOnly? TarikhMula = null, DateOnly? TarikhTamat = null);

public sealed record ZonMasuk(string Nama, string Jenis, string[]? ModKod, int? HadLajuKmj, string GeoJson, bool Aktif,
    int? BdmMinimumKg = null, bool MuatanBerbahayaSahaja = false, string? WaktuMula = null, string? WaktuTamat = null,
    short[]? Hari = null, DateOnly? TarikhMula = null, DateOnly? TarikhTamat = null);

public sealed record Penyedia(string Kod, string Nama, string? KlienId, string? UrlTarik, string? UrlToken, string? KlienTarik, int SelangTarikSaat,
    bool Aktif, DateTimeOffset? TerakhirTarik, DateTimeOffset? TerakhirTarikOk, string? RalatTarik, DateTimeOffset? TerakhirDiterima, long RekodSejamLepas);

public sealed record PenyediaMasuk(string Kod, string Nama, string? KlienId, string? UrlTarik, string? UrlToken, string? KlienTarik, int SelangTarikSaat, bool Aktif);

public sealed record HasilTarik(int Kedudukan, int Peristiwa, int Amaran, int Rakaman, int TidakDikenali);

public sealed record RakamanRingkas(long Id, string NoPendaftaran, string SyarikatId, DateTimeOffset MasaHentaman, string Punca, string? PenyediaKod,
    string? Catatan, string DiciptaOleh, DateTimeOffset DiciptaPada, int BilanganSampel, double? Latitud, double? Longitud);

public sealed record RakamanManualMasuk(string NoPendaftaran, DateTimeOffset MasaHentaman, string? Catatan);

public sealed record IdBaharu(long Id);

public sealed record Sampel(DateTimeOffset Masa, double Latitud, double Longitud, float? KelajuanKmj, float? ArahDarjah,
    float? PecutanX, float? PecutanY, float? PecutanZ, bool? Brek);

public sealed record KenderaanBerdekatan(string NoPendaftaran, string SyarikatId, DateTimeOffset Masa, double Latitud, double Longitud, float? KelajuanKmj, double JarakM);

public sealed record MainSemula(string NoPendaftaran, string? SyarikatId, DateTimeOffset Dari, DateTimeOffset Hingga, DateTimeOffset? MasaHentaman,
    string SumberSampel, IReadOnlyList<Sampel> Sampel, IReadOnlyList<Amaran> Amaran, IReadOnlyList<KenderaanBerdekatan> Berdekatan, RakamanRingkas? Rakaman);

/// <summary>Result of a write call: either success with a value, or the API's validation/problem messages.</summary>
public sealed record Hasil<T>(T? Nilai, IReadOnlyList<string> Ralat)
{
    public bool Berjaya => Ralat.Count == 0;
}

/// <summary>Typed client for Pmhs.Api. Requests carry the signed-in user's Keycloak access token.</summary>
public sealed partial class PmhsApiClient(HttpClient http)
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    public Task<ProfilSaya?> SayaAsync(CancellationToken ct = default) =>
        http.GetFromJsonAsync<ProfilSaya>("api/saya", ct);

    public async Task<IReadOnlyList<KedudukanTerkini>> KedudukanTerkiniAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<KedudukanTerkini>>("api/telematik/kedudukan-terkini", ct) ?? [];

    // ---- Dashboard ----
    public Task<PapanPemukaData?> PapanPemukaAsync(string? syarikat, CancellationToken ct = default) =>
        http.GetFromJsonAsync<PapanPemukaData>("api/papan-pemuka" + Q(("syarikat", syarikat)), ct);

    /// <summary>Raw JSON for the map script, passed through unchanged.</summary>
    public async Task<(HttpStatusCode Status, string Body)> PapanPemukaMentahAsync(string? syarikat, CancellationToken ct = default)
    {
        using var res = await http.GetAsync("api/papan-pemuka" + Q(("syarikat", syarikat)), ct);
        return (res.StatusCode, await res.Content.ReadAsStringAsync(ct));
    }

    public async Task<IReadOnlyList<Amaran>> AmaranAsync(bool semua, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<Amaran>>("api/amaran" + Q(("semua", semua ? "true" : null), ("had", "200")), ct) ?? [];

    public Task<Hasil<bool>> AkuiAmaranAsync(long id, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Post, $"api/amaran/{id}/akui", null, ct);

    // ---- Pengguna ----
    public Task<HalamanPengguna?> SenaraiPenggunaAsync(string? carian, int halaman, CancellationToken ct = default) =>
        http.GetFromJsonAsync<HalamanPengguna>("api/pentadbiran/pengguna" + Q(("carian", carian), ("halaman", halaman.ToString(System.Globalization.CultureInfo.InvariantCulture))), ct);

    public async Task<Pengguna?> PenggunaAsync(string id, CancellationToken ct = default)
    {
        using var res = await http.GetAsync($"api/pentadbiran/pengguna/{Uri.EscapeDataString(id)}", ct);
        if (res.StatusCode == HttpStatusCode.NotFound) return null;
        res.EnsureSuccessStatusCode();
        return await res.Content.ReadFromJsonAsync<Pengguna>(Json, ct);
    }

    public Task<Hasil<PenggunaDicipta>> CiptaPenggunaAsync(PenggunaMasuk p, CancellationToken ct = default) =>
        HantarAsync<PenggunaDicipta>(HttpMethod.Post, "api/pentadbiran/pengguna", p, ct);

    public Task<Hasil<bool>> KemasKiniPenggunaAsync(string id, PenggunaMasuk p, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Put, $"api/pentadbiran/pengguna/{Uri.EscapeDataString(id)}", p, ct);

    public async Task<Hasil<string>> SetSemulaKataLaluanAsync(string id, CancellationToken ct = default)
    {
        var h = await HantarAsync<Dictionary<string, string>>(HttpMethod.Post, $"api/pentadbiran/pengguna/{Uri.EscapeDataString(id)}/set-semula-kata-laluan", null, ct);
        return new Hasil<string>(h.Nilai?.GetValueOrDefault("kataLaluanSementara"), h.Ralat);
    }

    public Task<Hasil<bool>> SetSemula2FaAsync(string id, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Post, $"api/pentadbiran/pengguna/{Uri.EscapeDataString(id)}/set-semula-2fa", null, ct);

    public Task<HalamanLogMasuk?> LogMasukAsync(int halaman, CancellationToken ct = default) =>
        http.GetFromJsonAsync<HalamanLogMasuk>("api/pentadbiran/log-masuk" + Q(("halaman", halaman.ToString(System.Globalization.CultureInfo.InvariantCulture))), ct);

    // ---- Syarikat / kenderaan / parameter ----
    public async Task<IReadOnlyList<Syarikat>> SenaraiSyarikatAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<Syarikat>>("api/pentadbiran/syarikat", ct) ?? [];

    public Task<Hasil<bool>> SimpanSyarikatAsync(bool baru, SyarikatMasuk s, CancellationToken ct = default) =>
        baru
            ? HantarAsync<bool>(HttpMethod.Post, "api/pentadbiran/syarikat", s, ct)
            : HantarAsync<bool>(HttpMethod.Put, $"api/pentadbiran/syarikat/{Uri.EscapeDataString(s.Id)}", s, ct);

    public async Task<IReadOnlyList<ModKenderaan>> SenaraiModAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<ModKenderaan>>("api/pentadbiran/mod-kenderaan", ct) ?? [];

    public async Task<IReadOnlyList<Kenderaan>> SenaraiKenderaanAsync(string? syarikat, string? carian, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<Kenderaan>>("api/pentadbiran/kenderaan" + Q(("syarikat", syarikat), ("carian", carian)), ct) ?? [];

    public Task<Hasil<bool>> SimpanKenderaanAsync(bool baru, KenderaanMasuk k, CancellationToken ct = default) =>
        baru
            ? HantarAsync<bool>(HttpMethod.Post, "api/pentadbiran/kenderaan", k, ct)
            : HantarAsync<bool>(HttpMethod.Put, $"api/pentadbiran/kenderaan/{Uri.EscapeDataString(k.NoPendaftaran)}", k, ct);

    public async Task<IReadOnlyList<Parameter>> SenaraiParameterAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<Parameter>>("api/pentadbiran/parameter", ct) ?? [];

    public Task<Hasil<bool>> SimpanModAsync(bool baru, ModKenderaanMasuk m, CancellationToken ct = default) =>
        baru
            ? HantarAsync<bool>(HttpMethod.Post, "api/pentadbiran/mod-kenderaan", m, ct)
            : HantarAsync<bool>(HttpMethod.Put, $"api/pentadbiran/mod-kenderaan/{Uri.EscapeDataString(m.Kod)}", m, ct);

    public async Task<int> SelangMuatSemulaAsync(CancellationToken ct = default)
    {
        try
        {
            var d = await http.GetFromJsonAsync<Dictionary<string, int>>("api/rujukan/paparan", ct);
            return d?.GetValueOrDefault("selangMuatSemulaSaat", 30) ?? 30;
        }
        catch (HttpRequestException)
        {
            return 30;
        }
    }

    public async Task<IReadOnlyList<ItemKod>> SemuaKodAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<ItemKod>>("api/rujukan/kod", ct) ?? [];

    public async Task<IReadOnlyList<KategoriKod>> SenaraiKategoriKodAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<KategoriKod>>("api/pentadbiran/kategori-kod", ct) ?? [];

    public Task<Hasil<bool>> SimpanKodAsync(string kategori, bool baru, KodMasuk k, CancellationToken ct = default) =>
        baru
            ? HantarAsync<bool>(HttpMethod.Post, $"api/pentadbiran/kod/{Uri.EscapeDataString(kategori)}", k, ct)
            : HantarAsync<bool>(HttpMethod.Put, $"api/pentadbiran/kod/{Uri.EscapeDataString(kategori)}/{Uri.EscapeDataString(k.Kod)}", k, ct);

    public Task<Hasil<bool>> SimpanParameterAsync(string kunci, decimal nilai, CancellationToken ct = default) =>
        HantarAsync<bool>(HttpMethod.Put, $"api/pentadbiran/parameter/{Uri.EscapeDataString(kunci)}", new { nilai }, ct);

    public Task<HalamanAudit?> AuditAsync(string? pelaku, string? tindakan, string? sasaran, int halaman, CancellationToken ct = default) =>
        http.GetFromJsonAsync<HalamanAudit>("api/pentadbiran/audit" + Q(("pelaku", pelaku), ("tindakan", tindakan), ("sasaran", sasaran),
            ("halaman", halaman.ToString(System.Globalization.CultureInfo.InvariantCulture))), ct);

    public Task<StatusSistem?> StatusAsync(CancellationToken ct = default) =>
        http.GetFromJsonAsync<StatusSistem>("api/pentadbiran/status", ct);

    // ---- Telematik Berpusat ----
    public async Task<IReadOnlyList<Zon>> SenaraiZonAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<Zon>>("api/pentadbiran/zon", ct) ?? [];

    public Task<Hasil<bool>> SimpanZonAsync(int? id, ZonMasuk z, CancellationToken ct = default) =>
        id is null
            ? HantarAsync<bool>(HttpMethod.Post, "api/pentadbiran/zon", z, ct)
            : HantarAsync<bool>(HttpMethod.Put, $"api/pentadbiran/zon/{id}", z, ct);

    public async Task<IReadOnlyList<Penyedia>> SenaraiPenyediaAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<Penyedia>>("api/pentadbiran/penyedia", ct) ?? [];

    public Task<Hasil<bool>> SimpanPenyediaAsync(bool baru, PenyediaMasuk p, CancellationToken ct = default) =>
        baru
            ? HantarAsync<bool>(HttpMethod.Post, "api/pentadbiran/penyedia", p, ct)
            : HantarAsync<bool>(HttpMethod.Put, $"api/pentadbiran/penyedia/{Uri.EscapeDataString(p.Kod)}", p, ct);

    public Task<Hasil<HasilTarik>> TarikSekarangAsync(string kod, CancellationToken ct = default) =>
        HantarAsync<HasilTarik>(HttpMethod.Post, $"api/pentadbiran/penyedia/{Uri.EscapeDataString(kod)}/tarik", null, ct);

    public async Task<IReadOnlyList<RakamanRingkas>> SenaraiRakamanAsync(string? syarikat, CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<RakamanRingkas>>("api/telematik/rakaman" + Q(("syarikat", syarikat)), ct) ?? [];

    public Task<Hasil<IdBaharu>> BukaRakamanManualAsync(RakamanManualMasuk r, CancellationToken ct = default) =>
        HantarAsync<IdBaharu>(HttpMethod.Post, "api/telematik/rakaman/manual", r, ct);

    /// <summary>Playback data, or null when not found / not allowed. Validation messages come back in Ralat.</summary>
    public async Task<Hasil<MainSemula>> MainSemulaAsync(string laluan, CancellationToken ct = default)
    {
        using var res = await http.GetAsync(laluan, ct);
        if (res.IsSuccessStatusCode) return new Hasil<MainSemula>(await res.Content.ReadFromJsonAsync<MainSemula>(Json, ct), []);
        if (res.StatusCode == HttpStatusCode.Unauthorized) throw new HttpRequestException("Unauthorized", null, res.StatusCode);
        return new Hasil<MainSemula>(null, await RalatAsync(res, ct));
    }

    /// <summary>Raw JSON for the map scripts (playback, zones), passed through unchanged with the user's token.</summary>
    public async Task<(HttpStatusCode Status, string Body)> MentahAsync(string laluan, CancellationToken ct = default)
    {
        using var res = await http.GetAsync(laluan, ct);
        return (res.StatusCode, await res.Content.ReadAsStringAsync(ct));
    }

    public static string Pertanyaan(params (string Key, string? Value)[] items) => Q(items);

    private async Task<Hasil<T>> HantarAsync<T>(HttpMethod method, string path, object? body, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(method, path);
        if (body is not null) req.Content = JsonContent.Create(body, options: Json);
        using var res = await http.SendAsync(req, ct);

        if (res.IsSuccessStatusCode)
        {
            if (typeof(T) == typeof(bool)) return new Hasil<T>((T)(object)true, []);
            return new Hasil<T>(await res.Content.ReadFromJsonAsync<T>(Json, ct), []);
        }
        if (res.StatusCode == HttpStatusCode.Unauthorized) throw new HttpRequestException("Unauthorized", null, res.StatusCode);
        return new Hasil<T>(default, await RalatAsync(res, ct));
    }

    /// <summary>The API's refusal in the user's language (the API answers in BM).</summary>
    internal static async Task<IReadOnlyList<string>> RalatAsync(HttpResponseMessage res, CancellationToken ct) =>
        [.. (await RalatMsAsync(res, ct)).Select(r => Bahasa.KiniD(r) ?? r)];

    private static async Task<IReadOnlyList<string>> RalatMsAsync(HttpResponseMessage res, CancellationToken ct)
    {
        try
        {
            using var doc = JsonDocument.Parse(await res.Content.ReadAsStringAsync(ct));
            var root = doc.RootElement;
            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
            {
                return errors.EnumerateObject().SelectMany(p => p.Value.EnumerateArray().Select(v => v.GetString() ?? "")).ToList();
            }
            if (root.TryGetProperty("mesej", out var mesej)) return [mesej.GetString() ?? ""];
            if (root.TryGetProperty("title", out var title) && res.StatusCode != HttpStatusCode.NotFound)
            {
                return [root.TryGetProperty("detail", out var detail) && detail.ValueKind == JsonValueKind.String
                    ? $"{title.GetString()}: {detail.GetString()}"
                    : title.GetString() ?? ""];
            }
        }
        catch (JsonException)
        {
            // fall through
        }
        return [res.StatusCode switch
        {
            HttpStatusCode.Forbidden => "Anda tidak mempunyai kebenaran untuk tindakan ini.",
            HttpStatusCode.NotFound => "Rekod tidak dijumpai.",
            _ => $"Permintaan gagal ({(int)res.StatusCode}).",
        }];
    }

    private static string Q(params (string Key, string? Value)[] items)
    {
        var parts = items.Where(i => !string.IsNullOrWhiteSpace(i.Value))
            .Select(i => $"{i.Key}={Uri.EscapeDataString(i.Value!)}").ToList();
        return parts.Count == 0 ? "" : "?" + string.Join('&', parts);
    }
}

/// <summary>
/// Adds the access token saved by the OIDC handler. Works for static server rendering, where
/// HttpContext is available. Token refresh is not handled yet: the cookie lifetime is kept at or
/// below the Keycloak session, and an expired token returns 401 so the page asks the user to sign in again.
/// </summary>
public sealed class AccessTokenHandler(IHttpContextAccessor accessor) : DelegatingHandler
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var context = accessor.HttpContext;
        if (context is not null)
        {
            // Visitor IP for the API's per-IP limit on public endpoints (trusted only with Awam:PercayaPengepalaIpPortal).
            request.Headers.TryAddWithoutValidation("X-Pmhs-Ip-Awam", context.Connection.RemoteIpAddress?.ToString());

            var token = await context.GetTokenAsync("access_token");
            if (!string.IsNullOrEmpty(token))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }
        }
        return await base.SendAsync(request, cancellationToken);
    }
}
