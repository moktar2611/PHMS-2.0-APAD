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
        "BREK_KASAR" => "Brek kasar",
        "PECUTAN_KASAR" => "Pecutan kasar",
        "BELOKAN_KASAR" => "Belokan kasar",
        "HENTAMAN_DISYAKI" => "Hentaman disyaki",
        "HENTAMAN" => "Hentaman",
        "SOS" => "SOS kecemasan",
        "MASUK_ZON_LARANGAN" => "Masuk zon larangan",
        "KELUAR_ZON_PERMIT" => "Luar zon permit",
        "KELETIHAN" => "Keletihan pemandu",
        "GANGGUAN_PERANTI" => "Gangguan peranti",
        _ => kod,
    };

    public static string JenisZon(string kod) => kod switch
    {
        "LARANGAN" => "Larangan (amaran bila masuk)",
        "PERMIT" => "Permit (amaran bila keluar)",
        "PEMANTAUAN" => "Pemantauan (tiada amaran masuk/keluar)",
        _ => kod,
    };

    public static string Punca(string kod) => kod switch
    {
        "PENYEDIA" => "Peranti (penyedia)",
        "PMHS" => "Enjin PMHS",
        "MANUAL" => "Manual (pegawai)",
        _ => kod,
    };

    /// <summary>Roles allowed to open a crash recording by hand. GUESS: same as the API's BukaRakaman policy.</summary>
    public const string BolehBukaRakaman = "pentadbir-sistem,pegawai-bppp,pegawai-uppl";

    /// <summary>Link to the playback screen for an alert: its recording, else the vehicle's track 5 minutes either side.</summary>
    public static string PautanMainSemula(Amaran a) => a.RakamanId is { } id
        ? $"/telematik/main-semula?rakaman={id}"
        : $"/telematik/main-semula?no={Uri.EscapeDataString(a.NoPendaftaran)}&dari={Uri.EscapeDataString(a.Masa.AddMinutes(-5).ToString("O", CultureInfo.InvariantCulture))}&hingga={Uri.EscapeDataString(a.Masa.AddMinutes(5).ToString("O", CultureInfo.InvariantCulture))}";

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
        ("ZON_DICIPTA", "Zon geofence dicipta"),
        ("ZON_DIKEMAS_KINI", "Zon geofence dikemas kini"),
        ("PENYEDIA_DICIPTA", "Penyedia telematik didaftarkan"),
        ("PENYEDIA_DIKEMAS_KINI", "Penyedia telematik dikemas kini"),
        ("TARIK_MANUAL", "Tarikan data manual"),
        ("RAKAMAN_DIBUKA", "Rakaman hentaman dibuka (manual)"),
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

    /// <summary>Reads a datetime-local value typed in Malaysia time (or a full ISO 8601 value).</summary>
    public static DateTimeOffset? BacaMasaMyt(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        if (DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dto) && (s.Contains('+', StringComparison.Ordinal) || s.EndsWith('Z')))
            return dto;
        return DateTime.TryParse(s, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt)
            ? new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Unspecified), Myt)
            : null;
    }

    /// <summary>Value for an input type="datetime-local", in Malaysia time.</summary>
    public static string MasaInput(DateTimeOffset? t) =>
        t is null ? "" : t.Value.ToOffset(Myt).ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);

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
