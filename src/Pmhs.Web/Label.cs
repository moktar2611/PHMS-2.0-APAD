using System.Globalization;

namespace Pmhs.Web;

/// <summary>Malay display labels for codes returned by the API, and Malaysia-time formatting.</summary>
public static class Label
{
    public const string PentadbirSistem = "pentadbir-sistem";
    public const string PengendaliSyarikat = "pengendali-syarikat";

    /// <summary>Roles an administrator can grant, in display order. GUESS: names await APAD confirmation.</summary>
    public static readonly IReadOnlyList<(string Kod, string Nama, string Keterangan)> Peranan =
    [
        (PentadbirSistem, "Pentadbir Sistem", "Modul Pentadbiran: pengguna, rujukan, parameter, audit"),
        ("pegawai-bppp", "Pegawai BPPP", "Pemilik bisnes; pantau semua syarikat"),
        ("pegawai-bat", "Pegawai BAT", "Pemilik teknikal; pantau semua syarikat"),
        ("pegawai-uppl", "Pegawai UPPL", "Penguatkuasaan; pantau semua syarikat"),
        (PengendaliSyarikat, "Pengendali Syarikat", "Hanya data syarikat sendiri"),
    ];

    public static string NamaPeranan(string kod) => Peranan.FirstOrDefault(p => p.Kod == kod).Nama ?? kod;

    public static string Status(string kod) => kod switch
    {
        "BERGERAK" => "Bergerak",
        "BERHENTI" => "Berhenti",
        "TIADA_ISYARAT" => "Tiada isyarat",
        _ => kod,
    };

    public static string JenisAmaran(string kod) => kod switch
    {
        "LAJU_BERLEBIHAN" => "Laju berlebihan",
        _ => kod,
    };

    public static string Tahap(string kod) => kod switch
    {
        "RENDAH" => "Rendah",
        "SEDERHANA" => "Sederhana",
        "TINGGI" => "Tinggi",
        "KRITIKAL" => "Kritikal",
        _ => kod,
    };

    public static readonly IReadOnlyList<(string Kod, string Nama)> TindakanAudit =
    [
        ("PENGGUNA_DICIPTA", "Pengguna dicipta"),
        ("PENGGUNA_DIKEMAS_KINI", "Pengguna dikemas kini"),
        ("KATA_LALUAN_DISET_SEMULA", "Kata laluan diset semula"),
        ("2FA_DISET_SEMULA", "2FA diset semula"),
        ("SYARIKAT_DICIPTA", "Syarikat didaftarkan"),
        ("SYARIKAT_DIKEMAS_KINI", "Syarikat dikemas kini"),
        ("KENDERAAN_DICIPTA", "Kenderaan didaftarkan"),
        ("KENDERAAN_DIKEMAS_KINI", "Kenderaan dikemas kini"),
        ("PARAMETER_DIKEMAS_KINI", "Parameter dikemas kini"),
        ("AMARAN_DIAKUI", "Amaran diakui"),
        ("MOD_KENDERAAN_DICIPTA", "Mod kenderaan ditambah"),
        ("MOD_KENDERAAN_DIKEMAS_KINI", "Mod kenderaan dikemas kini"),
        ("KOD_DICIPTA", "Kod ditambah"),
        ("KOD_DIKEMAS_KINI", "Kod dikemas kini"),
    ];

    public static string Tindakan(string kod) => TindakanAudit.FirstOrDefault(t => t.Kod == kod).Nama ?? kod;

    public static string PeristiwaKeycloak(string kod) => kod switch
    {
        "LOGIN" => "Log masuk berjaya",
        "LOGIN_ERROR" => "Log masuk gagal",
        "LOGOUT" => "Log keluar",
        "UPDATE_TOTP" => "Daftar aplikasi pengesah (2FA)",
        "REMOVE_TOTP" => "Buang aplikasi pengesah (2FA)",
        "UPDATE_PASSWORD" => "Tukar kata laluan",
        "CODE_TO_TOKEN_ERROR" => "Ralat token",
        _ => kod,
    };

    private static readonly TimeSpan Myt = TimeSpan.FromHours(8);

    public static string Masa(DateTimeOffset? t) =>
        t is null ? "-" : t.Value.ToOffset(Myt).ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.InvariantCulture);

    public static string Lalu(DateTimeOffset? t, DateTimeOffset kini)
    {
        if (t is null) return "tiada data";
        var d = kini - t.Value;
        if (d < TimeSpan.FromMinutes(1)) return "baru sahaja";
        if (d < TimeSpan.FromHours(1)) return $"{(int)d.TotalMinutes} minit lalu";
        if (d < TimeSpan.FromDays(1)) return $"{(int)d.TotalHours} jam lalu";
        return $"{(int)d.TotalDays} hari lalu";
    }
}
