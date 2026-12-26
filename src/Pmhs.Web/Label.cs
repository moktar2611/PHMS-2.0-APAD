using System.Globalization;

namespace Pmhs.Web;

/// <summary>Display labels for codes returned by the API, and Malaysia-time formatting.</summary>
public static class Label
{
    // Labels are written in BM and shown in the language of the current request (see Bahasa).
    // Status texts that differ from the same word on a page ("Tamat" is a column heading there, "Expired" here).
    private static string D(string ms) => Bahasa.KiniD(ms);

    private static string T(string ms) => Bahasa.Kini(ms);

    private static string F(string ms, params object?[] nilai) => Bahasa.KiniF(ms, nilai);

    public const string PentadbirSistem = "pentadbir-sistem";
    public const string PengendaliSyarikat = "pengendali-syarikat";

    private static string Nama(IReadOnlyList<(string Kod, string Nama)> senarai, string kod) =>
        senarai.FirstOrDefault(x => x.Kod == kod).Nama is { } nama ? T(nama) : kod;

    /// <summary>Roles an administrator can grant, in display order. GUESS: names await APAD confirmation.</summary>
    public static IReadOnlyList<(string Kod, string Nama, string Keterangan)> Peranan => [.. PerananMs.Select(x => (x.Kod, T(x.Nama), T(x.Keterangan)))];

    private static readonly IReadOnlyList<(string Kod, string Nama, string Keterangan)> PerananMs =
    [
        (PentadbirSistem, "Pentadbir Sistem", "Modul Pentadbiran: pengguna, rujukan, parameter, audit"),
        ("pegawai-bppp", "Pegawai BPPP", "Pemilik bisnes; pantau semua syarikat"),
        ("pegawai-bat", "Pegawai BAT", "Pemilik teknikal; pantau semua syarikat"),
        ("pegawai-uppl", "Pegawai UPPL", "Penguatkuasaan; pantau semua syarikat"),
        (PengendaliSyarikat, "Pengendali Syarikat", "Hanya data syarikat sendiri"),
        ("pemandu", "Pemandu (aplikasi mudah alih)", "Aplikasi pemandu sahaja; nama pengguna mesti No. KP pemandu berdaftar"),
    ];

    /// <summary>APAD roles that read full driver profiles (API policy LihatPemandu). GUESS: BAT included.</summary>
    public const string PegawaiApad = "pentadbir-sistem,pegawai-bppp,pegawai-bat,pegawai-uppl";

    /// <summary>Staff roles that can reach Pembantu AI at all (each feature narrows this in its admin settings).</summary>
    public const string StafPmhs = "pentadbir-sistem,pegawai-bppp,pegawai-bat,pegawai-uppl,pengendali-syarikat";

    public static string KeutamaanAi(string? kod) => kod switch
    {
        "TINGGI" => T("Tinggi"),
        "SEDERHANA" => T("Sederhana"),
        "RENDAH" => T("Rendah"),
        _ => kod ?? "-",
    };

    /// <summary>Roles that handle public complaints (API policy UrusAduan). GUESS.</summary>
    public const string UrusAduan = "pentadbir-sistem,pegawai-bppp,pegawai-uppl";

    public static IReadOnlyList<(string Kod, string Nama)> KategoriAduan => [.. KategoriAduanMs.Select(x => (x.Kod, T(x.Nama)))];

    private static readonly IReadOnlyList<(string Kod, string Nama)> KategoriAduanMs =
    [
        ("PEMANDUAN_BAHAYA", "Pemanduan berbahaya / laju"),
        ("KELAKUAN", "Kelakuan pemandu (biadab, gangguan)"),
        ("KENDERAAN_TIDAK_SELAMAT", "Kenderaan tidak selamat / kotor"),
        ("TAMBANG", "Tambang / caj tidak wajar"),
        ("LEWAT_TIDAK_HADIR", "Lewat atau tidak hadir"),
        ("LAIN", "Lain-lain"),
    ];

    public static string Kategori(string kod) => Nama(KategoriAduanMs, kod);

