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

    /// <summary>Machine role for agency systems (JPJ, PDRM, AADK, UPPL tools) reading the external API v1. GUESS: name.</summary>
    public const string SistemAgensi = "sistem-agensi";

    /// <summary>Machine role for e-hailing operator platforms pushing drivers, trips and positions (SF-EH). GUESS: name.</summary>
    public const string SistemEhailing = "sistem-ehailing";

    /// <summary>
    /// Driver using the PMHS driver app (SF-MOB). The Keycloak username is the driver's 12-digit IC number, which links the account to
    /// pemandu.pemandu. GUESS: role name and login identifier; APAD to confirm.
    /// </summary>
    public const string Pemandu = "pemandu";

    /// <summary>Roles that see every company's data. Everyone else is limited to their own syarikat_id.</summary>
    public static readonly string[] CapaianSemuaSyarikat = [PentadbirSistem, PegawaiBppp, PegawaiBat, PegawaiUppl];

    /// <summary>
    /// Human roles that the Modul Pentadbiran may grant or remove. Machine roles (sistem-telematik) and
    /// Keycloak's own roles are managed in Keycloak only.
    /// </summary>
    public static readonly IReadOnlySet<string> BolehDiurusPentadbir = new HashSet<string>(StringComparer.Ordinal)
    {
        PentadbirSistem, PegawaiBppp, PegawaiBat, PegawaiUppl, PengendaliSyarikat, Pemandu,
    };
}

public static class Polisi
{
    public const string Pentadbiran = nameof(Pentadbiran);
    public const string PemantauanTelematik = nameof(PemantauanTelematik);
    public const string HantarTelematik = nameof(HantarTelematik);

    /// <summary>Open a crash recording by hand. GUESS: administrators, BPPP and UPPL (enforcement); APAD to confirm.</summary>
    public const string BukaRakaman = nameof(BukaRakaman);

    /// <summary>Full driver profiles (SF-PDP): administrators and APAD officers. GUESS: BAT included read-only.</summary>
    public const string LihatPemandu = nameof(LihatPemandu);

    /// <summary>Create/edit drivers, re-issue QR cards, disciplinary notes, billing, announcements.</summary>
    public const string UrusPemandu = nameof(UrusPemandu);

    /// <summary>Modul Pengendali: an operator user with a syarikat_id.</summary>
    public const string Pengendali = nameof(Pengendali);

    /// <summary>Assign drivers to vehicles and print QR cards: administrators, or an operator for its own company.</summary>
    public const string UrusPenugasan = nameof(UrusPenugasan);

    /// <summary>Handle public complaints. GUESS: administrators, BPPP (service quality) and UPPL (enforcement).</summary>
    public const string UrusAduan = nameof(UrusAduan);

    /// <summary>Bus stops and PUSPAKOM refresh (shared master data): administrators and BPPP. GUESS.</summary>
    public const string UrusHentian = nameof(UrusHentian);

    /// <summary>
    /// Bus routes, BOP, trips, deliveries (Mod Bas / Mod Barangan): administrators and BPPP for any company, operators for
    /// their own company (checked per record). GUESS: APAD to confirm whether operators may edit their own BOP.
    /// </summary>
    public const string UrusOperasi = nameof(UrusOperasi);

    /// <summary>
    /// Fund officers (SF-DANA): contracts, verify / approve / pay claims, decide disputes. GUESS: administrators and BPPP
    /// (business owner of the fund); APAD to confirm whether finance staff need their own role.
    /// </summary>
    public const string UrusDana = nameof(UrusDana);

    /// <summary>Generate, recalculate and submit claims and open disputes: fund officers, or an operator for its own company.</summary>
    public const string TuntutanDana = nameof(TuntutanDana);

    /// <summary>Mod Pelancongan (SF-PEL): TOBTAB licence numbers, MOTAC checks and notices to operators. GUESS: administrators and BPPP.</summary>
    public const string UrusPelancongan = nameof(UrusPelancongan);

    /// <summary>Mod Teksi / E-Hailing (SF-TEK, SF-EH): tariffs, notices to operators, platform status. GUESS: administrators and BPPP.</summary>
    public const string UrusTeksi = nameof(UrusTeksi);

    /// <summary>E-hailing platform API v1 (role sistem-ehailing).</summary>
    public const string HantarEhailing = nameof(HantarEhailing);

    /// <summary>Driver app API v1 (role pemandu).</summary>
    public const string AplikasiPemandu = nameof(AplikasiPemandu);

    /// <summary>External API v1 for agency systems.</summary>
    public const string SistemAgensi = nameof(SistemAgensi);

    /// <summary>Carbon credit statements (verify, issue, cancel) and recomputing emissions. GUESS: BPPP officers and admins.</summary>
    public const string UrusKarbon = nameof(UrusKarbon);

    /// <summary>Moving credits: APAD officers for any operator, an operator for its own account only.</summary>
    public const string UrusKreditKarbon = nameof(UrusKreditKarbon);
}
