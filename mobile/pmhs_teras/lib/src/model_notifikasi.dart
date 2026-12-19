import 'format.dart';

/// One in-app notification from GET /api/notifikasi (same API as the portal bell).
class Notifikasi {
  Notifikasi.json(Map<String, dynamic> j)
    : id = (j['id'] as num).toInt(),
      jenis = j['jenis'] as String,
      namaJenis = j['namaJenis'] as String,
      tahap = j['tahap'] as String,
      tajuk = j['tajuk'] as String,
      isi = j['isi'] as String,
      diciptaPada = masa(j['diciptaPada']),
      dibaca = j['dibaca'] as bool? ?? false;
  final int id;
  final String jenis;
  final String namaJenis;
  final String tahap;
  final String tajuk;
  final String isi;
  final DateTime diciptaPada;
  bool dibaca;

  bool get penting => tahap == 'TINGGI' || tahap == 'KRITIKAL';
}

class PetiNotifikasi {
  PetiNotifikasi.json(Map<String, dynamic> j)
    : belumDibaca = (j['belumDibaca'] as num?)?.toInt() ?? 0,
      terkiniId = (j['terkiniId'] as num?)?.toInt() ?? 0,
      selangSaat = (j['selangSaat'] as num?)?.toInt() ?? 15,
      item = (j['item'] as List? ?? const []).cast<Map<String, dynamic>>().map(Notifikasi.json).toList();
  final int belumDibaca;
  final int terkiniId;
  final int selangSaat;
  final List<Notifikasi> item;
}