    public static string StatusAduan(string kod) => kod switch
    {
        "BARU" => T("Baharu"),
        "DALAM_SIASATAN" => T("Dalam siasatan"),
        "SELESAI" => T("Selesai"),
        "DITOLAK" => T("Ditolak"),
        _ => kod,
    };

    public static string StatusPemandu(string kod) => kod switch
    {
        "AKTIF" => T("Aktif"),
        "DIGANTUNG" => T("Digantung"),
        "TIDAK_AKTIF" => T("Tidak aktif"),
        _ => kod,
    };

    public static string StatusLesen(string? kod) => kod switch
    {
        null => T("Tiada rekod"),
        "SAH" => T("Sah"),
        "TAMAT" => T("Tamat tempoh"),
        "DIGANTUNG" => T("Digantung"),
        "DIBATALKAN" => T("Dibatalkan"),
        _ => kod,
    };

    public static string Saringan(string kod) => kod switch
    {
        "LULUS" => T("Lulus"),
        "GAGAL" => T("Gagal"),
        "TIADA_REKOD" => T("Tiada rekod"),
        _ => kod,
    };

    public static string Risiko(string kod) => kod switch
    {
        "RENDAH" => T("Risiko rendah"),
        "SEDERHANA" => T("Risiko sederhana"),
        "TINGGI" => T("Risiko tinggi"),
        _ => kod,
    };

    public static IReadOnlyList<(string Kod, string Nama)> TujuanCarian => [.. TujuanCarianMs.Select(x => (x.Kod, T(x.Nama)))];

    private static readonly IReadOnlyList<(string Kod, string Nama)> TujuanCarianMs =
    [
        ("PENGAMBILAN", "Pengambilan pemandu baharu"),
        ("SEMAKAN_BERKALA", "Semakan berkala pemandu sedia ada"),
        ("SIASATAN", "Siasatan dalaman / insiden"),
    ];

    public static string Tujuan(string kod) => Nama(TujuanCarianMs, kod);

    public static string StatusBil(string kod) => kod switch
    {
        "BELUM_DIBAYAR" => T("Belum dibayar"),
        "DIBAYAR" => T("Dibayar"),
        "DIBATALKAN" => T("Dibatalkan"),
        _ => kod,
    };

    public static string Ringgit(int sen) => string.Create(CultureInfo.InvariantCulture, $"RM {sen / 100m:N2}");

    public static string Tarikh(DateOnly? d) => d?.ToString("dd/MM/yyyy", CultureInfo.InvariantCulture) ?? "-";

    /// <summary>CSS class for a good / warning / bad badge.</summary>
    public static string KelasLesen(string? kod) => kod == "SAH" ? "status baik" : kod is null ? "status" : "status buruk";

    public static string KelasRisiko(string kod) => kod switch { "RENDAH" => "status baik", "SEDERHANA" => "status amaran", _ => "status buruk" };

    public static string NamaPeranan(string kod) => PerananMs.FirstOrDefault(p => p.Kod == kod).Nama is { } nama ? T(nama) : kod;

    public static string Status(string kod) => kod switch
    {
        "BERGERAK" => T("Bergerak"),
        "BERHENTI" => T("Berhenti"),
        "TIADA_ISYARAT" => T("Tiada isyarat"),
        _ => kod,
    };

