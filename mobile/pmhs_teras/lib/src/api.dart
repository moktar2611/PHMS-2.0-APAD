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
