namespace Pmhs.Api.Auth;

/// <summary>
/// Realm roles defined in keycloak/realm-pmhs.json. Keycloak puts them in the flat "roles" claim.
/// The role list is a first guess from the proposal (BPPP, BAT, UPPL, operators) and must be
/// confirmed with APAD before Phase 1 Q1.
/// </summary>
public static class Peranan
{
    public const string PentadbirSistem = "pentadbir-sistem";
    public const string PegawaiBppp = "pegawai-bppp";
    public const string PegawaiBat = "pegawai-bat";
    public const string PegawaiUppl = "pegawai-uppl";
    public const string PengendaliSyarikat = "pengendali-syarikat";

    /// <summary>Machine role for telematics providers pushing data (client credentials, no 2FA).</summary>
    public const string SistemTelematik = "sistem-telematik";

    /// <summary>Roles that see every company's data. Everyone else is limited to their own syarikat_id.</summary>
    public static readonly string[] CapaianSemuaSyarikat = [PentadbirSistem, PegawaiBppp, PegawaiBat, PegawaiUppl];

    /// <summary>
    /// Human roles that the Modul Pentadbiran may grant or remove. Machine roles (sistem-telematik) and
    /// Keycloak's own roles are managed in Keycloak only.
    /// </summary>
    public static readonly IReadOnlySet<string> BolehDiurusPentadbir = new HashSet<string>(StringComparer.Ordinal)
    {
        PentadbirSistem, PegawaiBppp, PegawaiBat, PegawaiUppl, PengendaliSyarikat,
    };
}

public static class Polisi
{
    public const string Pentadbiran = nameof(Pentadbiran);
    public const string PemantauanTelematik = nameof(PemantauanTelematik);
    public const string HantarTelematik = nameof(HantarTelematik);

    /// <summary>Open a crash recording by hand. GUESS: administrators, BPPP and UPPL (enforcement); APAD to confirm.</summary>
    public const string BukaRakaman = nameof(BukaRakaman);
}