    public static string JenisAmaran(string kod) => kod switch
    {
        "LAJU_BERLEBIHAN" => T("Laju berlebihan"),
        "BREK_KASAR" => T("Brek kasar"),
        "PECUTAN_KASAR" => T("Pecutan kasar"),
        "BELOKAN_KASAR" => T("Belokan kasar"),
        "HENTAMAN_DISYAKI" => T("Hentaman disyaki"),
        "HENTAMAN" => T("Hentaman"),
        "SOS" => T("SOS kecemasan"),
        "MASUK_ZON_LARANGAN" => T("Masuk zon larangan"),
        "KELUAR_ZON_PERMIT" => T("Luar zon permit"),
        "KELETIHAN" => T("Keletihan pemandu"),
        "GANGGUAN_PERANTI" => T("Gangguan peranti"),
        "LEWAT_BERTOLAK" => T("Bas lewat bertolak"),
        "PERJALANAN_TIDAK_DIJALANKAN" => T("Perjalanan tidak dijalankan"),
        "SISIHAN_LALUAN" => T("Sisihan laluan"),
        "HENTIAN_DILANGKAU" => T("Hentian dilangkau"),
        "LEBIH_MUATAN" => T("Lebih muatan (BDM)"),
        "LEWAT_TIBA" => T("Penghantaran lewat tiba"),
        "PUSPAKOM_TAMAT" => T("PUSPAKOM tamat / gagal"),
        "PERMIT_TAMAT" => T("Permit tamat"),
        "TOBTAB_TIDAK_SAH" => T("Lesen TOBTAB tidak sah"),
        "TAMBANG_BERLEBIHAN" => T("Tambang melebihi tarif"),
        "JARAK_TIDAK_SEPADAN" => T("Jarak tidak sepadan GPS"),
        "PEMANDU_TIDAK_SAH" => T("Pemandu tanpa PSV sah"),
        "EVP_TIDAK_SAH" => T("eVP tidak sah"),
        "SEMAKAN_KENDERAAN_GAGAL" => T("Senarai semak kenderaan tidak lulus"),
        "TANPA_SEMAKAN_HARIAN" => T("Perjalanan tanpa senarai semak harian"),
        _ => kod,
    };

    /// <summary>Roles that may edit routes, BOP, trips and deliveries (API policy UrusOperasi); operators only their own.</summary>
    public const string UrusOperasi = "pentadbir-sistem,pegawai-bppp,pengendali-syarikat";

    /// <summary>Roles that keep shared bus stops and refresh PUSPAKOM (API policy UrusHentian). GUESS.</summary>
    public const string UrusHentian = "pentadbir-sistem,pegawai-bppp";

    public static string StatusPerjalanan(string kod) => kod switch
    {
        "DIJADUALKAN" => T("Dijadualkan"),
        "BERJALAN" => T("Sedang berjalan"),
        "SELESAI" => T("Selesai"),
        "TIDAK_DIJALANKAN" => T("Tidak dijalankan"),
        "DIBATALKAN" => T("Dibatalkan"),
        _ => kod,
    };

    public static string KelasPerjalanan(string kod) => kod switch
    {
        "SELESAI" => "status baik",
        "BERJALAN" => "status status-bergerak",
        "TIDAK_DIJALANKAN" => "status buruk",
        "DIBATALKAN" => "status amaran",
        _ => "status",
    };

    public static string StatusPenghantaran(string kod) => kod switch
    {
        "DIRANCANG" => T("Dirancang"),
        "DALAM_PERJALANAN" => T("Dalam perjalanan"),
        "TIBA" => T("Tiba"),
        "DIBATALKAN" => T("Dibatalkan"),
        _ => kod,
    };

    public static IReadOnlyList<(string Kod, string Nama)> JenisMuatan => [.. JenisMuatanMs.Select(x => (x.Kod, T(x.Nama)))];

    private static readonly IReadOnlyList<(string Kod, string Nama)> JenisMuatanMs =
    [
        ("AM", "Am"),
        ("BERBAHAYA", "Berbahaya"),
        ("MUDAH_ROSAK", "Mudah rosak / sejuk beku"),
        ("PUKAL", "Pukal (pasir, batu, bijirin)"),
        ("KONTENA", "Kontena"),
        ("KENDERAAN", "Kenderaan"),
        ("LAIN", "Lain-lain"),
    ];

    public static string Muatan(string kod) => Nama(JenisMuatanMs, kod);

    public static string StatusDokumen(string kod) => kod switch
    {
        "SAH" => T("Sah"),
        "HAMPIR_TAMAT" => T("Hampir tamat"),
        "TAMAT" => D("Tamat"),
        "GAGAL" => T("Gagal pemeriksaan"),
        "TIADA_REKOD" => T("Tiada rekod"),
        _ => kod,
    };

    public static string KelasDokumen(string kod) => kod switch
    {
        "SAH" => "status baik",
        "HAMPIR_TAMAT" => "status amaran",
        "TIADA_REKOD" => "status",
        _ => "status buruk",
    };

    public static string[] NamaHari => [.. NamaHariMs.Select(T)];

    private static readonly string[] NamaHariMs = ["Isnin", "Selasa", "Rabu", "Khamis", "Jumaat", "Sabtu", "Ahad"];

