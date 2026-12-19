import 'dart:async';

import 'package:material_ui/material_ui.dart';
import 'package:pmhs_teras/pmhs_teras.dart';

import '../aplikasi.dart';

/// Two-way messages with the operator (and APAD). Refreshed on the admin interval; sending works offline.
class SkrinMesej extends StatefulWidget {
  const SkrinMesej({super.key, required this.k});
  final KonteksPemandu k;

  @override
  State<SkrinMesej> createState() => _SkrinMesejState();
}

class _SkrinMesejState extends State<SkrinMesej> {
  List<MesejApl> _mesej = [];
  final List<MesejApl> _belumDihantar = [];
  final _teks = TextEditingController();
  Object? _ralat;
  bool _dimuat = false;
  Timer? _pemasa;

  @override
  void initState() {
    super.initState();
    _muat();
    _pemasa = Timer.periodic(Duration(seconds: widget.k.tetapan.selangMuatSemulaSaat.clamp(10, 300)), (_) => _muat());
  }

  @override
  void dispose() {
    _pemasa?.cancel();
    _teks.dispose();
    super.dispose();
  }

  Future<void> _muat() async {
    try {
      final d = await widget.k.api.dapat('api/aplikasi-pemandu/v1/mesej');
      final l = (d as List).cast<Map<String, dynamic>>().map(MesejApl.json).toList();
      if (l.any((m) => !m.dariSaya)) await widget.k.api.pos('api/aplikasi-pemandu/v1/mesej/dibaca', {});
      if (!mounted) return;
      setState(() {
        _mesej = l;
        _ralat = null;
        _dimuat = true;
      });
    } catch (e) {
      if (mounted) setState(() => _ralat = e);
    }
  }

  Future<void> _hantar() async {
    final isi = _teks.text.trim();
    if (isi.isEmpty) return;
    final t = context.t;
    final m = ScaffoldMessenger.of(context);
    _teks.clear();
    try {
      final terus = await widget.k.gilir.hantarAtauGilir('api/aplikasi-pemandu/v1/mesej', {'uuidKlien': uuidV4(), 'isi': isi});
      widget.k.selepasGilir();
      if (terus) {
        await _muat();
      } else {
        setState(() => _belumDihantar.add(MesejApl.tempatan(isi, DateTime.now())));
      }
    } on RalatApi catch (e) {
      _teks.text = isi;
      m.showSnackBar(SnackBar(content: Text('${t('Mesej tidak dihantar:')} $e')));
    }
  }

  @override
  Widget build(BuildContext context) {
    final t = context.t;
    if (!_dimuat && _ralat != null) return PaparanRalat(_ralat!, cubaLagi: _muat);
    if (!_dimuat) return const Center(child: CircularProgressIndicator());
    final s = Theme.of(context).colorScheme;
    final semua = [..._mesej, ..._belumDihantar];
    return Column(
      children: [
        Expanded(
          child: semua.isEmpty
              ? Center(child: Text(t('Tiada mesej lagi.')))
              : ListView(
                  padding: const EdgeInsets.all(12),
                  children: [
                    for (final m in semua)
                      Align(
                        alignment: m.dariSaya ? Alignment.centerRight : Alignment.centerLeft,
                        child: Container(
                          constraints: const BoxConstraints(maxWidth: 320),
                          margin: const EdgeInsets.symmetric(vertical: 4),
                          padding: const EdgeInsets.all(10),
                          decoration: BoxDecoration(
                            color: m.dariSaya ? s.primaryContainer : s.surfaceContainerHighest,
                            borderRadius: BorderRadius.circular(12),
                          ),
                          child: Column(
                            crossAxisAlignment: CrossAxisAlignment.start,
                            children: [
                              if (!m.dariSaya) Text(m.pengirim, style: const TextStyle(fontWeight: FontWeight.bold, fontSize: 12)),
                              Text(m.isi),
                              Text(
                                _belumDihantar.contains(m) ? '${jam(m.masaHantar)} · ${t('menunggu rangkaian')}' : jam(m.masaHantar),
                                style: const TextStyle(fontSize: 11),
                              ),
                            ],
                          ),
                        ),
                      ),
                  ],
                ),
        ),
        Padding(
          padding: const EdgeInsets.fromLTRB(12, 4, 96, 12),
          child: Row(
            children: [
              Expanded(
                child: TextField(
                  controller: _teks,
                  maxLength: 1000,
                  minLines: 1,
                  maxLines: 3,
                  decoration: InputDecoration(hintText: t('Tulis mesej kepada pengendali'), counterText: ''),
                  onSubmitted: (_) => _hantar(),
                ),
              ),
              IconButton(tooltip: t('Hantar'), onPressed: _hantar, icon: const Icon(Icons.send)),
            ],
          ),
        ),
      ],
    );
  }
}
