import 'package:material_ui/material_ui.dart';
import 'package:pmhs_teras/pmhs_teras.dart';

import '../aplikasi.dart';

/// Stop-by-stop timeline of one bus trip with live ETA (schedule + last observed delay).
class SkrinGarisMasa extends StatefulWidget {
  const SkrinGarisMasa({super.key, required this.api, required this.id});
  final KlienApi api;
  final int id;

  @override
  State<SkrinGarisMasa> createState() => _SkrinGarisMasaState();
}

class _SkrinGarisMasaState extends State<SkrinGarisMasa> {
  late Future<GarisMasa> _data = _muat();

  Future<GarisMasa> _muat() async => GarisMasa.json(await widget.api.dapat('api/jp/v1/perjalanan/${widget.id}') as Map<String, dynamic>);

  @override
  Widget build(BuildContext context) {
    final t = context.t;
    return Scaffold(
      appBar: AppBar(
        title: Text(t('Garis masa perjalanan')),
        actions: [IconButton(tooltip: t('Muat semula'), onPressed: () => setState(() => _data = _muat()), icon: const Icon(Icons.refresh))],
      ),
      body: FutureBuilder<GarisMasa>(
        future: _data,
        builder: (context, s) {
          if (s.hasError) return PaparanRalat(s.error!, cubaLagi: () => setState(() => _data = _muat()));
          if (!s.hasData) return const Center(child: CircularProgressIndicator());
          final g = s.data!;
          return ListView(
            padding: const EdgeInsets.all(16),
            children: [
              Row(
                children: [
                  CipLaluan(g.kodLaluan),
                  const SizedBox(width: 8),
                  Expanded(child: Text(g.namaLaluan, style: Theme.of(context).textTheme.titleMedium)),
                ],
              ),
              const SizedBox(height: 6),
              Wrap(
                spacing: 8,
                children: [
                  g.status == 'BERJALAN' ? LabelStatus('● ${t('Langsung')}', warna: hijauPmhs) : LabelStatus(t('Dijadualkan')),
                  if (g.lewatMinit >= 2) LabelStatus('${t('Lewat')} ${g.lewatMinit} ${t('minit')}', warna: kuningPmhs),
                  if (g.noPendaftaran != null) Text(g.noPendaftaran!),
                ],
              ),
              const SizedBox(height: 12),
              for (final h in g.hentian)
                ListTile(
                  contentPadding: EdgeInsets.zero,
                  leading: Icon(
                    h.sebenar != null ? Icons.check_circle : Icons.radio_button_unchecked,
                    color: h.sebenar != null ? hijauPmhs : null,
                  ),
                  title: Text(h.nama),
                  trailing: Column(
                    mainAxisAlignment: MainAxisAlignment.center,
                    crossAxisAlignment: CrossAxisAlignment.end,
                    children: [
                      Text(jam(h.sebenar ?? h.jangkaan), style: const TextStyle(fontWeight: FontWeight.bold)),
                      if ((h.sebenar ?? h.jangkaan).difference(h.rancang).inMinutes.abs() >= 2)
                        Text(jam(h.rancang), style: const TextStyle(decoration: TextDecoration.lineThrough, fontSize: 12)),
                    ],
                  ),
                ),
            ],
          );
        },
      ),
    );
  }
}