    /// <summary>"Isn-Jum", "Setiap hari" or a list, for ISO weekdays 1..7.</summary>
    public static string Hari(IReadOnlyCollection<short>? hari)
    {
        if (hari is null || hari.Count == 0) return T("Setiap hari");
        if (hari.Count == 7) return T("Setiap hari");
        var s = hari.Order().ToArray();
        if (s.SequenceEqual(new short[] { 1, 2, 3, 4, 5 })) return T("Isnin - Jumaat");
        if (s.SequenceEqual(new short[] { 6, 7 })) return T("Hujung minggu");
        return string.Join(", ", s.Select(h => NamaHari[h - 1][..3]));
    }

    /// <summary>"+3 min", "-1 min", "tepat" for a delay in seconds.</summary>
    public static string Beza(int? saat) => saat switch
    {
        null => "-",
        var s when Math.Abs(s.Value) < 60 => T("tepat"),
        var s => string.Create(CultureInfo.InvariantCulture, $"{(s > 0 ? "+" : "-")}{Math.Abs(s.Value) / 60} min"),
    };

    /// <summary>Roles of fund officers (API policy UrusDana). GUESS.</summary>
    public const string UrusDana = "pentadbir-sistem,pegawai-bppp";

    /// <summary>Roles that may generate and submit claims (API policy TuntutanDana); operators only their own.</summary>
    public const string TuntutanDana = "pentadbir-sistem,pegawai-bppp,pengendali-syarikat";

    public static string StatusTuntutan(string kod) => kod switch
    {
        "DRAF" => T("Draf"),
        "DIHANTAR" => T("Dihantar"),
        "DISAHKAN" => T("Disahkan"),
        "DILULUSKAN" => T("Diluluskan"),
        "DIBAYAR" => T("Dibayar"),
        "DIKEMBALIKAN" => T("Dikembalikan"),
        _ => kod,
    };

    public static string KelasTuntutan(string kod) => kod switch
    {
        "DIBAYAR" or "DILULUSKAN" => "status baik",
        "DIKEMBALIKAN" => "status buruk",
        "DIHANTAR" or "DISAHKAN" => "status amaran",
        _ => "status",
    };

    public static string SebabBaris(string kod) => kod switch
    {
        "LAYAK" => T("Layak"),
        "TIDAK_PATUH" => T("Tidak patuh (hentian)"),
        "TIDAK_DIJALANKAN" => T("Tidak dijalankan"),
        "DIBATALKAN" => T("Dibatalkan"),
        "BELUM_DINILAI" => T("Belum dinilai"),
        "PERTIKAIAN_DITERIMA" => T("Layak (pertikaian diterima)"),
        _ => kod,
    };

    public static string StatusPertikaian(string kod) => kod switch
    {
        "TERBUKA" => T("Terbuka"),
        "DITERIMA" => T("Diterima"),
        "DITOLAK" => T("Ditolak"),
        _ => kod,
    };

    public static string StatusTobtab(string kod) => kod switch
    {
        "SAH" => T("Sah"),
        "TAMAT" => T("Tamat tempoh"),
        "DIGANTUNG" => T("Digantung"),
        "TIADA_REKOD" => T("Tiada rekod MOTAC"),
        "BELUM_DISEMAK" => T("Belum disemak"),
        "BELUM_DIDAFTAR" => T("Belum didaftar"),
        _ => kod,
    };

    public static string KelasTobtab(string kod) => kod switch
    {
        "SAH" => "status baik",
        "BELUM_DISEMAK" or "BELUM_DIDAFTAR" => "status",
        _ => "status buruk",
    };

    public static string StatusGps(string kod) => kod switch
    {
        "AKTIF" => T("Aktif"),
        "TIDAK_AKTIF" => T("Tidak aktif"),
        "TIADA" => T("Tiada data"),
        _ => kod,
    };

    public static string KelasGps(string kod) => kod switch { "AKTIF" => "status baik", "TIDAK_AKTIF" => "status amaran", _ => "status" };


