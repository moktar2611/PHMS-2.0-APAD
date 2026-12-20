import 'dart:convert';

import 'package:crypto/crypto.dart';
import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:pmhs_teras/pmhs_teras.dart';
import 'package:shared_preferences/shared_preferences.dart';

String sha256Hex(String s) => sha256.convert(utf8.encode(s)).toString();

void main() {
  test('uuidV4 has the version-4 shape', () {
    final u = uuidV4();
    expect(RegExp(r'^[0-9a-f]{8}-[0-9a-f]{4}-4[0-9a-f]{3}-[89ab][0-9a-f]{3}-[0-9a-f]{12}$').hasMatch(u), isTrue);
  });

  test('times are shown in Malaysia time whatever the phone zone', () {
    expect(jam(DateTime.utc(2026, 12, 19, 23, 5)), '07:05');
    expect(jarak(750), '750 m');
    expect(jarak(1250), '1.3 km');
    expect(ringgit(1240), 'RM 12.40');
  });

  test('API validation errors carry field messages', () async {
    final api = KlienApi(
      Uri.parse('http://x/'),
      klien: MockClient(
        (r) async => http.Response(
          jsonEncode({
            'title': 'Data tidak sah',
            'errors': {
              'isi': ['Mesej kosong.'],
            },
          }),
          400,
        ),
      ),
    );
    await expectLater(api.pos('api/a', {}), throwsA(isA<RalatApi>().having((e) => e.medan['isi'], 'medan', ['Mesej kosong.'])));
  });

  group('offline queue', () {
    late SharedPreferences prefs;
    setUp(() async {
      SharedPreferences.setMockInitialValues({});
      prefs = await SharedPreferences.getInstance();
    });

    test('queues when offline, then sends in order once online and drops expired items', () async {
      var dalamTalian = false;
      final diterima = <String>[];
      final api = KlienApi(
        Uri.parse('http://x/'),
        klien: MockClient((r) async {
          if (!dalamTalian) throw http.ClientException('tiada rangkaian');
          diterima.add(jsonDecode(r.body)['isi'] as String);
          return http.Response('{}', 200);
        }),
      );
      var kini = DateTime.utc(2026, 12, 19, 8);
      final q = BarisGilir(prefs, api, jam: () => kini);

      expect(await q.hantarAtauGilir('api/m', {'isi': 'lama'}), isFalse);
      kini = kini.add(const Duration(hours: 80));
      expect(await q.hantarAtauGilir('api/m', {'isi': 'satu'}), isFalse);
      expect(await q.hantarAtauGilir('api/m', {'isi': 'dua'}), isFalse);
      expect(q.bilangan, 3);

      final gagal = await q.hantar(maksUmur: const Duration(hours: 72));
      expect(gagal.dihantar, 0);
      expect(q.bilangan, 2, reason: 'the expired item is dropped, the rest wait');

      dalamTalian = true;
      final h = await q.hantar(maksUmur: const Duration(hours: 72));
      expect(h.dihantar, 2);
      expect(h.baki, 0);
      expect(diterima, ['satu', 'dua']);
    });

    test('a rejected item (400) is reported and removed, not retried forever', () async {
      final api = KlienApi(Uri.parse('http://x/'), klien: MockClient((r) async => http.Response('{"title":"Tidak sah"}', 400)));
      final q = BarisGilir(prefs, api);
      await prefs.setString(
        'pmhs.baris_gilir',
        jsonEncode([
          ItemGilir('api/m', {'isi': 'x'}, DateTime.now()).toJson(),
        ]),
      );
      final h = await q.hantar(maksUmur: const Duration(hours: 72));
      expect(h.ditolak, hasLength(1));
      expect(q.bilangan, 0);
    });
  });

  test('server-sent events are split as they arrive, keeping an unfinished event for later', () {
    final (satu, baki) = pecahPeristiwa('event: mula\ndata: {"sesiId":"s1"}\n\nevent: token\ndata: {"t":"Hel');
    expect(satu.single.nama, 'mula');
    expect(satu.single.data['sesiId'], 's1');
    final (dua, baki2) = pecahPeristiwa('${baki}lo"}\n\nevent: tamat\ndata: {"mesejId":9}\n\n');
    expect(dua.map((e) => e.nama), ['token', 'tamat']);
    expect(dua.first.data['t'], 'Hello');
    expect(baki2, '');
  });

  test('chatbot stream refusal carries the admin text and its code', () async {
    final api = KlienApi(
      Uri.parse('http://pmhs/'),
      klien: MockClient(
        (r) async => http.Response(
          jsonEncode({'title': 'Terlalu ramai pengguna.', 'kod': 'SIBUK'}),
          429,
          headers: {'content-type': 'application/problem+json'},
        ),
      ),
    );
    await expectLater(
      api.strimPeristiwa('api/awam/sembang', {'mesej': 'hai'}).toList(),
      throwsA(isA<RalatApi>().having((e) => e.mesej, 'mesej', 'Terlalu ramai pengguna.').having((e) => e.medan['kod'], 'kod', ['SIBUK'])),
    );
  });

  test('anti-robot proof: finds the number and builds the ALTCHA-style payload', () async {
    const salt = 'abc123?expires=9999999999';
    final challenge = sha256Hex('${salt}1234');
    final api = KlienApi(
      Uri.parse('http://api.ujian/'),
      klien: MockClient((r) async {
        expect(r.url.path, '/api/awam/cabaran');
        return http.Response(
          jsonEncode({'aktif': true, 'algorithm': 'SHA-256', 'challenge': challenge, 'maxnumber': 5000, 'salt': salt, 'signature': 'tt'}),
          200,
          headers: {'content-type': 'application/json'},
        );
      }),
    );
    final bukti = await buktiAntiRobot(api);
    final d = jsonDecode(utf8.decode(base64.decode(bukti!))) as Map;
    expect(d['number'], 1234);
    expect(d['signature'], 'tt');
    expect(d['challenge'], challenge);
  });

  test('anti-robot proof: none needed when the server has it switched off', () async {
    final api = KlienApi(
      Uri.parse('http://api.ujian/'),
      klien: MockClient((r) async => http.Response('{"aktif":false}', 200, headers: {'content-type': 'application/json'})),
    );
    expect(await buktiAntiRobot(api), isNull);
  });
}
