import 'package:material_ui/material_ui.dart';
import 'package:pmhs_teras/pmhs_teras.dart';

import '../aplikasi.dart';

/// Active travel notices (diversions, disruptions) set by APAD in the portal.
class SkrinNotis extends StatefulWidget {
  const SkrinNotis({super.key, required this.api});
  final KlienApi api;

  @override
  State<SkrinNotis> createState() => _SkrinNotisState();
}

class _SkrinNotisState extends State<SkrinNotis> {
  late Future<List<NotisJp>> _data = _muat();

  Future<List<NotisJp>> _muat() async =>
      ((await widget.api.dapat('api/jp/v1/notis')) as List).cast<Map<String, dynamic>>().map(NotisJp.json).toList();

  @override
  Widget build(BuildContext context) {
    final t = context.t;
    final en = context.paparan.inggeris;
    return FutureBuilder<List<NotisJp>>(
      future: _data,
      builder: (context, s) {
        if (s.hasError) return PaparanRalat(s.error!, cubaLagi: () => setState(() => _data = _muat()));
        if (!s.hasData) return const Center(child: CircularProgressIndicator());
        return RefreshIndicator(
          onRefresh: () async => setState(() => _data = _muat()),
          child: ListView(
            padding: const EdgeInsets.all(8),
            children: [
              if (s.data!.isEmpty) Padding(padding: const EdgeInsets.all(16), child: Text(t('Tiada notis aktif.'))),
              for (final n in s.data!)
                Card(
                  child: ListTile(
                    leading: const Icon(Icons.campaign, color: kuningPmhs),
                    title: Text(n.tajukUntuk(en)),
                    subtitle: Text(
                      '${[n.namaJenis, if (n.kodLaluan != null) n.kodLaluan!, if (n.kodHentian != null) n.kodHentian!, tarikhJam(n.mula)].join(' · ')}\n${n.isiUntuk(en)}',
                    ),
                    isThreeLine: true,
                  ),
                ),
            ],
          ),
        );
      },
    );
  }
}
