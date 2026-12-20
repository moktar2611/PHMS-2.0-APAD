import 'format.dart';

double _d(Object? v) => (v as num).toDouble();
int _i(Object? v) => (v as num?)?.toInt() ?? 0;
List<Map<String, dynamic>> _l(Object? v) => (v as List? ?? const []).cast<Map<String, dynamic>>();

/// A stop or place from /api/jp/v1/cari.
class Lokasi {
  Lokasi({required this.jenis, this.kod, required this.nama, this.kategori, required this.latitud, required this.longitud});
  factory Lokasi.json(Map<String, dynamic> j) => Lokasi(
    jenis: j['jenis'] as String,
    kod: j['kod'] as String?,
    nama: j['nama'] as String,
    kategori: j['kategori'] as String?,
    latitud: _d(j['latitud']),
    longitud: _d(j['longitud']),
  );
  final String jenis;
  final String? kod;
  final String nama;
  final String? kategori;
  final double latitud;
  final double longitud;

  /// A bus stop or a rail/ferry station (both have a departure board).
  bool get hentian => jenis == 'HENTIAN' || jenis == 'STESEN';
  bool get stesen => jenis == 'STESEN';
}

/// Parses "#RRGGBB" into a 32-bit ARGB value; null when missing or malformed.
int? warnaHex(String? hex) {
  if (hex == null || hex.length != 7 || !hex.startsWith('#')) return null;
  final v = int.tryParse(hex.substring(1), radix: 16);
  return v == null ? null : 0xFF000000 | v;
}

/// A public mode from /api/jp/v1/mod (bus, MRT, LRT, Monorel, ERL, KTM, ferry ...), with its display group and colour.
class ModAwam {
  ModAwam(this.kod, this.nama, {this.namaEn, this.kumpulan = 'BAS', this.warna});
  factory ModAwam.json(Map<String, dynamic> j) => ModAwam(
    j['kod'] as String,
    j['nama'] as String,
    namaEn: j['namaEn'] as String?,
    kumpulan: j['kumpulan'] as String? ?? 'BAS',
    warna: j['warna'] as String?,
  );
  final String kod;
  final String nama;
  final String? namaEn;

  /// BAS, REL, FERI, TEKSI, EHAILING or LAIN.
  final String kumpulan;
  final String? warna;
  String namaUntuk(bool en) => en && (namaEn ?? '').isNotEmpty ? namaEn! : nama;
}

/// How to reach the first station and leave the last one, from /api/jp/v1/sambungan (JALAN, TEKSI, EHAILING).
class PilihanSambungan {
  PilihanSambungan.json(Map<String, dynamic> j)
    : kod = j['kod'] as String,
      nama = j['nama'] as String,
      namaEn = j['namaEn'] as String? ?? j['nama'] as String,
      warna = j['warna'] as String?;
  final String kod;
  final String nama;
  final String namaEn;
  final String? warna;
}

/// A booking link for a taxi or e-hailing leg; the template holds {dari_lat} {dari_lon} {ke_lat} {ke_lon} {dari_nama} {ke_nama}.
class PautanTempahan {
  PautanTempahan.json(Map<String, dynamic> j)
    : nama = j['nama'] as String,
      jenis = j['jenis'] as String,
      templatUrl = j['templatUrl'] as String;
  final String nama;
  final String jenis;
  final String templatUrl;

  String url(double dariLat, double dariLon, String dariNama, double keLat, double keLon, String keNama) => templatUrl
      .replaceAll('{dari_lat}', dariLat.toStringAsFixed(6))
      .replaceAll('{dari_lon}', dariLon.toStringAsFixed(6))
      .replaceAll('{ke_lat}', keLat.toStringAsFixed(6))
      .replaceAll('{ke_lon}', keLon.toStringAsFixed(6))
      .replaceAll('{dari_nama}', Uri.encodeComponent(dariNama))
      .replaceAll('{ke_nama}', Uri.encodeComponent(keNama));
}

class HentianDekat {
  HentianDekat.json(Map<String, dynamic> j)
    : kod = j['kod'] as String,
      nama = j['nama'] as String,
      latitud = _d(j['latitud']),
      longitud = _d(j['longitud']),
      jarakM = _i(j['jarakM']),
      mesraOku = j['mesraOku'] as bool? ?? false;
  final String kod;
  final String nama;
  final double latitud;
  final double longitud;
  final int jarakM;
  final bool mesraOku;
}

