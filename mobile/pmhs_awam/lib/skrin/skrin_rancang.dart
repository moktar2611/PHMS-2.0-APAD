import 'package:geolocator/geolocator.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pmhs_teras/pmhs_teras.dart';

import '../aplikasi.dart';
import '../widget/medan_lokasi.dart';
import 'skrin_garis_masa.dart';

/// Journey search: from/to with suggestions, depart-at / arrive-by, modes, preference; results with legs.
class SkrinRancang extends StatefulWidget {
  const SkrinRancang({super.key, required this.api});
  final KlienApi api;

  @override
  State<SkrinRancang> createState() => _SkrinRancangState();
}

class _SkrinRancangState extends State<SkrinRancang> {
  Lokasi? _dari, _ke;
  bool _tiba = false;
  DateTime? _masa;
  String _keutamaan = 'PANTAS';
  List<ModAwam> _mod = [];
  final Set<String> _modDipilih = {};
  HasilPerancang? _hasil;
  Object? _ralat;
  bool _sedang = false;
  int _dibuka = 0;
  int _kunciDari = 0;

  @override
  void initState() {
    super.initState();
    widget.api
        .dapat('api/jp/v1/mod')
        .then((d) {
          if (!mounted) return;
          setState(() {
            _mod = (d as List).cast<Map<String, dynamic>>().map(ModAwam.json).toList();
            _modDipilih.addAll(_mod.map((m) => m.kod));
          });
        })
        .catchError((_) {});
  }

  Future<void> _lokasiSaya() async {
    try {
      var izin = await Geolocator.checkPermission();
      if (izin == LocationPermission.denied) izin = await Geolocator.requestPermission();
      if (izin == LocationPermission.denied || izin == LocationPermission.deniedForever) return;
      final p = await Geolocator.getCurrentPosition();
      if (!mounted) return;
      setState(() {
        _dari = Lokasi(jenis: 'LOKASI', nama: context.t('Lokasi semasa saya'), latitud: p.latitude, longitud: p.longitude);
        _kunciDari++;
      });
    } catch (_) {}
  }

  Future<void> _pilihMasa() async {
    final kini = DateTime.now();
    final tarikh = await showDatePicker(
      context: context,
      firstDate: kini,
      lastDate: kini.add(const Duration(days: 1)),
      initialDate: _masa ?? kini,
    );
    if (tarikh == null || !mounted) return;
    final j = await showTimePicker(context: context, initialTime: TimeOfDay.fromDateTime(_masa ?? kini));
    if (j == null) return;
    setState(() => _masa = DateTime(tarikh.year, tarikh.month, tarikh.day, j.hour, j.minute));
  }

