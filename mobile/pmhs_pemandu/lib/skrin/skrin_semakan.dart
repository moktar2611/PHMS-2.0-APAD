import 'dart:convert';

import 'package:geolocator/geolocator.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pmhs_teras/pmhs_teras.dart';

import '../aplikasi.dart';
import '../widget/pad_tandatangan.dart';

/// Daily pre-trip checklist (vehicle or driver health), items from the admin code lists, signed by hand.
/// Works offline: the signed record is queued with a client UUID and sent when there is signal.
class SkrinSemakan extends StatefulWidget {
  const SkrinSemakan({super.key, required this.k});
  final KonteksPemandu k;

  @override
  State<SkrinSemakan> createState() => _SkrinSemakanState();
}

class _SkrinSemakanState extends State<SkrinSemakan> {
  String _jenis = 'KENDERAAN';
  SenaraiSemakan? _senarai;
  List<Map<String, dynamic>> _sejarah = [];
  final Map<String, bool> _jawapan = {};
  final Map<String, TextEditingController> _catatan = {};
  final _tandatangan = PengawalTandatangan();
  final _noPendaftaran = TextEditingController();
  Map<String, List<String>> _ralatMedan = {};
  Object? _ralat;
  bool _sedang = false;

  @override
  void initState() {
    super.initState();
    _muat();
  }

  @override
  void dispose() {
    for (final c in _catatan.values) {
      c.dispose();
    }
    _noPendaftaran.dispose();
    _tandatangan.dispose();
    super.dispose();
  }

  Future<void> _muat() async {
    try {
      final r = await Future.wait([
        widget.k.api.dapat('api/aplikasi-pemandu/v1/semakan/item'),
        widget.k.api.dapat('api/aplikasi-pemandu/v1/semakan'),
      ]);
      if (!mounted) return;
      setState(() {
        _senarai = SenaraiSemakan.json(r[0] as Map<String, dynamic>);
        _sejarah = (r[1] as List).cast<Map<String, dynamic>>();
        _ralat = null;
      });
    } catch (e) {
      if (mounted) setState(() => _ralat = e);
    }
  }

  List<ItemKodRingkas> get _item => _jenis == 'KENDERAAN' ? _senarai!.kenderaan : _senarai!.pemandu;

  void _tukarJenis(String j) => setState(() {
    _jenis = j;
    _jawapan.clear();
    _tandatangan.padam();
    _ralatMedan = {};
  });

