import 'format.dart';

int _i(Object? v) => (v as num?)?.toInt() ?? 0;
double _d(Object? v) => (v as num).toDouble();
List<Map<String, dynamic>> _l(Object? v) => (v as List? ?? const []).cast<Map<String, dynamic>>();

class ProfilPemandu {
  ProfilPemandu.json(Map<String, dynamic> j)
    : nama = j['nama'] as String,
      noKpBertopeng = j['noKpBertopeng'] as String,
      status = j['status'] as String,
      namaSyarikat = j['namaSyarikat'] as String?,
      psv = (j['psv'] as Map?)?['status'] as String?,
      psvLuput = tarikhAtauNull((j['psv'] as Map?)?['tarikhLuput']),
      gdl = (j['gdl'] as Map?)?['status'] as String?,
      skor = _i(j['skor']),
      kategoriRisiko = j['kategoriRisiko'] as String,
      noPendaftaran = j['noPendaftaran'] as String?,
      modKenderaan = j['modKenderaan'] as String?,
      jumlahMata = _i(j['jumlahMata']),
      mataBulanIni = _i(j['mataBulanIni']),
      semakanKenderaanLulus = j['semakanKenderaanLulus'] as bool? ?? false,
      semakanPemanduLulus = j['semakanPemanduLulus'] as bool? ?? false,
      mesejBelumDibaca = _i(j['mesejBelumDibaca']);
  final String nama;
  final String noKpBertopeng;
  final String status;
  final String? namaSyarikat;
  final String? psv;
  final DateTime? psvLuput;
  final String? gdl;
  final int skor;
  final String kategoriRisiko;
  final String? noPendaftaran;
  final String? modKenderaan;
  final int jumlahMata;
  final int mataBulanIni;
  final bool semakanKenderaanLulus;
  final bool semakanPemanduLulus;
  final int mesejBelumDibaca;
}

class TetapanAplikasi {
  TetapanAplikasi.json(Map<String, dynamic> j)
    : jamMaksLuarTalian = _i(j['jamMaksLuarTalian']),
      saizMaksTandatanganKb = _i(j['saizMaksTandatanganKb']),
      radiusKemudahanM = _i(j['radiusKemudahanM']),
      selangMuatSemulaSaat = _i(j['selangMuatSemulaSaat']);
  TetapanAplikasi.lalai() : jamMaksLuarTalian = 72, saizMaksTandatanganKb = 200, radiusKemudahanM = 5000, selangMuatSemulaSaat = 30;
  final int jamMaksLuarTalian;
  final int saizMaksTandatanganKb;
  final int radiusKemudahanM;
  final int selangMuatSemulaSaat;
}

class TugasanBas {
  TugasanBas.json(Map<String, dynamic> j)
    : kodLaluan = j['kodLaluan'] as String,
      namaLaluan = j['namaLaluan'] as String,
      noPendaftaran = j['noPendaftaran'] as String?,
      rancangBertolak = masa(j['rancangBertolak']),
      rancangTiba = masa(j['rancangTiba']),
      status = j['status'] as String,
      hentianPertama = j['hentianPertama'] as String,
      hentianAkhir = j['hentianAkhir'] as String;
  final String kodLaluan;
  final String namaLaluan;
  final String? noPendaftaran;
  final DateTime rancangBertolak;
  final DateTime rancangTiba;
  final String status;
  final String hentianPertama;
  final String hentianAkhir;
}

class TugasanBarangan {
  TugasanBarangan.json(Map<String, dynamic> j)
    : noRujukan = j['noRujukan'] as String,
      noPendaftaran = j['noPendaftaran'] as String,
      jenisMuatan = j['jenisMuatan'] as String,
      asalNama = j['asalNama'] as String,
      destinasiNama = j['destinasiNama'] as String,
      eta = tarikhAtauNull(j['eta']),
      status = j['status'] as String;
  final String noRujukan;
  final String noPendaftaran;
  final String jenisMuatan;
  final String asalNama;
  final String destinasiNama;
  final DateTime? eta;
  final String status;
}

class Tugasan {
  Tugasan.json(Map<String, dynamic> j)
    : bas = _l(j['bas']).map(TugasanBas.json).toList(),
      barangan = _l(j['barangan']).map(TugasanBarangan.json).toList();
  final List<TugasanBas> bas;
  final List<TugasanBarangan> barangan;
}

class ItemKodRingkas {
  ItemKodRingkas(this.kod, this.nama);
  factory ItemKodRingkas.json(Map<String, dynamic> j) => ItemKodRingkas(j['kod'] as String, j['nama'] as String);
  final String kod;
  final String nama;
}

class SenaraiSemakan {
  SenaraiSemakan.json(Map<String, dynamic> j)
    : kenderaan = _l(j['kenderaan']).map(ItemKodRingkas.json).toList(),
      pemandu = _l(j['pemandu']).map(ItemKodRingkas.json).toList();
  final List<ItemKodRingkas> kenderaan;
  final List<ItemKodRingkas> pemandu;
}

class MesejApl {
  MesejApl.json(Map<String, dynamic> j)
    : arah = j['arah'] as String,
      pengirim = j['pengirim'] as String,
      isi = j['isi'] as String,
      masaHantar = masa(j['masa']);
  MesejApl.tempatan(this.isi, this.masaHantar) : arah = 'DARI_PEMANDU', pengirim = '';
  final String arah;
  final String pengirim;
  final String isi;
  final DateTime masaHantar;
  bool get dariSaya => arah == 'DARI_PEMANDU';
}

class KemudahanApl {
  KemudahanApl.json(Map<String, dynamic> j)
    : nama = j['nama'] as String,
      kategori = j['kategori'] as String,
      namaKategori = j['namaKategori'] as String,
      latitud = _d(j['latitud']),
      longitud = _d(j['longitud']),
      alamat = j['alamat'] as String?,
      jarakM = _i(j['jarakM']);
  final String nama;
  final String kategori;
  final String namaKategori;
  final double latitud;
  final double longitud;
  final String? alamat;
  final int jarakM;
}

class RekodMata {
  RekodMata.json(Map<String, dynamic> j)
    : tarikh = DateTime.parse(j['tarikh'] as String),
      namaSebab = j['namaSebab'] as String,
      mata = _i(j['mata']),
      butiran = j['butiran'] as String?;
  final DateTime tarikh;
  final String namaSebab;
  final int mata;
  final String? butiran;
}
