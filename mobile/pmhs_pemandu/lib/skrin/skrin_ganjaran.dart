import 'package:material_ui/material_ui.dart';
import 'package:pmhs_teras/pmhs_teras.dart';

import '../aplikasi.dart';

/// Points history (complete checklists, alert-free days, on-time trips; rules are admin settings apl.mata_*).
class SkrinGanjaran extends StatefulWidget {
  const SkrinGanjaran({super.key, required this.k});
  final KonteksPemandu k;

  @override
  State<SkrinGanjaran> createState() => _SkrinGanjaranState();
}

class _SkrinGanjaranState extends State<SkrinGanjaran> {
  late Future<Map<String, dynamic>> _data = _muat();

  Future<Map<String, dynamic>> _muat() async => (await widget.k.api.dapat('api/aplikasi-pemandu/v1/ganjaran')) as Map<String, dynamic>;

  @override
  Widget build(BuildContext context) {
    final t = context.t;
    return Scaffold(
      appBar: AppBar(title: Text(t('Mata ganjaran'))),
      body: FutureBuilder<Map<String, dynamic>>(
        future: _data,
        builder: (context, s) {
          if (s.hasError) return PaparanRalat(s.error!, cubaLagi: () => setState(() => _data = _muat()));
          if (!s.hasData) return const Center(child: CircularProgressIndicator());
          final rekod = (s.data!['rekod'] as List).cast<Map<String, dynamic>>().map(RekodMata.json).toList();
          return ListView(
            padding: const EdgeInsets.all(12),
            children: [
              Center(
                child: Column(
                  children: [
                    const Icon(Icons.stars, color: kuningPmhs, size: 48),
                    Text('${s.data!['jumlah']}', style: Theme.of(context).textTheme.displaySmall?.copyWith(fontWeight: FontWeight.bold)),
                    Text(t('jumlah mata')),
                  ],
                ),
              ),
              const SizedBox(height: 12),
              if (rekod.isEmpty) Text(t('Belum ada mata. Lengkapkan semakan harian dan memandu tanpa amaran untuk mengumpul mata.')),
              for (final r in rekod)
                ListTile(
                  leading: CircleAvatar(child: Text('+${r.mata}')),
                  title: Text(r.namaSebab),
                  subtitle: Text(
                    '${r.tarikh.day.toString().padLeft(2, '0')}/${r.tarikh.month.toString().padLeft(2, '0')}/${r.tarikh.year}'
                    '${r.butiran == null ? '' : ' · ${r.butiran}'}',
                  ),
                ),
            ],
          );
        },
      ),
    );
  }
}