  Future<void> _hantar() async {
    final t = context.t;
    final belum = _item.where((i) => !_jawapan.containsKey(i.kod)).toList();
    if (belum.isNotEmpty || _tandatangan.kosong) {
      setState(
        () => _ralatMedan = {
          if (belum.isNotEmpty) 'item': ['${t('Item belum dijawab:')} ${belum.map((e) => e.nama).join(', ')}'],
          if (_tandatangan.kosong) 'tandatanganPng': [t('Sila tandatangan dalam kotak.')],
        },
      );
      return;
    }
    setState(() {
      _sedang = true;
      _ralatMedan = {};
    });
    final m = ScaffoldMessenger.of(context);
    try {
      var png = await _tandatangan.png();
      if (png.length > widget.k.tetapan.saizMaksTandatanganKb * 1024) png = await _tandatangan.png(skala: 0.5);
      Position? p;
      try {
        p = await Geolocator.getLastKnownPosition();
      } catch (_) {}
      final badan = {
        'uuidKlien': uuidV4(),
        'jenis': _jenis,
        'masaKlien': DateTime.now().toUtc().toIso8601String(),
        'item': [
          for (final i in _item)
            {
              'kod': i.kod,
              'ok': _jawapan[i.kod],
              'catatan': _catatan[i.kod]?.text.trim().isEmpty ?? true ? null : _catatan[i.kod]!.text.trim(),
            },
        ],
        'tandatanganPng': base64Encode(png),
        'noPendaftaran': _noPendaftaran.text.trim().isEmpty ? null : _noPendaftaran.text.trim(),
        'latitud': p?.latitude,
        'longitud': p?.longitude,
      };
      final terus = await widget.k.gilir.hantarAtauGilir('api/aplikasi-pemandu/v1/semakan', badan);
      widget.k.selepasGilir();
      final lulus = _jawapan.values.every((v) => v);
      m.showSnackBar(
        SnackBar(
          backgroundColor: lulus ? hijauPmhs : kuningPmhs,
          content: Text(
            terus
                ? (lulus ? t('Semakan dihantar: LULUS.') : t('Semakan dihantar: TIDAK LULUS. Pengendali telah dimaklumkan.'))
                : t('Tiada rangkaian. Semakan disimpan dan akan dihantar secara automatik.'),
          ),
        ),
      );
      _tukarJenis(_jenis);
      if (terus) _muat();
    } on RalatApi catch (e) {
      setState(
        () => _ralatMedan = e.medan.isEmpty
            ? {
                '': [e.mesej],
              }
            : e.medan,
      );
    } finally {
      if (mounted) setState(() => _sedang = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final t = context.t;
    if (_ralat != null && _senarai == null) return PaparanRalat(_ralat!, cubaLagi: _muat);
    if (_senarai == null) return const Center(child: CircularProgressIndicator());
    final ralat = _ralatMedan.values.expand((e) => e).toList();
    return ListView(
      padding: const EdgeInsets.fromLTRB(12, 12, 12, 88),
      children: [
        SegmentedButton<String>(
          segments: [
            ButtonSegment(value: 'KENDERAAN', icon: const Icon(Icons.directions_bus), label: Text(t('Kenderaan'))),
            ButtonSegment(value: 'PEMANDU', icon: const Icon(Icons.person), label: Text(t('Kesihatan pemandu'))),
          ],
          selected: {_jenis},
          onSelectionChanged: (s) => _tukarJenis(s.first),
        ),
        if (_jenis == 'KENDERAAN')
          Padding(
            padding: const EdgeInsets.only(top: 12),
            child: TextField(
              controller: _noPendaftaran,
              textCapitalization: TextCapitalization.characters,
              decoration: InputDecoration(labelText: t('No. pendaftaran (kosongkan untuk kenderaan ditugaskan)')),
            ),
          ),
        const SizedBox(height: 8),
        for (final i in _item)
          Card(
            child: Padding(
              padding: const EdgeInsets.fromLTRB(12, 8, 12, 8),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Row(
                    children: [
                      Expanded(child: Text(i.nama)),
                      SegmentedButton<bool>(
                        showSelectedIcon: false,
                        emptySelectionAllowed: true,
                        segments: [
                          ButtonSegment(value: true, label: Text(t('OK'))),
                          ButtonSegment(value: false, label: Text(t('Rosak'))),
                        ],
                        selected: {if (_jawapan.containsKey(i.kod)) _jawapan[i.kod]!},
                        onSelectionChanged: (s) => setState(() => s.isEmpty ? _jawapan.remove(i.kod) : _jawapan[i.kod] = s.first),
                      ),
                    ],
                  ),
                  if (_jawapan[i.kod] == false)
                    TextField(
                      controller: _catatan.putIfAbsent(i.kod, TextEditingController.new),
                      maxLength: 300,
                      decoration: InputDecoration(labelText: t('Catatan kerosakan')),
                    ),
                ],
              ),
            ),
          ),
        const SizedBox(height: 8),
        Row(
          children: [
            Expanded(child: Text(t('Tandatangan pemandu'), style: Theme.of(context).textTheme.titleSmall)),
            TextButton(onPressed: _tandatangan.padam, child: Text(t('Padam'))),
          ],
        ),
        PadTandatangan(pengawal: _tandatangan),
        Padding(
          padding: const EdgeInsets.symmetric(vertical: 6),
          child: Text(
            t('Dengan menandatangani, saya mengesahkan semakan ini benar. Rekod disimpan dengan cap masa dan cincangan SHA-256.'),
            style: Theme.of(context).textTheme.bodySmall,
          ),
        ),
        for (final r in ralat) Text(r, style: const TextStyle(color: merahPmhs)),
        const SizedBox(height: 8),
        FilledButton.icon(onPressed: _sedang ? null : _hantar, icon: const Icon(Icons.send), label: Text(t('Hantar semakan'))),
        const SizedBox(height: 20),
        Text(t('Sejarah 7 hari'), style: Theme.of(context).textTheme.titleMedium),
        for (final s in _sejarah)
          ListTile(
            dense: true,
            leading: Icon(s['lulus'] == true ? Icons.check_circle : Icons.cancel, color: s['lulus'] == true ? hijauPmhs : merahPmhs),
            title: Text('${t(s['jenis'] == 'KENDERAAN' ? 'Kenderaan' : 'Kesihatan pemandu')} ${s['noPendaftaran'] ?? ''}'),
            subtitle: Text(tarikhJam(masa(s['masaKlien']))),
          ),
      ],
    );
  }
}
