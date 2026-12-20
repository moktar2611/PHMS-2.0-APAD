namespace Pmhs.Api.Pemandu;

// ---- Stored rows / building blocks ----

public sealed record Lesen(string Jenis, string Kelas, DateOnly? TarikhLuput, string Status, string Sumber, DateTimeOffset DikemasKiniPada);

public sealed record RekodPemandu(long Id, string Jenis, string Sumber, DateOnly Tarikh, string? Rujukan, string Keputusan, string? Keterangan,
    DateTimeOffset DiciptaPada, string DiciptaOleh);

public sealed record Penugasan(long Id, Guid PemanduId, string? NamaPemandu, string NoPendaftaran, string SyarikatId,
    DateTimeOffset Mula, DateTimeOffset? Tamat, string DiciptaOleh);

/// <summary>Licence status for one type: the best licence of that type (SAH first, then the latest expiry).</summary>
public sealed record StatusLesen(string Status, DateOnly? TarikhLuput);

/// <summary>Driver performance from SF-TB alerts during assignments, upheld complaints and unpaid summonses.</summary>
public sealed record Prestasi(int Skor, string KategoriRisiko, int TetingkapHari, IReadOnlyDictionary<string, int> AmaranMengikutJenis,
    int AduanBerasas, int SamanBelumSelesai, int Hentaman);

/// <summary>
/// The summary an operator pays for and agency systems read: status and performance, not the full record
/// (proposal s.5.3: "ringkasan prestasi pemandu (bukan rekod penuh)").
/// </summary>
public sealed record RingkasanPemandu(
    Guid Id, string Nama, string NoKpBertopeng, string? SyarikatId, string? NamaSyarikat, string Status,
    StatusLesen? LesenPsv, StatusLesen? LesenGdl, string StatusSaringan, DateOnly? TarikhSaringan,
    Prestasi Prestasi, DateTimeOffset? AgensiDisemakPada, IReadOnlyList<string> AgensiGagal);

/// <summary>Full profile for APAD officers.</summary>
public sealed record ProfilPemandu(
    Guid Id, string NoKp, string Nama, string? NoTelefon, string? SyarikatId, string? NamaSyarikat, string Status, string KodQr,
    DateTimeOffset? AgensiDisemakPada, DateTimeOffset DiciptaPada, string DiciptaOleh,
    IReadOnlyList<Lesen> Lesen, IReadOnlyList<RekodPemandu> Rekod, IReadOnlyList<Penugasan> Penugasan,
    IReadOnlyList<AduanRingkas> Aduan, RingkasanPemandu Ringkasan);

public sealed record PemanduSenarai(Guid Id, string NoKp, string Nama, string? SyarikatId, string? NamaSyarikat, string Status,
    string? StatusPsv, DateOnly? PsvLuput, string? KenderaanSemasa, DateTimeOffset? AgensiDisemakPada);

public sealed record HalamanPemandu(int Halaman, bool AdaSeterusnya, IReadOnlyList<PemanduSenarai> Pemandu);

// ---- Inputs ----

public sealed record PemanduMasuk(string NoKp, string Nama, string? NoTelefon, string? SyarikatId, string Status = "AKTIF");

public sealed record PemanduPengendaliMasuk(string NoKp, string Nama, string? NoTelefon);

public sealed record RekodDisiplinMasuk(DateOnly Tarikh, string Keputusan, string? Keterangan, string? Rujukan);

public sealed record PenugasanMasuk(Guid PemanduId, string NoPendaftaran);

public sealed record HasilSegerak(DateTimeOffset? AgensiDisemakPada, IReadOnlyList<string> AgensiGagal);

// ---- Modul Pengendali ----

public sealed record CarianMasuk(string NoKp, string Tujuan, bool Akuan);

public sealed record HasilCarian(long CarianId, bool Dijumpai, int CajSen, bool CajBaharu, DateTimeOffset BolehDilihatHingga, RingkasanPemandu? Ringkasan);

public sealed record CarianSejarah(long Id, DateTimeOffset Masa, string Pengguna, string Tujuan, Guid? PemanduId, string? NamaPemandu,
    string? NoKpBertopeng, int CajSen, string? NoBil);

public sealed record Bil(long Id, string NoBil, string SyarikatId, string? NamaSyarikat, DateOnly Bulan, int BilanganCarian, int JumlahSen,
    string Status, string? RujukanGerbang, string? RujukanBayaran, DateTimeOffset DijanaPada, string DijanaOleh, DateTimeOffset? DibayarPada);

