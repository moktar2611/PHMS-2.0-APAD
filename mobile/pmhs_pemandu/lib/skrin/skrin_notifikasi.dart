import 'package:material_ui/material_ui.dart';
import 'package:pmhs_teras/pmhs_teras.dart';

import '../aplikasi.dart';

/// Notifications for the signed-in driver: SOS handled, messages, PSV expiry reminders and announcements. Opened from the
/// bell in the app bar. Tapping a message notification opens the Mesej tab ([bukaTab] index 2).
class SkrinNotifikasi extends StatefulWidget {
  const SkrinNotifikasi({super.key, required this.api, required this.bukaTab});
  final KlienApi api;
  final void Function(int tab) bukaTab;

  @override
  State<SkrinNotifikasi> createState() => _SkrinNotifikasiState();
}

class _SkrinNotifikasiState extends State<SkrinNotifikasi> {
  PetiNotifikasi? _peti;
  Object? _ralat;

  @override
  void initState() {
    super.initState();
    _muat();
  }

  Future<void> _muat() async {
    try {
      final d = await widget.api.dapat('api/notifikasi', {'had': 50});
      if (mounted) setState(() => (_peti = PetiNotifikasi.json(d as Map<String, dynamic>), _ralat = null));
    } catch (e) {
      if (mounted) setState(() => _ralat = e);
    }
  }

  Future<void> _tandaSemua() async {
    try {
      await widget.api.pos('api/notifikasi/dibaca-semua', null);
    } catch (_) {
      // Shown again as unread on the next refresh.
    }
    await _muat();
  }

  Future<void> _buka(Notifikasi n) async {
    if (!n.dibaca) {
      setState(() => n.dibaca = true);
      widget.api.pos('api/notifikasi/${n.id}/dibaca', null).catchError((_) => null);
    }
    if (n.jenis == 'MESEJ_KE_PEMANDU') {
      Navigator.of(context).pop();
      widget.bukaTab(2);
      return;
    }
    await showDialog<void>(
      context: context,
      builder: (c) => AlertDialog(
        title: Text(n.tajuk),
        content: Text('${n.isi}\n\n${n.namaJenis} · ${tarikhJam(n.diciptaPada)}'),
        actions: [TextButton(onPressed: () => Navigator.of(c).pop(), child: Text(c.t('Tutup')))],
      ),
    );
  }

  @override
  Widget build(BuildContext context) {
    final t = context.t;
    final peti = _peti;
    final adaBelum = peti != null && peti.item.any((n) => !n.dibaca);
    return Scaffold(
      appBar: AppBar(
        title: Text(t('Notifikasi')),
        actions: [
          if (adaBelum) TextButton(onPressed: _tandaSemua, child: Text(t('Tandai semua dibaca'))),
          const ButangPaparan(),
        ],
      ),
      body: SafeArea(
        child: peti == null
            ? (_ralat != null ? PaparanRalat(_ralat!, cubaLagi: _muat) : const Center(child: CircularProgressIndicator()))
            : RefreshIndicator(
                onRefresh: _muat,
                child: peti.item.isEmpty
                    ? ListView(
                        children: [
                          const SizedBox(height: 120),
                          const Icon(Icons.notifications_none, size: 48),
                          const SizedBox(height: 8),
                          Center(child: Text(t('Tiada notifikasi.'))),
                        ],
                      )
                    : ListView.separated(
                        itemCount: peti.item.length,
                        separatorBuilder: (_, _) => const Divider(height: 1),
                        itemBuilder: (context, i) => _Baris(n: peti.item[i], onTap: () => _buka(peti.item[i])),
                      ),
              ),
      ),
    );
  }
}

class _Baris extends StatelessWidget {
  const _Baris({required this.n, required this.onTap});
  final Notifikasi n;
  final VoidCallback onTap;

  static IconData _ikon(String jenis) => switch (jenis) {
    'MESEJ_KE_PEMANDU' => Icons.chat_outlined,
    'SOS_DITANGANI' => Icons.sos_outlined,
    'LESEN_PSV_LUPUT' => Icons.badge_outlined,
    'PENGUMUMAN_DALAMAN' => Icons.campaign_outlined,
    _ => Icons.notifications_outlined,
  };

  @override
  Widget build(BuildContext context) {
    final s = Theme.of(context).colorScheme;
    final warna = n.tahap == 'KRITIKAL' ? merahPmhs : (n.tahap == 'TINGGI' ? Colors.deepOrange : biruApad);
    return ListTile(
      tileColor: n.dibaca ? null : s.primaryContainer.withValues(alpha: .35),
      leading: CircleAvatar(
        backgroundColor: warna.withValues(alpha: .12),
        child: Icon(_ikon(n.jenis), color: warna),
      ),
      title: Text(n.tajuk, style: TextStyle(fontWeight: n.dibaca ? FontWeight.normal : FontWeight.bold)),
      subtitle: Text('${n.isi}\n${tarikhJam(n.diciptaPada)}', maxLines: 3, overflow: TextOverflow.ellipsis),
      isThreeLine: true,
      trailing: n.dibaca ? null : Icon(Icons.circle, size: 10, color: warna),
      onTap: onTap,
    );
  }
}
