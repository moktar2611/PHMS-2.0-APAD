import 'package:geolocator/geolocator.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pmhs_teras/pmhs_teras.dart';

import '../aplikasi.dart';

/// Stops near the phone's location, nearest first.
class SkrinBerdekatan extends StatefulWidget {
  const SkrinBerdekatan({super.key, required this.api, required this.bukaPapan});
  final KlienApi api;
  final ValueChanged<String> bukaPapan;

  @override
  State<SkrinBerdekatan> createState() => _SkrinBerdekatanState();
}

class _SkrinBerdekatanState extends State<SkrinBerdekatan> {
  Future<List<HentianDekat>>? _data;

  Future<List<HentianDekat>> _muat() async {
    var izin = await Geolocator.checkPermission();
    if (izin == LocationPermission.denied) izin = await Geolocator.requestPermission();
    if (izin == LocationPermission.denied || izin == LocationPermission.deniedForever) {
      throw RalatApi(403, 'Benarkan akses lokasi untuk melihat hentian berdekatan.');
    }
    final p = await Geolocator.getCurrentPosition();
    final d = await widget.api.dapat('api/jp/v1/hentian/berdekatan', {'lat': p.latitude, 'lon': p.longitude});
    return (d as List).cast<Map<String, dynamic>>().map(HentianDekat.json).toList();
  }

  @override
  Widget build(BuildContext context) {
    final t = context.t;
    _data ??= _muat();
    return FutureBuilder<List<HentianDekat>>(
      future: _data,
      builder: (context, s) {
        if (s.hasError) return PaparanRalat(s.error!, cubaLagi: () => setState(() => _data = _muat()));
        if (!s.hasData) return const Center(child: CircularProgressIndicator());
        final l = s.data!;
        return RefreshIndicator(
          onRefresh: () async => setState(() => _data = _muat()),
          child: ListView(
            padding: const EdgeInsets.all(8),
            children: [
              if (l.isEmpty) Padding(padding: const EdgeInsets.all(16), child: Text(t('Tiada hentian dalam radius ini.'))),
              for (final h in l)
                ListTile(
                  leading: const Icon(Icons.signpost_outlined),
                  title: Text(h.nama),
                  subtitle: Text('${h.kod} · ${jarak(h.jarakM)}'),
                  trailing: h.mesraOku
                      ? Tooltip(
                          message: t('Kebolehcapaian OKU tersedia'),
                          child: const Icon(Icons.accessible, color: hijauPmhs),
                        )
                      : null,
                  onTap: () => widget.bukaPapan(h.kod),
                ),
            ],
          ),
        );
      },
    );
  }
}