  Future<void> _cari() async {
    if (_dari == null || _ke == null) {
      setState(() => _ralat = RalatApi(400, context.t('Pilih lokasi daripada senarai cadangan.')));
      return;
    }
    setState(() {
      _sedang = true;
      _ralat = null;
    });
    try {
      final d = await widget.api.dapat('api/jp/v1/perancang', {
        'dariLat': _dari!.latitud,
        'dariLon': _dari!.longitud,
        'dariNama': _dari!.nama,
        'keLat': _ke!.latitud,
        'keLon': _ke!.longitud,
        'keNama': _ke!.nama,
        'masa': _masa?.toUtc().toIso8601String(),
        'jenisMasa': _tiba ? 'TIBA' : 'BERTOLAK',
        'mod': _modDipilih.length == _mod.length ? null : _modDipilih.join(','),
        'keutamaan': _keutamaan,
      });
      setState(() {
        _hasil = HasilPerancang.json(d as Map<String, dynamic>);
        _dibuka = 0;
      });
    } catch (e) {
      setState(() => _ralat = e);
    } finally {
      if (mounted) setState(() => _sedang = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final t = context.t;
    return ListView(
      padding: const EdgeInsets.all(16),
      children: [
        MedanLokasi(key: ValueKey('dari$_kunciDari'), api: widget.api, label: t('Dari'), awal: _dari, dipilih: (l) => _dari = l),
        Align(
          alignment: Alignment.centerLeft,
          child: TextButton.icon(
            onPressed: _lokasiSaya,
            icon: const Icon(Icons.my_location, size: 18),
            label: Text(t('Lokasi semasa saya')),
          ),
        ),
        MedanLokasi(api: widget.api, label: t('Ke'), awal: _ke, dipilih: (l) => _ke = l),
        const SizedBox(height: 12),
        Wrap(
          spacing: 8,
          runSpacing: 8,
          crossAxisAlignment: WrapCrossAlignment.center,
          children: [
            SegmentedButton<bool>(
              segments: [
                ButtonSegment(value: false, label: Text(t('Bertolak pada'))),
                ButtonSegment(value: true, label: Text(t('Tiba sebelum'))),
              ],
              selected: {_tiba},
              onSelectionChanged: (s) => setState(() => _tiba = s.first),
            ),
            ActionChip(
              avatar: const Icon(Icons.schedule, size: 18),
              label: Text(_masa == null ? t('Sekarang') : tarikhJam(_masa!)),
              onPressed: _pilihMasa,
            ),
          ],
        ),
        const SizedBox(height: 8),
        Wrap(
          spacing: 8,
          children: [
            for (final m in _mod)
              FilterChip(
                label: Text(m.nama),
                selected: _modDipilih.contains(m.kod),
                onSelected: (v) => setState(() => v ? _modDipilih.add(m.kod) : (_modDipilih.length > 1 ? _modDipilih.remove(m.kod) : null)),
              ),
          ],
        ),
        const SizedBox(height: 8),
        DropdownButtonFormField<String>(
          initialValue: _keutamaan,
          decoration: const InputDecoration(prefixIcon: Icon(Icons.tune)),
          items: [
            DropdownMenuItem(value: 'PANTAS', child: Text(t('Laluan terpantas'))),
            DropdownMenuItem(value: 'KURANG_PERTUKARAN', child: Text(t('Kurang pertukaran'))),
            DropdownMenuItem(value: 'KURANG_JALAN', child: Text(t('Kurang berjalan kaki'))),
          ],
          onChanged: (v) => setState(() => _keutamaan = v ?? 'PANTAS'),
        ),
        const SizedBox(height: 12),
        FilledButton.icon(
          onPressed: _sedang ? null : _cari,
          icon: _sedang ? const SizedBox.square(dimension: 18, child: CircularProgressIndicator(strokeWidth: 2)) : const Icon(Icons.search),
          label: Text(t('Cari perjalanan')),
        ),
        const SizedBox(height: 16),
        if (_ralat != null) PaparanRalat(_ralat!, cubaLagi: _cari) else if (_hasil != null) ..._hasilWidget(context, _hasil!),
        const SizedBox(height: 12),
        Text(
          t('Data: penyumbang OpenStreetMap. Carian tidak disimpan bersama identiti anda (Akta 709).'),
          style: Theme.of(context).textTheme.bodySmall,
        ),
      ],
    );
  }

  List<Widget> _hasilWidget(BuildContext context, HasilPerancang h) {
    final t = context.t;
    final en = context.paparan.inggeris;
    return [
      for (final n in h.notis)
        Card(
          color: kuningPmhs.withValues(alpha: .15),
          child: ListTile(
            leading: const Icon(Icons.warning_amber),
            title: Text('${n.namaJenis}: ${n.tajukUntuk(en)}'),
            subtitle: Text(n.isiUntuk(en)),
          ),
        ),
      if (h.cadangan.isEmpty) Padding(padding: const EdgeInsets.all(8), child: Text(t('Tiada perjalanan bas ditemui untuk carian ini.'))),
      for (var i = 0; i < h.cadangan.length; i++) _kadCadangan(context, h.cadangan[i], i),
      if (h.teksi.isNotEmpty)
        Card(
          child: Padding(
            padding: const EdgeInsets.all(12),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text('🚕 ${t('Anggaran teksi')}', style: Theme.of(context).textTheme.titleMedium),
                for (final x in h.teksi)
                  Text('${ringgit(x.tambangSen)}  ${x.nama} · ~${x.minit} ${t('minit')} · ${x.jarakKm.toStringAsFixed(1)} km'),
                const SizedBox(height: 4),
                Text(
                  t('Anggaran tambang meter mengikut tarif teksi APAD, tanpa tol dan caj tambahan.'),
                  style: Theme.of(context).textTheme.bodySmall,
                ),
              ],
            ),
          ),
        ),
    ];
  }

