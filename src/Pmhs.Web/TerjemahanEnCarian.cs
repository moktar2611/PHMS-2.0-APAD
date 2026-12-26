namespace Pmhs.Web;

public static partial class TerjemahanEn
{
    /// <summary>Global search (Carian) and personal notification settings.</summary>
    private static readonly Dictionary<string, string> Carian = new(StringComparer.Ordinal)
    {
        ["Cari kenderaan, pemandu, aduan…"] = "Search vehicles, drivers, complaints…",
        ["Carian · PMHS 2.0"] = "Search · PMHS 2.0",
        ["No. pendaftaran, syarikat, nama pemandu, no. KP, no. rujukan aduan atau hentian"] = "Registration no., company, driver name, IC no., complaint reference or stop",
        ["Satu kotak untuk semua rekod. Carian yang melibatkan pemandu atau aduan direkodkan dalam log capaian data peribadi."] = "One box for every record. Searches that look up drivers or complaints are written to the personal data access log.",
        ["Taip sekurang-kurangnya {0} aksara."] = "Type at least {0} characters.",
        ["Tiada rekod sepadan dengan \"{0}\"."] = "No records match \"{0}\".",
        ["{0} hasil bagi \"{1}\"."] = "{0} results for \"{1}\".",
        ["Lebih banyak rekod sepadan. Taip carian yang lebih tepat atau buka senarai penuh."] = "More records match. Type a more exact search or open the full list.",
        ["Senarai penuh"] = "Full list",
        ["Carian tidak dapat dijalankan sekarang."] = "Search cannot be run right now.",
        ["Rekod kenderaan"] = "Vehicle record",
        ["Carian sistem (capaian data peribadi)"] = "System search (personal data access)",
        ["Tetapan notifikasi saya"] = "My notification settings",
        ["Tetapan notifikasi saya · PMHS 2.0"] = "My notification settings · PMHS 2.0",
        ["Kembali ke notifikasi"] = "Back to notifications",
        ["Pilih jenis notifikasi yang anda mahu terima. Pentadbir menentukan siapa yang menerima setiap jenis; di sini anda hanya boleh mematikan jenis yang tidak berkaitan dengan tugas anda. Notifikasi bertahap kritikal sentiasa dihantar."] =
            "Choose which notification types you want to receive. Administrators decide who receives each type; here you can only turn off types that are not relevant to your work. Critical notifications are always sent.",
        ["Tiada jenis notifikasi dihantar kepada peranan anda sekarang."] = "No notification types are sent to your role at the moment.",
        ["Loceng & aplikasi"] = "Bell & app",
        ["Kritikal: tidak boleh dimatikan."] = "Critical: cannot be turned off.",
        ["Jenis ini tidak dihantar melalui e-mel."] = "This type is not sent by e-mail.",
        ["Simpan tetapan"] = "Save settings",
        ["Tetapan notifikasi disimpan."] = "Notification settings saved.",
    };
}
