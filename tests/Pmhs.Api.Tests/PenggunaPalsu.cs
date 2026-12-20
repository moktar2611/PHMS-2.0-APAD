using System.Collections.Concurrent;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Tests;

/// <summary>In-memory stand-in for Keycloak's Admin API. The real client is exercised by scripts/ujian_asap_api.sh in CI.</summary>
public sealed class PenggunaPalsu : IPengurusanPengguna
{
    public ConcurrentDictionary<string, Pengguna> Pengguna { get; } = new();
    public ConcurrentDictionary<string, string> KataLaluan { get; } = new();

    public Task<IReadOnlyList<Pengguna>> SenaraiAsync(string? carian, int mula, int had, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Pengguna>>(Pengguna.Values
            .Where(p => carian is null || p.NamaPengguna.Contains(carian, StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p.NamaPengguna, StringComparer.Ordinal).Skip(mula).Take(had).ToList());

    public Task<Pengguna?> DapatkanAsync(string id, CancellationToken ct) => Task.FromResult(Pengguna.GetValueOrDefault(id));

    public Task<IReadOnlyList<Pengguna>> PenggunaPerananAsync(string peranan, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<Pengguna>>(Pengguna.Values.Where(p => p.Peranan.Contains(peranan)).ToList());

    public Task<string> CiptaAsync(PenggunaMasuk p, string kataLaluanSementara, CancellationToken ct)
    {
        if (Pengguna.Values.Any(x => x.NamaPengguna == p.NamaPengguna || x.Emel == p.Emel)) throw new PenggunaSudahWujudException();
        var id = Guid.NewGuid().ToString();
        Pengguna[id] = new Pengguna(id, p.NamaPengguna, p.NamaPertama, p.NamaAkhir, p.Emel, p.Aktif, p.SyarikatId, p.Peranan, false,
            ["CONFIGURE_TOTP", "UPDATE_PASSWORD"], DateTimeOffset.UtcNow);
        KataLaluan[id] = kataLaluanSementara;
        return Task.FromResult(id);
    }

    public Task KemasKiniAsync(string id, PenggunaMasuk p, CancellationToken ct)
    {
        var u = Pengguna.GetValueOrDefault(id) ?? throw new PenggunaTidakDijumpaiException();
        Pengguna[id] = u with { NamaPertama = p.NamaPertama, NamaAkhir = p.NamaAkhir, Emel = p.Emel, Aktif = p.Aktif, SyarikatId = p.SyarikatId, Peranan = p.Peranan };
        return Task.CompletedTask;
    }

    public Task SetSemulaKataLaluanAsync(string id, string kataLaluanSementara, CancellationToken ct)
    {
        KataLaluan[id] = kataLaluanSementara;
        return Task.CompletedTask;
    }

    public Task SetSemula2FaAsync(string id, CancellationToken ct)
    {
        var u = Pengguna.GetValueOrDefault(id) ?? throw new PenggunaTidakDijumpaiException();
        Pengguna[id] = u with { Ada2Fa = false, TindakanWajib = [.. u.TindakanWajib.Append("CONFIGURE_TOTP").Distinct()] };
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<PeristiwaLogMasuk>> PeristiwaLogMasukAsync(int mula, int had, CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<PeristiwaLogMasuk>>([]);

    public Task<bool> SediaAsync(CancellationToken ct) => Task.FromResult(true);
}
