import 'package:flutter_test/flutter_test.dart';
import 'package:pmhs_teras/pmhs_teras.dart';

void main() {
  test('journey with e-hailing to the station, LRT ride and booking link is parsed', () {
    final h = HasilPerancang.json({
      'cadangan': [
        {
          'bertolak': '2026-12-20T00:00:00Z',
          'tiba': '2026-12-20T00:40:00Z',
          'minitJumlah': 40,
          'pertukaran': 0,
          'jalanM': 120,
          'tambangKeretaSen': 1250,
          'kaki': [
            {
              'jenis': 'EHAILING',
              'dariNama': 'Rumah',
              'keNama': 'KL Sentral',
              'dariLat': 3.1,
              'dariLon': 101.6,
              'keLat': 3.134,
              'keLon': 101.686,
              'mula': '2026-12-20T00:00:00Z',
              'tamat': '2026-12-20T00:15:00Z',
              'jarakM': 6200,
              'tambangSen': 1250,
              'minitMenunggu': 5,
            },
            {
              'jenis': 'TRANSIT',
              'dariNama': 'KL Sentral',
              'keNama': 'KLCC',
              'dariLat': 3.134,
              'dariLon': 101.686,
              'keLat': 3.159,
              'keLon': 101.713,
              'mula': '2026-12-20T00:20:00Z',
              'tamat': '2026-12-20T00:38:00Z',
              'jarakM': 5000,
              'perjalananId': -12345,
              'kodLaluan': 'KJ',
              'namaLaluan': 'LRT Kelana Jaya',
              'mod': 'LRT',
              'sumber': 'GTFS',
              'warna': '#E0115F',
              'hentian': [],
            },
          ],
        },
      ],
      'teksi': [
        {'kategori': 'EHAILING', 'nama': 'E-hailing (anggaran)', 'tambangSen': 2300, 'minit': 25, 'jarakKm': 11.2},
      ],
      'notis': [],
      'tempahan': [
        {'nama': 'Contoh', 'jenis': 'EHAILING', 'templatUrl': 'https://contoh.my/tempah?d={dari_lat},{dari_lon}&k={ke_nama}'},
      ],
      'atribusi': ['Data: Prasarana (DEMO)'],
    });
    final c = h.cadangan.single;
    expect(c.tambangKeretaSen, 1250);
    expect(c.kaki[0].kereta, isTrue);
    expect(c.kaki[0].minitMenunggu, 5);
    expect(c.kaki[1].kenderaan, isTrue);
    expect(c.kaki[1].jadualSahaja, isTrue);
    expect(warnaHex(c.kaki[1].warna), 0xFFE0115F);
    expect(h.teksi.single.kategori, 'EHAILING');
    final p = h.tempahanUntuk('EHAILING').single;
    expect(p.url(3.1, 101.6, 'Rumah', 3.159, 101.713, 'Menara KL'), 'https://contoh.my/tempah?d=3.100000,101.600000&k=Menara%20KL');
    expect(h.tempahanUntuk('TEKSI'), isEmpty);
    expect(h.atribusi.single, contains('DEMO'));
  });

  test('stations count as stops with a departure board', () {
    final l = Lokasi.json({'jenis': 'STESEN', 'kod': 'RKL:KJ15', 'nama': 'KL Sentral', 'latitud': 3.13, 'longitud': 101.68});
    expect(l.hentian, isTrue);
    expect(l.stesen, isTrue);
    expect(warnaHex('bad'), isNull);
  });
}
