import 'dart:convert';
import 'dart:typed_data';

import 'package:flutter_test/flutter_test.dart';
import 'package:http/http.dart' as http;
import 'package:http/testing.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pmhs_pemandu/aplikasi.dart';
import 'package:pmhs_pemandu/sesi.dart';
import 'package:pmhs_pemandu/widget/pad_tandatangan.dart';
import 'package:pmhs_teras/pmhs_teras.dart';
import 'package:shared_preferences/shared_preferences.dart';

final _profil = {
  'nama': 'Ahmad Faizal bin Hassan',
  'noKpBertopeng': '880512-14-****',
  'status': 'AKTIF',
  'syarikatId': 'SYK001',
  'namaSyarikat': 'Syarikat Bas Contoh Sdn Bhd',
  'psv': {'status': 'SAH', 'tarikhLuput': '2027-05-01'},
  'gdl': null,
  'skor': 92,
  'kategoriRisiko': 'RENDAH',
  'noPendaftaran': 'WXY1234',
  'modKenderaan': 'BAS',
  'jumlahMata': 45,
  'mataBulanIni': 17,
  'semakanKenderaanLulus': false,
  'semakanPemanduLulus': true,
  'mesejBelumDibaca': 1,
};

Map<String, Object?> _peti({required bool dibaca}) => {
  'belumDibaca': dibaca ? 0 : 2,
  'terkiniId': 12,
  'selangSaat': 15,
  'item': [
    {
      'id': 12,
      'jenis': 'LESEN_PSV_LUPUT',
      'namaJenis': 'Lesen PSV hampir / telah tamat',
      'modul': 'Pangkalan Data Pemandu',
      'tahap': 'SEDERHANA',
      'tajuk': 'Lesen PSV Ahmad Faizal bin Hassan akan tamat dalam 7 hari',
      'isi': 'Lesen PSV tamat pada 26/12/2026. Sila perbaharui di JPJ.',
      'pautan': null,
      'diciptaPada': '2026-12-19T01:00:00Z',
      'dibaca': dibaca,
    },
    {
      'id': 11,
      'jenis': 'MESEJ_KE_PEMANDU',
      'namaJenis': 'Mesej kepada pemandu',
      'modul': 'Aplikasi pemandu',
      'tahap': 'MAKLUMAN',
      'tajuk': 'Mesej baharu daripada syarikat anda',
      'isi': 'Sila ke depoh selepas perjalanan terakhir.',
      'pautan': null,
      'diciptaPada': '2026-12-19T00:40:00Z',
      'dibaca': dibaca,
    },
  ],
};

