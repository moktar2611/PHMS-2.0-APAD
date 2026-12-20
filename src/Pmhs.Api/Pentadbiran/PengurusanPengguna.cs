namespace Pmhs.Api.Pentadbiran;

public sealed record Pengguna(
    string Id, string NamaPengguna, string? NamaPertama, string? NamaAkhir, string? Emel, bool Aktif,
    string? SyarikatId, IReadOnlyList<string> Peranan, bool Ada2Fa, IReadOnlyList<string> TindakanWajib, DateTimeOffset? DiciptaPada);

public sealed record PenggunaMasuk(
    string NamaPengguna, string NamaPertama, string NamaAkhir, string Emel, string? SyarikatId, string[] Peranan, bool Aktif = true);

public sealed record PeristiwaLogMasuk(
    DateTimeOffset Masa, string Jenis, string? IdPengguna, string? NamaPengguna, string? AlamatIp, string? Klien, string? Ralat);

/// <summary>User accounts live in Keycloak. PMHS never stores passwords or OTP secrets itself.</summary>
public interface IPengurusanPengguna
{
    Task<IReadOnlyList<Pengguna>> SenaraiAsync(string? carian, int mula, int had, CancellationToken ct);
    Task<Pengguna?> DapatkanAsync(string id, CancellationToken ct);

    /// <summary>Creates an enabled user with a temporary password and the CONFIGURE_TOTP and UPDATE_PASSWORD
    /// required actions. Returns the new id. Throws <see cref="PenggunaSudahWujudException"/> on a clash.</summary>
    Task<string> CiptaAsync(PenggunaMasuk p, string kataLaluanSementara, CancellationToken ct);

    /// <summary>Updates profile, company, PMHS roles and enabled flag. Roles outside PMHS are left alone.</summary>
    Task KemasKiniAsync(string id, PenggunaMasuk p, CancellationToken ct);

    /// <summary>Sets a temporary password, forces a change at next login and ends the user's sessions.</summary>
    Task SetSemulaKataLaluanAsync(string id, string kataLaluanSementara, CancellationToken ct);

    /// <summary>Removes the user's OTP devices so they enrol again at next login (lost phone), and ends their sessions.</summary>
    Task SetSemula2FaAsync(string id, CancellationToken ct);

    /// <summary>Enabled and disabled users holding one realm role (for notification e-mails). Roles are not filled in.</summary>
    Task<IReadOnlyList<Pengguna>> PenggunaPerananAsync(string peranan, CancellationToken ct);

    Task<IReadOnlyList<PeristiwaLogMasuk>> PeristiwaLogMasukAsync(int mula, int had, CancellationToken ct);

    /// <summary>True when the identity provider answers an authenticated request.</summary>
    Task<bool> SediaAsync(CancellationToken ct);
}

public sealed class PenggunaSudahWujudException() : Exception("Nama pengguna atau emel sudah digunakan.");

public sealed class PenggunaTidakDijumpaiException() : Exception("Pengguna tidak dijumpai.");