class NotisJp {
  NotisJp.json(Map<String, dynamic> j)
    : jenis = j['jenis'] as String,
      namaJenis = j['namaJenis'] as String,
      tajuk = j['tajuk'] as String,
      isi = j['isi'] as String,
      tajukEn = j['tajukEn'] as String?,
      isiEn = j['isiEn'] as String?,
      kodLaluan = j['kodLaluan'] as String?,
      kodHentian = j['kodHentian'] as String?,
      mula = masa(j['mula']);
  final String jenis;
  final String namaJenis;
  final String tajuk;
  final String isi;
  final String? tajukEn;
  final String? isiEn;
  final String? kodLaluan;
  final String? kodHentian;
  final DateTime mula;
  String tajukUntuk(bool en) => en && (tajukEn ?? '').isNotEmpty ? tajukEn! : tajuk;
  String isiUntuk(bool en) => en && (isiEn ?? '').isNotEmpty ? isiEn! : isi;
}

class KetibaanBas {
  KetibaanBas.json(Map<String, dynamic> j)
    : perjalananId = _i(j['perjalananId']),
      kodLaluan = j['kodLaluan'] as String,
      namaLaluan = j['namaLaluan'] as String,
      destinasi = j['destinasi'] as String,
      jadual = masa(j['jadual']),
      jangkaan = masa(j['jangkaan']),
      lewatMinit = _i(j['lewatMinit']),
      status = j['status'] as String,
      noPendaftaran = j['noPendaftaran'] as String?,
      langsung = j['langsung'] as bool? ?? false,
      mod = j['mod'] as String?,
      warna = j['warna'] as String?,
      platform = j['platform'] as String?;
  final int perjalananId;
  final String kodLaluan;
  final String namaLaluan;
  final String destinasi;
  final DateTime jadual;
  final DateTime jangkaan;
  final int lewatMinit;
  final String status;
  final String? noPendaftaran;
  final bool langsung;

  /// Mode name for timetable services (e.g. "LRT"); null for PMHS buses.
  final String? mod;
  final String? warna;
  final String? platform;
}

class PapanKetibaan {
  PapanKetibaan.json(Map<String, dynamic> j)
    : kod = j['kod'] as String,
      nama = j['nama'] as String,
      mesraOku = j['mesraOku'] as bool? ?? false,
      masaData = masa(j['masa']),
      ketibaan = _l(j['ketibaan']).map(KetibaanBas.json).toList(),
      notis = _l(j['notis']).map(NotisJp.json).toList();
  final String kod;
  final String nama;
  final bool mesraOku;
  final DateTime masaData;
  final List<KetibaanBas> ketibaan;
  final List<NotisJp> notis;
}

class HentianKaki {
  HentianKaki.json(Map<String, dynamic> j) : kod = j['kod'] as String, nama = j['nama'] as String, masaHentian = masa(j['masa']);
  final String kod;
  final String nama;
  final DateTime masaHentian;
}

class Kaki {
  Kaki.json(Map<String, dynamic> j)
    : jenis = j['jenis'] as String,
      dariNama = j['dariNama'] as String,
      keNama = j['keNama'] as String,
      dariLat = _d(j['dariLat']),
      dariLon = _d(j['dariLon']),
      keLat = _d(j['keLat']),
      keLon = _d(j['keLon']),
      mula = masa(j['mula']),
      tamat = masa(j['tamat']),
      jarakM = _i(j['jarakM']),
      perjalananId = (j['perjalananId'] as num?)?.toInt(),
      kodLaluan = j['kodLaluan'] as String?,
      namaLaluan = j['namaLaluan'] as String?,
      noPendaftaran = j['noPendaftaran'] as String?,
      lewatSaat = _i(j['lewatSaat']),
      hentian = _l(j['hentian']).map(HentianKaki.json).toList(),
      mod = j['mod'] as String?,
      sumber = j['sumber'] as String?,
      pengendali = j['pengendali'] as String?,
      warna = j['warna'] as String?,
      warnaTeks = j['warnaTeks'] as String?,
      papanTanda = j['papanTanda'] as String?,
      tambangSen = (j['tambangSen'] as num?)?.toInt(),
      minitMenunggu = _i(j['minitMenunggu']);
  final String jenis;
  final String dariNama;
  final String keNama;
  final double dariLat, dariLon, keLat, keLon;
  final DateTime mula;
  final DateTime tamat;
  final int jarakM;
  final int? perjalananId;
  final String? kodLaluan;
  final String? namaLaluan;
  final String? noPendaftaran;
  final int lewatSaat;
  final List<HentianKaki> hentian;
  final String? mod;