    public static string AsasKm(string kod) => kod switch
    {
        "RANCANG" => T("Km rancang (BOP)"),
        "SEBENAR" => T("Km sebenar"),
        "TERENDAH" => T("Terendah (rancang/sebenar)"),
        _ => kod,
    };

    public static string Km(decimal km) => km.ToString("N2", CultureInfo.InvariantCulture);

    public static string YaTidak(bool? b) => b switch { true => T("Ya"), false => T("Tidak"), null => "-" };

    public static string Ringgit(long sen) => string.Create(CultureInfo.InvariantCulture, $"RM {sen / 100m:N2}");

    public static string Jam(DateTimeOffset? t) =>
        t is null ? "-" : t.Value.ToOffset(Myt).ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Today's date in Malaysia.</summary>
    public static DateOnly HariIni() => DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(Myt).DateTime);

    public static string JenisZon(string kod) => kod switch
    {
        "LARANGAN" => T("Larangan (amaran bila masuk)"),
        "PERMIT" => T("Permit (amaran bila keluar)"),
        "PEMANTAUAN" => T("Pemantauan (tiada amaran masuk/keluar)"),
        _ => kod,
    };

    public static string Punca(string kod) => kod switch
    {
        "PENYEDIA" => T("Peranti (penyedia)"),
        "PMHS" => T("Enjin PMHS"),
        "MANUAL" => T("Manual (pegawai)"),
        "APLIKASI" => T("Aplikasi pemandu"),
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
        "MAKLUMAN" => T("Makluman"),
        "RENDAH" => T("Rendah"),
        "SEDERHANA" => T("Sederhana"),
        "TINGGI" => T("Tinggi"),
        "KRITIKAL" => T("Kritikal"),
        _ => kod,
    };

    public static IReadOnlyList<(string Kod, string Nama)> TindakanAudit => [.. TindakanAuditMs.Select(x => (x.Kod, T(x.Nama)))];

    private static readonly IReadOnlyList<(string Kod, string Nama)> TindakanAuditMs =
    [
        ("PENGGUNA_DICIPTA", "Pengguna dicipta"),
        ("PENGGUNA_DIKEMAS_KINI", "Pengguna dikemas kini"),
        ("KATA_LALUAN_DISET_SEMULA", "Kata laluan diset semula"),
        ("2FA_DISET_SEMULA", "2FA diset semula"),
        ("SYARIKAT_DICIPTA", "Syarikat didaftarkan"),
        ("SYARIKAT_DIKEMAS_KINI", "Syarikat dikemas kini"),
        ("KENDERAAN_DICIPTA", "Kenderaan didaftarkan"),
        ("IMPORT_PUKAL", "Import data pukal (CSV)"),
        ("KENDERAAN_DIKEMAS_KINI", "Kenderaan dikemas kini"),
        ("PARAMETER_DIKEMAS_KINI", "Parameter dikemas kini"),
        ("KATEGORI_PERMIT_DIKEMAS_KINI", "Kategori permit dikemas kini"),
        ("AMARAN_DIAKUI", "Amaran diakui"),
        ("ZON_DICIPTA", "Zon geofence dicipta"),
        ("ZON_DIKEMAS_KINI", "Zon geofence dikemas kini"),
        ("PENYEDIA_DICIPTA", "Penyedia telematik didaftarkan"),
        ("PENYEDIA_DIKEMAS_KINI", "Penyedia telematik dikemas kini"),
        ("TARIK_MANUAL", "Tarikan data manual"),
        ("RAKAMAN_DIBUKA", "Rakaman hentaman dibuka (manual)"),
        ("PEMANDU_DILIHAT", "Profil pemandu dibuka (capaian data peribadi)"),
        ("CUTI_UMUM_DICIPTA", "Cuti umum ditambah"),
        ("CUTI_UMUM_DIKEMAS_KINI", "Cuti umum dikemas kini"),
        ("CUTI_UMUM_DIPADAM", "Cuti umum dipadam"),
        ("ADUAN_DILIHAT", "Butiran aduan dibuka (capaian data peribadi)"),
        ("CARIAN_PEMANDU", "Carian pemandu (capaian data peribadi)"),
        ("CARIAN_SISTEM", "Carian sistem (capaian data peribadi)"),
        ("PEMANDU_DICIPTA", "Pemandu didaftarkan"),
        ("PEMANDU_DIKEMAS_KINI", "Pemandu dikemas kini"),
        ("PEMANDU_DISEGERAK_AGENSI", "Data agensi pemandu disegarkan"),
        ("PEMANDU_DIDAFTAR_PENGENDALI", "Pemandu didaftar oleh pengendali"),
        ("PEMANDU_DILEPASKAN", "Pemandu dilepaskan oleh pengendali"),
        ("KOD_QR_DIKELUARKAN_SEMULA", "Kod QR pemandu dikeluarkan semula"),
        ("REKOD_DISIPLIN_DITAMBAH", "Rekod disiplin ditambah"),
        ("PEMANDU_DITUGASKAN", "Pemandu ditugaskan ke kenderaan"),
        ("PENUGASAN_TAMAT", "Penugasan pemandu ditamatkan"),
        ("CARIAN_PEMANDU", "Carian pemandu (pengendali)"),
        ("BIL_DIJANA", "Bil carian dijana"),
        ("BIL_DIBAYAR", "Bil carian ditanda dibayar"),
        ("BIL_DIBATALKAN", "Bil carian dibatalkan"),
        ("ADUAN_DIKEMAS_KINI", "Aduan awam dikemas kini"),
        ("PENGUMUMAN_DICIPTA", "Pengumuman dicipta"),
        ("PENGUMUMAN_DIKEMAS_KINI", "Pengumuman dikemas kini"),
        ("UJI_CAPAIAN_INTEGRASI", "Ujian capaian integrasi"),
        ("HENTIAN_DICIPTA", "Hentian bas dicipta"),
        ("HENTIAN_DIKEMAS_KINI", "Hentian bas dikemas kini"),
        ("LALUAN_DICIPTA", "Laluan bas dicipta"),
        ("LALUAN_DIKEMAS_KINI", "Laluan bas dikemas kini"),
        ("HENTIAN_LALUAN_DISIMPAN", "Hentian laluan disimpan"),
        ("JADUAL_BOP_DICIPTA", "Perjalanan BOP dicipta"),
        ("JADUAL_BOP_DIKEMAS_KINI", "Perjalanan BOP dikemas kini"),
        ("PERJALANAN_DIJANA", "Perjalanan harian dijana"),
        ("PERJALANAN_DITUGASKAN", "Bas/pemandu perjalanan ditukar"),
        ("PERJALANAN_DIBATALKAN", "Perjalanan dibatalkan"),
        ("PENUMPANG_DIREKOD", "Penumpang dan tambang direkod"),
        ("GTFS_DIIMPORT", "GTFS diimport"),
        ("PENGHANTARAN_DICIPTA", "Penghantaran barangan dicipta"),
        ("PENGHANTARAN_DIKEMAS_KINI", "Status penghantaran ditukar"),
        ("PUSPAKOM_DISEMAK", "Status PUSPAKOM disemak"),
        ("KONTRAK_DANA_DICIPTA", "Kontrak dana dicipta"),
        ("KONTRAK_DANA_DIKEMAS_KINI", "Kontrak dana dikemas kini"),
        ("TUNTUTAN_DANA_DIJANA", "Tuntutan dana dijana"),
        ("TUNTUTAN_DANA_DIKIRA_SEMULA", "Tuntutan dana dikira semula"),
        ("TUNTUTAN_DANA_DIHANTAR", "Tuntutan dana dihantar"),
        ("TUNTUTAN_DANA_DISAHKAN", "Tuntutan dana disahkan"),
        ("TUNTUTAN_DANA_DILULUSKAN", "Tuntutan dana diluluskan"),
        ("TUNTUTAN_DANA_DIKEMBALIKAN", "Tuntutan dana dikembalikan"),
        ("TUNTUTAN_DANA_DIBAYAR", "Tuntutan dana ditanda dibayar"),
        ("PERTIKAIAN_DANA_DIBUKA", "Pertikaian tuntutan dibuka"),
        ("PERTIKAIAN_DANA_DIPUTUSKAN", "Pertikaian tuntutan diputuskan"),
        ("LESEN_TOBTAB_DISIMPAN", "No. lesen TOBTAB disimpan"),
        ("SEMAKAN_TOBTAB", "Semakan TOBTAB dengan MOTAC"),
        ("NOTIFIKASI_PELANCONGAN_DIHANTAR", "Notifikasi kenderaan pelancongan dihantar"),
        ("NOTIFIKASI_PELANCONGAN_DIAKUI", "Notifikasi kenderaan pelancongan diakui"),
        ("TARIF_TEKSI_DISIMPAN", "Tarif teksi disimpan"),
        ("TARIF_TEKSI_DIPADAM", "Tarif teksi dipadam"),
        ("KAWASAN_DIIMPORT", "Sempadan negeri/daerah diimport"),
        ("KAWASAN_DIPADAM", "Kawasan dipadam"),
        ("NOTIFIKASI_TEKSI_DIHANTAR", "Notifikasi teksi/e-hailing dihantar"),
        ("NOTIFIKASI_TEKSI_DIAKUI", "Notifikasi teksi/e-hailing diakui"),
        ("PLATFORM_EHAILING_DISIMPAN", "Platform e-hailing disimpan"),
        ("MOD_KENDERAAN_DICIPTA", "Mod kenderaan ditambah"),
        ("MOD_KENDERAAN_DIKEMAS_KINI", "Mod kenderaan dikemas kini"),
        ("KOD_DICIPTA", "Kod ditambah"),
        ("KOD_DIKEMAS_KINI", "Kod dikemas kini"),
        ("JENIS_NOTIFIKASI_DIKEMAS_KINI", "Peraturan notifikasi dikemas kini"),
        ("PENGUMUMAN_DALAMAN_DIHANTAR", "Pengumuman dalaman dihantar"),
        ("KEGUNAAN_AI_DIKEMAS_KINI", "Tetapan fungsi Pembantu AI dikemas kini"),
        ("DOKUMEN_AI_DICIPTA", "Dokumen pangkalan pengetahuan AI ditambah"),
        ("DOKUMEN_AI_DIKEMAS_KINI", "Dokumen pangkalan pengetahuan AI dikemas kini"),
        ("DOKUMEN_AI_DIPADAM", "Dokumen pangkalan pengetahuan AI dipadam"),
    ];

    // ---- In-app notifications ----

    /// <summary>Roles with a notification inbox (API policy on /api/notifikasi): every human role.</summary>
    public static readonly string[] PerananPeti =
        [PentadbirSistem, "pegawai-bppp", "pegawai-bat", "pegawai-uppl", PengendaliSyarikat, "pemandu"];

    /// <summary>Short role names for the notification rules grid.</summary>
    public static string PerananRingkas(string kod) => kod switch
    {
        PentadbirSistem => T("Pentadbir"),
        "pegawai-bppp" => "BPPP",
        "pegawai-bat" => "BAT",
        "pegawai-uppl" => "UPPL",
        PengendaliSyarikat => T("Pengendali"),
        "pemandu" => T("Pemandu"),
        _ => kod,
    };

    public static string Tindakan(string kod) => Nama(TindakanAuditMs, kod);

    public static string PeristiwaKeycloak(string kod) => kod switch
    {
        "LOGIN" => T("Log masuk berjaya"),
        "LOGIN_ERROR" => T("Log masuk gagal"),
        "LOGOUT" => T("Log keluar"),
        "UPDATE_TOTP" => T("Daftar aplikasi pengesah (2FA)"),
        "REMOVE_TOTP" => T("Buang aplikasi pengesah (2FA)"),
        "UPDATE_PASSWORD" => T("Tukar kata laluan"),
        "CODE_TO_TOKEN_ERROR" => T("Ralat token"),
        _ => kod,
    };

    internal static readonly TimeSpan Myt = TimeSpan.FromHours(8);

    private static readonly string[] NamaBulan =
        ["Januari", "Februari", "Mac", "April", "Mei", "Jun", "Julai", "Ogos", "September", "Oktober", "November", "Disember"];

    /// <summary>Today's date in Malay for the header strip, e.g. "Sabtu, 19 Disember 2026" (the app runs with invariant globalization).</summary>
    public static string TarikhPenuhHariIni()
    {
        var t = DateTimeOffset.UtcNow.ToOffset(Myt);
        return string.Create(CultureInfo.InvariantCulture, $"{NamaHariMs[((int)t.DayOfWeek + 6) % 7]}, {t.Day} {NamaBulan[t.Month - 1]} {t.Year}");
    }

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
        if (t is null) return T("tiada data");
        var d = kini - t.Value;
        if (d < TimeSpan.FromMinutes(1)) return T("baru sahaja");
        if (d < TimeSpan.FromHours(1)) return F("{0} minit lalu", (int)d.TotalMinutes);
        if (d < TimeSpan.FromDays(1)) return F("{0} jam lalu", (int)d.TotalHours);
        return F("{0} hari lalu", (int)d.TotalDays);
    }

    // ---- Mod Teksi & Kereta Sewa, Mod E-Hailing ----

    /// <summary>Roles for tariffs, notices and platform status (API policy UrusTeksi). GUESS.</summary>
    public const string UrusTeksi = "pentadbir-sistem,pegawai-bppp";

    public static string StatusEvp(string kod) => kod switch
    {
        "SAH" => T("Sah"),
        "HAMPIR_TAMAT" => T("Hampir tamat"),
        "TAMAT" => D("Tamat"),
        "DIGANTUNG" => T("Digantung"),
        "DIBATALKAN" => T("Dibatalkan"),
        "TIADA" => T("Tiada eVP"),
        _ => kod,
    };

    public static string KelasEvp(string kod) => kod switch { "SAH" => "status baik", "HAMPIR_TAMAT" => "status amaran", _ => "status buruk" };

    public static string StatusPendaftaranEh(string kod) => kod switch { "AKTIF" => T("Aktif"), "DIGANTUNG" => T("Digantung"), "TAMAT" => D("Tamat"), _ => kod };

    public static string Bayaran(string? kod) => kod switch
    {
        "TUNAI" => T("Tunai"),
        "KAD" => T("Kad"),
        "EWALLET" => T("e-Dompet"),
        "KUPON" => T("Kupon"),
        "LAIN" => T("Lain-lain"),
        _ => "-",
    };

    public static string Ringgit(int? sen) => sen is { } s ? Ringgit(s) : "-";

    // ---- Pelepasan & Kredit Karbon ----

    /// <summary>Roles that compute, verify, issue and cancel credit statements (API policy UrusKarbon). GUESS.</summary>
    public const string UrusKarbon = "pentadbir-sistem,pegawai-bppp";

    /// <summary>Roles that may move or retire credits (API policy UrusKreditKarbon); operators their own account only.</summary>
    public const string UrusKreditKarbon = "pentadbir-sistem,pegawai-bppp,pengendali-syarikat";

    public static string StatusPenyata(string kod) => kod switch
    {
        "DRAF" => T("Draf"),
        "DISAHKAN" => T("Disahkan"),
        "DITERBITKAN" => T("Diterbitkan"),
        "DIBATALKAN" => T("Dibatalkan"),
        _ => kod,
    };

    public static string KelasPenyata(string kod) => kod switch
    {
        "DITERBITKAN" => "status baik",
        "DIBATALKAN" => "status buruk",
        "DISAHKAN" => "status amaran",
        _ => "status",
    };

    public static string JenisTransaksiKarbon(string kod) => kod switch
    {
        "TERBIT" => T("Diterbitkan"),
        "PINDAH_MASUK" => T("Pindahan masuk"),
        "PINDAH_KELUAR" => T("Pindahan keluar"),
        "TEBUS" => T("Ditebus"),
        "BATAL" => T("Dibatalkan"),
        _ => kod,
    };

    /// <summary>kg CO2e shown as tonnes with 2 decimals (e.g. "12.35 t").</summary>
    public static string Tan(decimal kg) => string.Create(CultureInfo.InvariantCulture, $"{kg / 1000m:N2} t");

    public static string Kg(decimal kg) => kg.ToString("N1", CultureInfo.InvariantCulture);

    public static string GPerKm(decimal? g) => g is { } x ? x.ToString("N0", CultureInfo.InvariantCulture) : "-";

    public static string Nombor(int n) => n.ToString("N0", CultureInfo.InvariantCulture);
}
