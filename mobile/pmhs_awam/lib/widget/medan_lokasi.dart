import 'dart:async';

import 'package:material_ui/material_ui.dart';
import 'package:pmhs_teras/pmhs_teras.dart';

/// Text field that suggests stops and places from /api/jp/v1/cari as the user types.
class MedanLokasi extends StatefulWidget {
  const MedanLokasi({super.key, required this.api, required this.label, required this.dipilih, this.awal, this.hentianSahaja = false});

  final KlienApi api;
  final String label;
  final ValueChanged<Lokasi?> dipilih;
  final Lokasi? awal;
  final bool hentianSahaja;

  @override
  State<MedanLokasi> createState() => _MedanLokasiState();
}

class _MedanLokasiState extends State<MedanLokasi> {
  Timer? _pemasa;

  Future<List<Lokasi>> _cari(String q) async {
    if (q.trim().length < 2) return const [];
    final c = Completer<List<Lokasi>>();
    _pemasa?.cancel();
    _pemasa = Timer(const Duration(milliseconds: 250), () async {
      try {
        final d = await widget.api.dapat('api/jp/v1/cari', {'q': q.trim()}) as List;
        final l = d.cast<Map<String, dynamic>>().map(Lokasi.json).where((x) => !widget.hentianSahaja || x.hentian).toList();
        c.complete(l);
      } catch (_) {
        c.complete(const []);
      }
    });
    return c.future;
  }

  @override
  void dispose() {
    _pemasa?.cancel();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    return Autocomplete<Lokasi>(
      initialValue: TextEditingValue(text: widget.awal?.nama ?? ''),
      displayStringForOption: (l) => l.nama,
      optionsBuilder: (v) => _cari(v.text),
      onSelected: widget.dipilih,
      fieldViewBuilder: (context, ctrl, fokus, hantar) => TextField(
        controller: ctrl,
        focusNode: fokus,
        onChanged: (_) => widget.dipilih(null),
        decoration: InputDecoration(
          labelText: widget.label,
          hintText: context.t('Taip nama hentian, terminal atau tempat'),
          prefixIcon: const Icon(Icons.place_outlined),
        ),
      ),
      optionsViewBuilder: (context, pilih, pilihan) => Align(
        alignment: Alignment.topLeft,
        child: Material(
          elevation: 4,
          child: ConstrainedBox(
            constraints: const BoxConstraints(maxHeight: 280, maxWidth: 560),
            child: ListView(
              padding: EdgeInsets.zero,
              shrinkWrap: true,
              children: [
                for (final l in pilihan)
                  ListTile(
                    dense: true,
                    leading: Icon(l.hentian ? Icons.signpost_outlined : Icons.place),
                    title: Text(l.nama),
                    subtitle: l.kategori == null ? null : Text(l.kategori!),
                    onTap: () => pilih(l),
                  ),
              ],
            ),
          ),
        ),
      ),
    );
  }
}
