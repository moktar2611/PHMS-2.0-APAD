/// Settings of the public chatbot "Tanya APAD" in one language (GET api/awam/sembang/status), all set by APAD administrators.
class StatusChatbotAwam {
  StatusChatbotAwam({
    required this.aktif,
    required this.paparAplikasi,
    required this.salam,
    required this.penafian,
    required this.dimatikan,
    required this.sibuk,
    required this.cadangan,
    required this.panjangMesejMaks,
  });

  factory StatusChatbotAwam.json(Map<String, dynamic> j) => StatusChatbotAwam(
    aktif: j['aktif'] == true,
    paparAplikasi: j['paparAplikasi'] == true,
    salam: '${j['salam'] ?? ''}',
    penafian: '${j['penafian'] ?? ''}',
    dimatikan: '${j['dimatikan'] ?? ''}',
    sibuk: '${j['sibuk'] ?? ''}',
    cadangan: ((j['cadangan'] as List?) ?? []).map((e) => '$e').toList(),
    panjangMesejMaks: (j['panjangMesejMaks'] as num?)?.toInt() ?? 500,
  );

  final bool aktif;
  final bool paparAplikasi;
  final String salam;
  final String penafian;
  final String dimatikan;
  final String sibuk;
  final List<String> cadangan;
  final int panjangMesejMaks;
}

/// A passage or a piece of live data an answer was based on, shown under the answer.
class SumberJawapan {
  SumberJawapan(this.no, this.tajuk, this.pautan);

  factory SumberJawapan.json(Map<String, dynamic> j) =>
      SumberJawapan((j['no'] as num?)?.toInt() ?? 0, '${j['tajuk'] ?? ''}', (j['pautan'] ?? j['sumber']) as String?);

  final int no;
  final String tajuk;

  /// A portal page (live data) or the source URL (passages), when there is one.
  final String? pautan;
}

/// One message in the chat as the app shows it.
class MesejSembang {
  MesejSembang.pengguna(this.teks) : pengguna = true;
  MesejSembang.pembantu() : pengguna = false, teks = '';

  final bool pengguna;
  String teks;
  List<SumberJawapan> sumber = [];
  int? mesejId;
  int? nilai;
  String? ralat;
  bool menaip = false;
}
