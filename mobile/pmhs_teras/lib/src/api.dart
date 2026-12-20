import 'dart:convert';
import 'dart:math';

import 'package:http/http.dart' as http;

/// Error from the PMHS API, with the field messages of a validation problem (HTTP 400) when there are any.
class RalatApi implements Exception {
  RalatApi(this.status, this.mesej, [this.medan = const {}]);

  final int status;
  final String mesej;
  final Map<String, List<String>> medan;

  /// True when the request never reached the server (no network), so it can be queued and retried.
  bool get rangkaian => status == 0;

  @override
  String toString() => medan.isEmpty ? mesej : '$mesej ${medan.values.expand((e) => e).join(' ')}';
}

/// Small JSON client for the PMHS API. [token] is called before each request so a refreshed
/// access token is always used; it returns null for the anonymous public API.
class KlienApi {
  KlienApi(this.asas, {this.token, http.Client? klien, this.tamatMasa = const Duration(seconds: 20)}) : _klien = klien ?? http.Client();

  final Uri asas;
  final Future<String?> Function()? token;
  final Duration tamatMasa;
  final http.Client _klien;

  Uri uri(String laluan, [Map<String, Object?> pertanyaan = const {}]) {
    final q = <String, dynamic>{};
    pertanyaan.forEach((k, v) {
      if (v == null) return;
      q[k] = v is Iterable ? v.map((e) => '$e').toList() : '$v';
    });
    final base = asas.toString().endsWith('/') ? asas.toString() : '${asas.toString()}/';
    final u = Uri.parse(base).resolve(laluan.startsWith('/') ? laluan.substring(1) : laluan);
    return q.isEmpty ? u : u.replace(queryParameters: q);
  }

  Future<Map<String, String>> _pengepala() async {
    final h = {'Accept': 'application/json', 'Content-Type': 'application/json'};
    final t = await token?.call();
    if (t != null) h['Authorization'] = 'Bearer $t';
    return h;
  }

  Future<dynamic> dapat(String laluan, [Map<String, Object?> pertanyaan = const {}]) async =>
      _hantar(() async => _klien.get(uri(laluan, pertanyaan), headers: await _pengepala()));

  Future<dynamic> pos(String laluan, Object? badan) async =>
      _hantar(() async => _klien.post(uri(laluan), headers: await _pengepala(), body: jsonEncode(badan)));

  /// POSTs [badan] and yields the server-sent events of the answer as (event name, JSON data) pairs.
  /// A refusal before the stream starts (status not 2xx, or not text/event-stream) throws [RalatApi] with the problem's
  /// title, and its "kod" (e.g. DIMATIKAN, SIBUK, SESI_PENUH) in [RalatApi.medan] under 'kod'.
  Stream<PeristiwaSse> strimPeristiwa(String laluan, Object? badan) async* {
    final req = http.Request('POST', uri(laluan))
      ..headers.addAll({...await _pengepala(), 'Accept': 'text/event-stream'})
      ..body = jsonEncode(badan);
    http.StreamedResponse r;
    try {
      r = await _klien.send(req).timeout(tamatMasa);
    } catch (e) {
      throw RalatApi(0, 'Tiada sambungan ke pelayan PMHS.');
    }
    final jenis = r.headers['content-type'] ?? '';
    if (r.statusCode < 200 || r.statusCode >= 300 || !jenis.startsWith('text/event-stream')) {
      final teks = await r.stream.bytesToString();
      var mesej = 'Ralat ${r.statusCode}';
      final medan = <String, List<String>>{};
      try {
        final j = jsonDecode(teks);
        if (j is Map) {
          mesej = (j['title'] ?? j['detail'] ?? mesej).toString();
          if (j['kod'] != null) medan['kod'] = ['${j['kod']}'];
          final e = j['errors'];
          if (e is Map) e.forEach((k, v) => medan['$k'] = (v as List).map((x) => '$x').toList());
        }
      } catch (_) {}
      throw RalatApi(r.statusCode, mesej, medan);
    }
    var penimbal = '';
    await for (final cebisan in r.stream.transform(utf8.decoder)) {
      penimbal += cebisan;
      final (peristiwa, baki) = pecahPeristiwa(penimbal);
      penimbal = baki;
      yield* Stream.fromIterable(peristiwa);
    }
  }

  Future<dynamic> _hantar(Future<http.Response> Function() buat) async {
    http.Response r;
    try {
      r = await buat().timeout(tamatMasa);
    } catch (e) {
      throw RalatApi(0, 'Tiada sambungan ke pelayan PMHS.');
    }
    final teks = utf8.decode(r.bodyBytes);
    dynamic json;
    if (teks.isNotEmpty) {
      try {
        json = jsonDecode(teks);
      } catch (_) {
        json = null;
      }
    }
    if (r.statusCode >= 200 && r.statusCode < 300) return json;
    final medan = <String, List<String>>{};
    var mesej = 'Ralat ${r.statusCode}';
    if (json is Map) {
      mesej = (json['detail'] ?? json['title'] ?? mesej).toString();
      final e = json['errors'];
      if (e is Map) {
        e.forEach((k, v) => medan['$k'] = (v as List).map((x) => '$x').toList());
      }
    }
    if (r.statusCode == 401) mesej = 'Sesi tamat. Sila log masuk semula.';
    if (r.statusCode == 429) mesej = 'Terlalu banyak permintaan. Cuba sebentar lagi.';
    throw RalatApi(r.statusCode, mesej, medan);
  }
}

/// Random version-4 UUID used as the client id that makes queued POSTs idempotent on the server.
String uuidV4([Random? rawak]) {
  final r = rawak ?? Random.secure();
  final b = List<int>.generate(16, (_) => r.nextInt(256));
  b[6] = (b[6] & 0x0f) | 0x40;
  b[8] = (b[8] & 0x3f) | 0x80;
  final h = b.map((x) => x.toRadixString(16).padLeft(2, '0')).join();
  return '${h.substring(0, 8)}-${h.substring(8, 12)}-${h.substring(12, 16)}-${h.substring(16, 20)}-${h.substring(20)}';
}

/// One server-sent event: its name and JSON data.
typedef PeristiwaSse = ({String nama, Map<String, dynamic> data});

/// Splits complete events ("event: x\ndata: {...}\n\n") off the front of [penimbal]; returns them and the unfinished rest.
(List<PeristiwaSse>, String) pecahPeristiwa(String penimbal) {
  final hasil = <PeristiwaSse>[];
  var i = penimbal.indexOf('\n\n');
  while (i >= 0) {
    final blok = penimbal.substring(0, i);
    penimbal = penimbal.substring(i + 2);
    String? nama;
    String? data;
    for (final b in blok.split('\n')) {
      if (b.startsWith('event:')) nama = b.substring(6).trim();
      if (b.startsWith('data:')) data = b.substring(5).trim();
    }
    if (nama != null && data != null) {
      try {
        final j = jsonDecode(data);
        if (j is Map<String, dynamic>) hasil.add((nama: nama, data: j));
      } catch (_) {}
    }
    i = penimbal.indexOf('\n\n');
  }
  return (hasil, penimbal);
}
