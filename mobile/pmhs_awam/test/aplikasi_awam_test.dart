import 'dart:convert';

import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:pmhs_awam/aplikasi.dart';
import 'package:pmhs_awam/skrin/skrin_aduan.dart';
import 'package:pmhs_teras/pmhs_teras.dart';

final _papan = {
  'kod': 'H001',
  'nama': 'Terminal Seremban',
  'latitud': 2.72,
  'longitud': 101.94,
  'mesraOku': true,
  'masa': '2026-12-19T02:00:00Z',
  'ketibaan': [
    {
      'perjalananId': 7,
      'kodLaluan': 'T101',
      'namaLaluan': 'Seremban - Nilai',
      'destinasi': 'Nilai',
      'jadual': '2026-12-19T02:10:00Z',
      'jangkaan': '2026-12-19T02:15:00Z',
      'lewatMinit': 5,
      'status': 'LEWAT',
      'noPendaftaran': 'NBC1234',
      'langsung': true,
    },
  ],
  'notis': [],
};

final soalanDihantar = <Map<String, dynamic>>[];
final maklumBalas = <Map<String, dynamic>>[];

KlienApi _api() => KlienApi(
  Uri.parse('http://pmhs/'),
  klien: MockClient((r) async {
    final p = r.url.path;
    final Object body = switch (p) {
      _ when p.endsWith('/hentian/utama') => [
        {
          'kod': 'H001',
          'nama': 'Terminal Seremban',
          'jenis': 'TERMINAL',
          'latitud': 2.72,
          'longitud': 101.94,
          'jarakM': 0,
          'mesraOku': true,
        },
      ],
      _ when p.endsWith('/ketibaan') => _papan,
      _ when p.endsWith('/sembang/status') => {
        'aktif': true,
        'paparPortal': true,
        'paparAplikasi': true,
        'bahasa': r.url.queryParameters['bahasa'] ?? 'ms',
        'salam': 'Saya Tanya APAD.',
        'penafian': 'Jawapan dijana oleh AI.',
        'dimatikan': 'Tidak tersedia.',
        'sibuk': 'Sibuk.',
        'cadangan': ['Bagaimana membuat aduan?'],
        'panjangMesejMaks': 500,
        'mesejSesiMaks': 30,
      },
      _ when p.endsWith('/mod') => [
        {'kod': 'BAS_HENTI', 'nama': 'Bas berhenti-henti'},
      ],
      _ => [],
    };
    if (r.method == 'POST' && p.endsWith('/api/awam/sembang')) {
      final masuk = jsonDecode(r.body) as Map<String, dynamic>;
      soalanDihantar.add(masuk);
      const sse =
          'event: mula\ndata: {"sesiId":"s-1","rujukan":[{"no":1,"tajuk":"Soalan lazim: Aduan","sumber":null}],"data":[]}\n\n'
          'event: token\ndata: {"t":"Guna halaman Buat aduan "}\n\n'
          'event: token\ndata: {"t":"[1]."}\n\n'
          'event: tamat\ndata: {"mesejId":42,"tempohMs":10}\n\n';
      return http.Response(sse, 200, headers: {'content-type': 'text/event-stream'});
    }
    if (r.method == 'POST' && p.endsWith('/maklum-balas')) {
      maklumBalas.add(jsonDecode(r.body) as Map<String, dynamic>);
      return http.Response('', 204);
    }
    return http.Response(jsonEncode(body), 200, headers: {'content-type': 'application/json'});
  }),
);

void main() {
  testWidgets('departure board shows delay and live status, and switches to English', (tester) async {
    final paparan = TetapanPaparan(null);
    await tester.pumpWidget(AplikasiAwam(paparan: paparan, api: _api(), tabAwal: 1));
    await tester.pumpAndSettle();
    expect(find.text('Terminal Seremban (H001)'), findsOneWidget);
    expect(find.text('Lewat 5 minit'), findsOneWidget);
    expect(find.text('10:15'), findsOneWidget, reason: 'expected time shown in Malaysia time');

    paparan.inggeris = true;
    await tester.pumpAndSettle();
    expect(find.text('Late 5 min'), findsOneWidget);
    expect(find.text('Departures'), findsOneWidget);
  });

  test('QR code URL is reduced to the driver code', () {
    expect(kodDaripadaQr('https://pmhs.apad.gov.my/semak/abcDEF1234567890xyz'), 'abcDEF1234567890xyz');
    expect(kodDaripadaQr(' abcDEF1234567890xyz '), 'abcDEF1234567890xyz');
  });

  testWidgets('Tanya APAD answers from the app channel with sources and takes feedback', (tester) async {
    await tester.pumpWidget(AplikasiAwam(paparan: TetapanPaparan(null), api: _api(), tabAwal: 5));
    await tester.pumpAndSettle();
    expect(find.text('Saya Tanya APAD.'), findsOneWidget);
    await tester.tap(find.text('Bagaimana membuat aduan?'));
    await tester.pumpAndSettle();
    expect(find.text('Guna halaman Buat aduan [1].'), findsOneWidget);
    expect(soalanDihantar.last['saluran'], 'APLIKASI');
    expect(soalanDihantar.last['bahasa'], 'ms');
    expect(find.text('Rujukan (1)'), findsOneWidget);
    await tester.tap(find.byTooltip('Membantu'));
    await tester.pumpAndSettle();
    expect(maklumBalas.last, {'sesiId': 's-1', 'mesejId': 42, 'nilai': 1});
    expect(find.text('Terima kasih atas maklum balas anda.'), findsOneWidget);
  });
}
