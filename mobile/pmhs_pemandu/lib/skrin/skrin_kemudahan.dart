import 'package:flutter_map/flutter_map.dart';
import 'package:geolocator/geolocator.dart';
import 'package:latlong2/latlong.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pmhs_teras/pmhs_teras.dart';

import '../aplikasi.dart';

/// R&R, fuel stations, food and hospitals near the driver (places kept by APAD in the portal).
class SkrinKemudahan extends StatefulWidget {
  const SkrinKemudahan({super.key, required this.k});
  final KonteksPemandu k;

  /// Map tiles. OpenStreetMap's public server is for development only; production needs APAD's own tile server
  /// (`--dart-define=PMHS_JUBIN=https://.../{z}/{x}/{y}.png`).
  static const jubin = String.fromEnvironment('PMHS_JUBIN', defaultValue: 'https://tile.openstreetmap.org/{z}/{x}/{y}.png');

  @override
  State<SkrinKemudahan> createState() => _SkrinKemudahanState();
}

class _SkrinKemudahanState extends State<SkrinKemudahan> {
  late Future<(LatLng, List<KemudahanApl>, List<List<LatLng>>)> _data = _muat();
  String? _kategori;

  Future<(LatLng, List<KemudahanApl>, List<List<LatLng>>)> _muat() async {
    var izin = await Geolocator.checkPermission();
    if (izin == LocationPermission.denied) izin = await Geolocator.requestPermission();
    if (izin == LocationPermission.denied || izin == LocationPermission.deniedForever) {
      throw RalatApi(403, 'Benarkan akses lokasi untuk melihat kemudahan berdekatan.');
    }
    final p = await Geolocator.getCurrentPosition();
    final d = await widget.k.api.dapat('api/aplikasi-pemandu/v1/kemudahan', {'lat': p.latitude, 'lon': p.longitude});
    final j = d as Map<String, dynamic>;
    final kemudahan = (j['kemudahan'] as List).cast<Map<String, dynamic>>().map(KemudahanApl.json).toList();
    return (LatLng(p.latitude, p.longitude), kemudahan, zonLarangan(j['zonLarangan']));
  }

  /// Outer rings of the goods restricted zones (GeoJSON Polygon / MultiPolygon) shown on the map.
  static List<List<LatLng>> zonLarangan(Object? fc) {
    final out = <List<LatLng>>[];
    List<LatLng> gelang(List r) => [for (final c in r) LatLng((c[1] as num).toDouble(), (c[0] as num).toDouble())];
    for (final f in ((fc as Map?)?['features'] as List? ?? const [])) {
      final g = f['geometry'] as Map?;
      if (g?['type'] == 'Polygon') out.add(gelang((g!['coordinates'] as List).first as List));
      if (g?['type'] == 'MultiPolygon') {
        for (final p in g!['coordinates'] as List) {
          out.add(gelang((p as List).first as List));
        }
      }
    }
    return out;
  }

  static IconData ikon(String kategori) => switch (kategori) {
    'RNR' => Icons.local_parking,
    'STESEN_MINYAK' => Icons.local_gas_station,
    'TEMPAT_MAKAN' => Icons.restaurant,
    'HOSPITAL' => Icons.local_hospital,
    _ => Icons.place,
  };

  @override
  Widget build(BuildContext context) {
    final t = context.t;
    return FutureBuilder<(LatLng, List<KemudahanApl>, List<List<LatLng>>)>(
      future: _data,
      builder: (context, s) {
        if (s.hasError) return PaparanRalat(s.error!, cubaLagi: () => setState(() => _data = _muat()));
        if (!s.hasData) return const Center(child: CircularProgressIndicator());
        final (saya, semua, zon) = s.data!;
        final kategori = {for (final k in semua) k.kategori: k.namaKategori};
        final l = semua.where((k) => _kategori == null || k.kategori == _kategori).toList();
        return Column(
          children: [
            SizedBox(
              height: 240,
              child: FlutterMap(
                options: MapOptions(initialCenter: saya, initialZoom: 12),
                children: [
                  TileLayer(urlTemplate: SkrinKemudahan.jubin, userAgentPackageName: 'my.gov.apad.pmhs.pemandu'),
                  MarkerLayer(
                    markers: [
                      Marker(
                        point: saya,
                        child: const Icon(Icons.my_location, color: biruApad),
                      ),
                      for (final k in l)
                        Marker(
                          point: LatLng(k.latitud, k.longitud),
                          child: Icon(ikon(k.kategori), color: merahPmhs),
                        ),
                    ],
                  ),
                  SimpleAttributionLayer.singleLink(text: '© OpenStreetMap'),
                ],
              ),
            ),
            SingleChildScrollView(
              scrollDirection: Axis.horizontal,
              padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 4),
              child: Row(
                children: [
                  ChoiceChip(label: Text(t('Semua')), selected: _kategori == null, onSelected: (_) => setState(() => _kategori = null)),
                  for (final e in kategori.entries)
                    Padding(
                      padding: const EdgeInsets.only(left: 6),
                      child: ChoiceChip(
                        avatar: Icon(ikon(e.key), size: 18),
                        label: Text(e.value),
                        selected: _kategori == e.key,
                        onSelected: (_) => setState(() => _kategori = e.key),
                      ),
                    ),
                ],
              ),
            ),
            Expanded(
              child: l.isEmpty
                  ? Center(child: Text(t('Tiada kemudahan dalam radius ini.')))
                  : ListView(
                      padding: const EdgeInsets.only(bottom: 88),
                      children: [
                        for (final k in l)
                          ListTile(
                            leading: Icon(ikon(k.kategori)),
                            title: Text(k.nama),
                            subtitle: Text([k.namaKategori, if (k.alamat != null) k.alamat!].join(' · ')),
                            trailing: Text(jarak(k.jarakM)),
                          ),
                      ],
                    ),
            ),
          ],
        );
      },
    );
  }
}
