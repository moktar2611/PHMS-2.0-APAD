import 'package:geolocator/geolocator.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pmhs_teras/pmhs_teras.dart';

import 'aplikasi.dart';

/// Red SOS button on every screen. One confirmation dialog, no hold or countdown, then the alert is sent
/// (or queued when there is no signal; the server de-duplicates by the client id).
class ButangSos extends StatelessWidget {
  const ButangSos({super.key, required this.k});
  final KonteksPemandu k;

  Future<void> _sos(BuildContext context) async {
    final t = context.t;
    final ya = await showDialog<bool>(
      context: context,
      builder: (c) => AlertDialog(
        icon: const Icon(Icons.sos, color: merahPmhs, size: 40),
        title: Text(t('Hantar SOS kecemasan?')),
        content: Text(t('Pengendali dan APAD akan dimaklumkan serta-merta bersama lokasi anda.')),
        actions: [
          TextButton(onPressed: () => Navigator.pop(c, false), child: Text(t('Batal'))),
          FilledButton(
            style: FilledButton.styleFrom(backgroundColor: merahPmhs),
            onPressed: () => Navigator.pop(c, true),
            child: Text(t('Hantar SOS')),
          ),
        ],
      ),
    );
    if (ya != true || !context.mounted) return;
    final m = ScaffoldMessenger.of(context);
    final p = await lokasiSegera();
    try {
      final terus = await k.gilir.hantarAtauGilir('api/aplikasi-pemandu/v1/sos', {
        'uuidKlien': uuidV4(),
        'masaKlien': DateTime.now().toUtc().toIso8601String(),
        'latitud': p?.latitude,
        'longitud': p?.longitude,
      });
      k.selepasGilir();
      m.showSnackBar(
        SnackBar(
          backgroundColor: terus ? hijauPmhs : kuningPmhs,
          content: Text(
            terus
                ? t('SOS dihantar. Bantuan sedang dimaklumkan.')
                : t('Tiada rangkaian. SOS akan dihantar sebaik sahaja ada isyarat. Hubungi 999 jika perlu.'),
          ),
        ),
      );
    } on RalatApi catch (e) {
      m.showSnackBar(SnackBar(backgroundColor: merahPmhs, content: Text('${t('SOS gagal:')} ${e.mesej} ${t('Hubungi 999.')}')));
    }
  }

  @override
  Widget build(BuildContext context) => FloatingActionButton.extended(
    heroTag: 'sos',
    backgroundColor: merahPmhs,
    foregroundColor: Colors.white,
    onPressed: () => _sos(context),
    icon: const Icon(Icons.emergency),
    label: const Text('SOS', style: TextStyle(fontWeight: FontWeight.bold)),
  );
}

/// Best position within a few seconds: a fresh fix, else the last known one, else none (SOS is sent anyway).
Future<Position?> lokasiSegera() async {
  try {
    return await Geolocator.getCurrentPosition().timeout(const Duration(seconds: 8));
  } catch (_) {
    try {
      return await Geolocator.getLastKnownPosition().timeout(const Duration(seconds: 2));
    } catch (_) {
      return null;
    }
  }
}
