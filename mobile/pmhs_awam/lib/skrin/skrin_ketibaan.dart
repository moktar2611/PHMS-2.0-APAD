import 'dart:async';

import 'package:material_ui/material_ui.dart';
import 'package:pmhs_teras/pmhs_teras.dart';

import '../aplikasi.dart';
import '../widget/medan_lokasi.dart';
import 'skrin_garis_masa.dart';

/// Departure board for one stop, refreshed every 30 seconds.
class SkrinKetibaan extends StatefulWidget {
  const SkrinKetibaan({super.key, required this.api, this.kodAwal});
  final KlienApi api;
  final String? kodAwal;

  @override
  State<SkrinKetibaan> createState() => _SkrinKetibaanState();
}

class _SkrinKetibaanState extends State<SkrinKetibaan> {
  List<HentianDekat> _utama = [];
  String? _kod;
  PapanKetibaan? _papan;
  Object? _ralat;
  Timer? _pemasa;

  @override
  void initState() {
    super.initState();
    _kod = widget.kodAwal;
    widget.api
        .dapat('api/jp/v1/hentian/utama')
        .then((d) {
          if (!mounted) return;
          setState(() => _utama = (d as List).cast<Map<String, dynamic>>().map(HentianDekat.json).toList());
          if (_kod == null && _utama.isNotEmpty) _pilih(_utama.first.kod);
        })
        .catchError((_) {});
    if (_kod != null) _muat();
    _pemasa = Timer.periodic(const Duration(seconds: 30), (_) => _muat());
  }

  @override
  void dispose() {
    _pemasa?.cancel();
    super.dispose();
  }

  void _pilih(String kod) {
    setState(() {
      _kod = kod;
      _papan = null;
    });
    _muat();
  }

  Future<void> _muat() async {
    if (_kod == null) return;
    try {
      final d = await widget.api.dapat('api/jp/v1/hentian/${Uri.encodeComponent(_kod!)}/ketibaan');
      if (!mounted) return;
      setState(() {
        _papan = PapanKetibaan.json(d as Map<String, dynamic>);
        _ralat = null;
      });
    } catch (e) {
      if (mounted) setState(() => _ralat = e);
    }
  }

  @override
  Widget build(BuildContext context) {
    final t = context.t;
    final en = context.paparan.inggeris;
    final p = _papan;
    return RefreshIndicator(
      onRefresh: _muat,
      child: ListView(
        padding: const EdgeInsets.all(16),
        children: [
          MedanLokasi(
            api: widget.api,
            label: t('Cari hentian'),
            hentianSahaja: true,
            dipilih: (l) {
              if (l?.kod != null) _pilih(l!.kod!);
            },
          ),
          const SizedBox(height: 8),
          Wrap(
            spacing: 6,
            runSpacing: 6,
            children: [for (final h in _utama) ChoiceChip(label: Text(h.nama), selected: h.kod == _kod, onSelected: (_) => _pilih(h.kod))],
          ),
          const SizedBox(height: 12),
          if (_ralat != null && p == null) PaparanRalat(_ralat!, cubaLagi: _muat),
          if (p != null) ...[
            Row(
              children: [
                Expanded(child: Text('${p.nama} (${p.kod})', style: Theme.of(context).textTheme.titleLarge)),
                if (p.mesraOku)
                  Tooltip(
                    message: t('Kebolehcapaian OKU tersedia'),
                    child: const Icon(Icons.accessible, color: hijauPmhs),
                  ),
              ],
            ),
            for (final n in p.notis)
              Card(
                color: kuningPmhs.withValues(alpha: .15),
                child: ListTile(
                  leading: const Icon(Icons.warning_amber),
                  title: Text('${n.namaJenis}: ${n.tajukUntuk(en)}'),
                  subtitle: Text(n.isiUntuk(en)),
                ),
              ),
            if (p.ketibaan.isEmpty)
              Padding(padding: const EdgeInsets.symmetric(vertical: 16), child: Text(t('Tiada bas dalam tempoh ini.'))),
            for (final k in p.ketibaan)
              Card(
                child: ListTile(
                  leading: CipLaluan(k.kodLaluan, warna: warnaHex(k.warna)),
                  title: Text(k.mod == null ? k.destinasi : '${k.mod} · ${k.destinasi}'),
                  subtitle: Wrap(
                    spacing: 6,
                    crossAxisAlignment: WrapCrossAlignment.center,
                    children: [
                      if (k.status == 'LEWAT')
                        LabelStatus('${t('Lewat')} ${k.lewatMinit} ${t('minit')}', warna: kuningPmhs)
                      else if (k.langsung)
                        LabelStatus(t('Tepat masa'), warna: hijauPmhs)
                      else if (k.mod != null)
                        LabelStatus(t('Jadual sahaja'))
                      else
                        LabelStatus(t('Dijadualkan')),
                      if ((k.platform ?? '').isNotEmpty) Text('${t('Platform')} ${k.platform}', style: const TextStyle(fontSize: 12)),
                      if (k.langsung) Text('● ${t('Langsung')}', style: const TextStyle(color: hijauPmhs, fontSize: 12)),
                    ],
                  ),
                  trailing: Column(
                    mainAxisAlignment: MainAxisAlignment.center,
                    crossAxisAlignment: CrossAxisAlignment.end,
                    children: [
                      Text(jam(k.jangkaan), style: Theme.of(context).textTheme.titleMedium?.copyWith(fontWeight: FontWeight.bold)),
                      if (k.lewatMinit >= 2)
                        Text(jam(k.jadual), style: const TextStyle(decoration: TextDecoration.lineThrough, fontSize: 12)),
                    ],
                  ),
                  // timetable services (rail, ferry) have no live trip timeline
                  onTap: k.mod != null || k.perjalananId <= 0
                      ? null
                      : () => Navigator.of(context).push(
                          MaterialPageRoute(
                            builder: (_) => SkrinGarisMasa(api: widget.api, id: k.perjalananId),
                          ),
                        ),
                ),
              ),
            Text('${t('Dikemas kini')} ${jam(p.masaData)}', style: Theme.of(context).textTheme.bodySmall),
          ],
        ],
      ),
    );
  }
}