  /// "GTFS" for imported timetables (scheduled times only), null for PMHS buses with live times.
  final String? sumber;
  final String? pengendali;
  final String? warna;
  final String? warnaTeks;
  final String? papanTanda;

  /// Estimated fare of a taxi / e-hailing leg.
  final int? tambangSen;
  final int minitMenunggu;
  bool get bas => jenis == 'BAS';

  /// A ride on a scheduled service: PMHS bus or a timetable (rail, ferry, other buses).
  bool get kenderaan => jenis == 'BAS' || jenis == 'TRANSIT';

  /// A taxi or e-hailing leg.
  bool get kereta => jenis == 'TEKSI' || jenis == 'EHAILING';
  bool get jadualSahaja => sumber == 'GTFS';
  int get minit => tamat.difference(mula).inMinutes;
}

class CadanganPerjalanan {
  CadanganPerjalanan.json(Map<String, dynamic> j)
    : bertolak = masa(j['bertolak']),
      tiba = masa(j['tiba']),
      minitJumlah = _i(j['minitJumlah']),
      pertukaran = _i(j['pertukaran']),
      jalanM = _i(j['jalanM']),
      kaki = _l(j['kaki']).map(Kaki.json).toList(),
      tambangKeretaSen = (j['tambangKeretaSen'] as num?)?.toInt();
  final DateTime bertolak;
  final DateTime tiba;
  final int minitJumlah;
  final int pertukaran;
  final int jalanM;
  final List<Kaki> kaki;
  final int? tambangKeretaSen;
}

class AnggaranTeksi {
  AnggaranTeksi.json(Map<String, dynamic> j)
    : kategori = j['kategori'] as String? ?? '',
      nama = j['nama'] as String,
      tambangSen = _i(j['tambangSen']),
      minit = _i(j['minit']),
      jarakKm = _d(j['jarakKm']);

  /// Taxi category code, or EHAILING for the e-hailing estimate.
  final String kategori;
  final String nama;
  final int tambangSen;
  final int minit;
  final double jarakKm;
}

class HasilPerancang {
  HasilPerancang.json(Map<String, dynamic> j)
    : cadangan = _l(j['cadangan']).map(CadanganPerjalanan.json).toList(),
      teksi = _l(j['teksi']).map(AnggaranTeksi.json).toList(),
      notis = _l(j['notis']).map(NotisJp.json).toList(),
      tempahan = _l(j['tempahan']).map(PautanTempahan.json).toList(),
      atribusi = (j['atribusi'] as List? ?? const []).cast<String>();
  final List<CadanganPerjalanan> cadangan;
  final List<AnggaranTeksi> teksi;
  final List<NotisJp> notis;
  final List<PautanTempahan> tempahan;

  /// Data credits required by the imported timetable feeds.
  final List<String> atribusi;
  List<PautanTempahan> tempahanUntuk(String jenis) => tempahan.where((p) => p.jenis == jenis).toList();
}

class HentianGarisMasa {
  HentianGarisMasa.json(Map<String, dynamic> j)
    : nama = j['nama'] as String,
      rancang = masa(j['rancang']),
      jangkaan = masa(j['jangkaan']),
      sebenar = tarikhAtauNull(j['sebenar']);
  final String nama;
  final DateTime rancang;
  final DateTime jangkaan;
  final DateTime? sebenar;
}

class GarisMasa {
  GarisMasa.json(Map<String, dynamic> j)
    : kodLaluan = j['kodLaluan'] as String,
      namaLaluan = j['namaLaluan'] as String,
      status = j['status'] as String,
      noPendaftaran = j['noPendaftaran'] as String?,
      lewatMinit = _i(j['lewatMinit']),
      hentian = _l(j['hentian']).map(HentianGarisMasa.json).toList();
  final String kodLaluan;
  final String namaLaluan;
  final String status;
  final String? noPendaftaran;
  final int lewatMinit;
  final List<HentianGarisMasa> hentian;
}