  Widget _kadCadangan(BuildContext context, CadanganPerjalanan c, int i) {
    final t = context.t;
    final dibuka = _dibuka == i;
    final gaya = Theme.of(context).textTheme;
    return Card(
      shape: dibuka
          ? RoundedRectangleBorder(
              side: BorderSide(color: Theme.of(context).colorScheme.primary, width: 2),
              borderRadius: BorderRadius.circular(12),
            )
          : null,
      child: InkWell(
        onTap: () => setState(() => _dibuka = dibuka ? -1 : i),
        child: Padding(
          padding: const EdgeInsets.all(12),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Row(
                children: [
                  Text('${jam(c.bertolak)} – ${jam(c.tiba)}', style: gaya.titleLarge?.copyWith(fontWeight: FontWeight.bold)),
                  const Spacer(),
                  Text('${c.minitJumlah} ${t('minit')}', style: gaya.titleMedium),
                ],
              ),
              Text(
                '${c.pertukaran == 0 ? t('Terus') : '${c.pertukaran} ${t('pertukaran')}'} · ${jarak(c.jalanM)} ${t('jalan kaki')}',
                style: gaya.bodySmall,
              ),
              const SizedBox(height: 6),
              Wrap(
                spacing: 4,
                runSpacing: 4,
                crossAxisAlignment: WrapCrossAlignment.center,
                children: [
                  for (final k in c.kaki)
                    k.bas ? CipLaluan('🚌 ${k.kodLaluan}') : Chip(label: Text('🚶 ${k.minit}'), visualDensity: VisualDensity.compact),
                ],
              ),
              if (dibuka) ...[
                const Divider(),
                for (final k in c.kaki) _barisKaki(context, k),
                ListTile(
                  dense: true,
                  contentPadding: EdgeInsets.zero,
                  leading: Text(jam(c.tiba), style: const TextStyle(fontWeight: FontWeight.bold)),
                  title: Text(_ke?.nama ?? ''),
                  trailing: const Icon(Icons.flag, color: hijauPmhs),
                ),
              ],
            ],
          ),
        ),
      ),
    );
  }

  Widget _barisKaki(BuildContext context, Kaki k) {
    final t = context.t;
    if (!k.bas) {
      return ListTile(
        dense: true,
        contentPadding: EdgeInsets.zero,
        leading: Text(jam(k.mula), style: const TextStyle(fontWeight: FontWeight.bold)),
        title: Text('${t('Jalan kaki')} ${jarak(k.jarakM)} → ${k.keNama}'),
        subtitle: Text('${k.minit} ${t('minit')}'),
        trailing: const Icon(Icons.directions_walk),
      );
    }
    final lewat = k.lewatSaat >= 120;
    return ListTile(
      dense: true,
      contentPadding: EdgeInsets.zero,
      leading: Text(jam(k.mula), style: const TextStyle(fontWeight: FontWeight.bold)),
      title: Row(
        children: [
          CipLaluan(k.kodLaluan ?? ''),
          const SizedBox(width: 6),
          Expanded(child: Text(k.namaLaluan ?? '')),
        ],
      ),
      subtitle: Text(
        '${k.dariNama} → ${k.keNama} · ${k.hentian.length - 1} ${t('hentian')}'
        '${lewat ? ' · ${t('Lewat')} ${k.lewatSaat ~/ 60} ${t('minit')}' : ''}',
      ),
      trailing: const Icon(Icons.chevron_right),
      onTap: k.perjalananId == null
          ? null
          : () => Navigator.of(context).push(
              MaterialPageRoute(
                builder: (_) => SkrinGarisMasa(api: widget.api, id: k.perjalananId!),
              ),
            ),
    );
  }
}
