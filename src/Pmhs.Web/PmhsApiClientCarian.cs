using System.Net.Http.Json;

namespace Pmhs.Web;

public sealed record HasilCarianSistem(string Rujukan, string Tajuk, string? Keterangan, string? SyarikatId);

public sealed record KumpulanCarianSistem(string Kod, IReadOnlyList<HasilCarianSistem> Hasil, bool Lebih);

public sealed record JawapanCarianSistem(string Q, int AksaraMinimum, IReadOnlyList<KumpulanCarianSistem> Kumpulan);

public sealed record KeutamaanNotifikasi(string Jenis, string Modul, string Nama, string Keterangan, string Tahap, bool EmelDihantar,
    bool DalamAplikasi, bool Emel, bool BolehSenyap);

public sealed record KeutamaanMasuk(string Jenis, bool DalamAplikasi, bool Emel);

public sealed partial class PmhsApiClient
{
    public Task<JawapanCarianSistem?> CarianAsync(string q, CancellationToken ct = default) =>
        http.GetFromJsonAsync<JawapanCarianSistem>("api/carian" + Q(("q", q)), Json, ct);

    public async Task<IReadOnlyList<KeutamaanNotifikasi>> KeutamaanNotifikasiAsync(CancellationToken ct = default) =>
        await http.GetFromJsonAsync<List<KeutamaanNotifikasi>>("api/notifikasi/keutamaan", Json, ct) ?? [];

    public Task<Hasil<List<KeutamaanNotifikasi>>> SimpanKeutamaanNotifikasiAsync(IReadOnlyList<KeutamaanMasuk> k, CancellationToken ct = default) =>
        HantarAsync<List<KeutamaanNotifikasi>>(HttpMethod.Put, "api/notifikasi/keutamaan", k, ct);
}