void main() {
  late SharedPreferences prefs;
  final diterima = <String, List<Map<String, dynamic>>>{};
  final notifikasiDibaca = <String>[];

  setUp(() async {
    SharedPreferences.setMockInitialValues({});
    prefs = await SharedPreferences.getInstance();
    diterima.clear();
    notifikasiDibaca.clear();
  });

  KlienApi api({bool dalamTalian = true}) => KlienApi(
    Uri.parse('http://pmhs/'),
    token: () async => 'x',
    klien: MockClient((r) async {
      if (!dalamTalian) throw http.ClientException('tiada rangkaian');
      final p = r.url.path.replaceFirst('/api/aplikasi-pemandu/v1/', '');
      if (r.url.path.startsWith('/api/notifikasi')) {
        if (r.method == 'POST') {
          notifikasiDibaca.add(r.url.path);
          return http.Response('', 204);
        }
        return http.Response(jsonEncode(_peti(dibaca: notifikasiDibaca.isNotEmpty)), 200, headers: {'content-type': 'application/json'});
      }
      if (r.method == 'POST') {
        (diterima[p] ??= []).add(jsonDecode(r.body) as Map<String, dynamic>);
        return http.Response('{"id":1}', 201);
      }
      final Object body = switch (p) {
        'saya' => _profil,
        'tugasan' => {
          'tarikh': '2026-12-19',
          'bas': [
            {
              'id': 1,
              'kodLaluan': 'T101',
              'namaLaluan': 'Seremban - Nilai',
              'noPendaftaran': 'WXY1234',
              'rancangBertolak': '2026-12-19T00:30:00Z',
              'rancangTiba': '2026-12-19T01:10:00Z',
              'status': 'DIJADUALKAN',
              'lewatBertolakSaat': null,
              'hentianPertama': 'Terminal Seremban',
              'hentianAkhir': 'Nilai Sentral',
            },
          ],
          'barangan': [],
        },
        'tetapan' => {'jamMaksLuarTalian': 72, 'saizMaksTandatanganKb': 200, 'radiusKemudahanM': 5000, 'selangMuatSemulaSaat': 30},
        _ => <Object>[],
      };
      return http.Response(jsonEncode(body), 200, headers: {'content-type': 'application/json'});
    }),
  );

  testWidgets('home shows licence, readiness, points and today\'s trip', (tester) async {
    tester.view.physicalSize = const Size(1080, 2400);
    addTearDown(tester.view.resetPhysicalSize);
    final a = api();
    await tester.pumpWidget(AplikasiPemandu(paparan: TetapanPaparan(null), sesi: SesiUjian('x'), api: a, gilir: BarisGilir(prefs, a)));
    await tester.pumpAndSettle();
    expect(find.text('Ahmad Faizal bin Hassan'), findsOneWidget);
    expect(find.text('92'), findsOneWidget);
    expect(find.text('45 mata ganjaran'), findsOneWidget);
    await tester.scrollUntilVisible(find.textContaining('08:30 – 09:10'), 200, scrollable: find.byType(Scrollable).first);
    expect(find.textContaining('08:30 – 09:10'), findsOneWidget);
    expect(find.text('SOS'), findsOneWidget);
  });

  testWidgets('SOS asks once, then is sent with a client id', (tester) async {
    final a = api();
    await tester.pumpWidget(AplikasiPemandu(paparan: TetapanPaparan(null), sesi: SesiUjian('x'), api: a, gilir: BarisGilir(prefs, a)));
    await tester.pumpAndSettle();
    await tester.tap(find.text('SOS'));
    await tester.pumpAndSettle();
    expect(find.text('Hantar SOS kecemasan?'), findsOneWidget);
    await tester.tap(find.text('Batal'));
    await tester.pumpAndSettle();
    expect(diterima['sos'], isNull);

    await tester.tap(find.text('SOS'));
    await tester.pumpAndSettle();
    await tester.tap(find.text('Hantar SOS'));
    await tester.pumpAndSettle();
    await tester.pump(const Duration(seconds: 10)); // no GPS in tests: the location wait times out and SOS goes without it
    await tester.pumpAndSettle();
    expect(diterima['sos'], hasLength(1));
    expect(diterima['sos']!.single['uuidKlien'], isNotEmpty);
  });

  testWidgets('bell shows unread notifications and marks them read', (tester) async {
    final a = api();
    await tester.pumpWidget(AplikasiPemandu(paparan: TetapanPaparan(null), sesi: SesiUjian('x'), api: a, gilir: BarisGilir(prefs, a)));
    await tester.pumpAndSettle();
    expect(find.byTooltip('Notifikasi: 2 belum dibaca'), findsOneWidget);

    await tester.tap(find.byTooltip('Notifikasi: 2 belum dibaca'));
    await tester.pumpAndSettle();
    expect(find.text('Lesen PSV Ahmad Faizal bin Hassan akan tamat dalam 7 hari'), findsOneWidget);
    await tester.tap(find.text('Tandai semua dibaca'));
    await tester.pumpAndSettle();
    expect(notifikasiDibaca, ['/api/notifikasi/dibaca-semua']);
    expect(find.text('Tandai semua dibaca'), findsNothing);

    // A message notification opens the Mesej tab.
    await tester.tap(find.text('Mesej baharu daripada syarikat anda'));
    await tester.pumpAndSettle();
    expect(find.text('Tiada mesej lagi.'), findsOneWidget);
    expect(find.byTooltip('Notifikasi'), findsOneWidget);
  });

  testWidgets('signing out returns to the sign-in screen', (tester) async {
    final a = api();
    final sesi = SesiUjian('x');
    await tester.pumpWidget(AplikasiPemandu(paparan: TetapanPaparan(null), sesi: sesi, api: a, gilir: BarisGilir(prefs, a)));
    await tester.pumpAndSettle();
    await tester.tap(find.byTooltip('Log keluar'));
    await tester.pumpAndSettle();
    expect(find.text('Log masuk'), findsOneWidget);
  });

  testWidgets('signature pad produces a PNG', (tester) async {
    final p = PengawalTandatangan();
    await tester.pumpWidget(
      MaterialApp(
        home: Scaffold(body: PadTandatangan(pengawal: p)),
      ),
    );
    expect(p.kosong, isTrue);
    final kotak = tester.getCenter(find.byType(PadTandatangan));
    await tester.dragFrom(kotak, const Offset(80, 20));
    expect(p.kosong, isFalse);
    late Uint8List png;
    await tester.runAsync(() async => png = await p.png());
    expect(png.sublist(0, 4), [0x89, 0x50, 0x4E, 0x47]);
  });
}