public sealed record JanaBilMasuk(string Bulan);

public sealed record BayarBilMasuk(string RujukanBayaran);

public sealed record HasilJanaBil(int BilDijana, IReadOnlyList<Bil> Bil, IReadOnlyList<string> GerbangGagal);

// ---- Modul Awam ----

public sealed record PemanduAwam(string Nama, string Status, string? NamaSyarikat, string? SyarikatId, StatusLesen? LesenPsv, StatusLesen? LesenGdl,
    int Skor, string KategoriRisiko, int TetingkapHari, int AduanBerasas, int Hentaman, PenilaianRingkas? PenilaianSyarikat, DateTimeOffset? DisemakPada);

public sealed record PenilaianRingkas(double Purata, int Bilangan);

public sealed record AduanAwamMasuk(string? KodQr, string? NoPendaftaran, string Kategori, string Keterangan, DateTimeOffset? MasaKejadian,
    string? LokasiKejadian, string? NamaPengadu, string? TelefonPengadu, string? EmelPengadu, string? Bukti = null);

public sealed record AduanDiterima(string NoRujukan);

public sealed record StatusAduanAwam(string NoRujukan, string Kategori, string Status, DateTimeOffset DiciptaPada, DateTimeOffset DikemasKiniPada, string? CatatanPegawai);

public sealed record PenilaianMasuk(string? KodQr, string? SyarikatId, int Bintang, string? Ulasan, string? Bukti = null);

public sealed record Pengumuman(int Id, string Tajuk, string Isi, DateTimeOffset Mula, DateTimeOffset? Tamat, bool Aktif, DateTimeOffset DikemasKiniPada);

public sealed record PengumumanMasuk(string Tajuk, string Isi, DateTimeOffset? Mula, DateTimeOffset? Tamat, bool Aktif = true);

// ---- Aduan (officers) ----

public sealed record AduanRingkas(long Id, string NoRujukan, string Kategori, string Status, bool? Berasas, Guid? PemanduId, string? NamaPemandu,
    string? SyarikatId, string? NoPendaftaran, DateTimeOffset DiciptaPada, DateTimeOffset DikemasKiniPada);

public sealed record AduanPenuh(long Id, string NoRujukan, string Kategori, string Keterangan, string Status, bool? Berasas,
    Guid? PemanduId, string? NamaPemandu, string? SyarikatId, string? NamaSyarikat, string? NoPendaftaran,
    DateTimeOffset? MasaKejadian, string? LokasiKejadian, string? NamaPengadu, string? TelefonPengadu, string? EmelPengadu,
    string? CatatanPegawai, string? DitugaskanKepada, DateTimeOffset DiciptaPada, DateTimeOffset DikemasKiniPada, string? DikemasKiniOleh);

public sealed record HalamanAduan(int Halaman, bool AdaSeterusnya, IReadOnlyList<AduanRingkas> Aduan);

public sealed record KemasKiniAduanMasuk(string Status, bool? Berasas, string? CatatanPegawai, string? DitugaskanKepada);

// ---- Integrasi ----

public sealed record StatusIntegrasi(string Arah, string Sistem, string? Nama, bool? Stub, DateTimeOffset? PanggilanTerakhir, DateTimeOffset? BerjayaTerakhir,
    string? RalatTerakhir, int Panggilan24j, int Gagal24j, int? PurataMs24j);

public sealed record HasilUjiCapaian(string Sistem, bool Berjaya, int TempohMs, string? Ralat);

// ---- External API v1 ----

public sealed record StatusPemanduLuaran(string NoKp, string Nama, string Status, string? SyarikatId, StatusLesen? LesenPsv, StatusLesen? LesenGdl,
    string StatusSaringan, DateOnly? TarikhSaringan, int SamanBelumSelesai, int AduanBerasas, int Skor, string KategoriRisiko, int TetingkapHari,
    DateTimeOffset? AgensiDisemakPada);

public sealed record PrestasiSyarikatLuaran(string SyarikatId, string Nama, bool Aktif, int BilanganPemandu, int PemanduRisikoTinggi,
    int PemanduLesenPsvTidakSah, int PemanduSaringanGagal, int Amaran30Hari, int AmaranBelumDiakui, int AduanBerasas90Hari, PenilaianRingkas? PenilaianAwam);
