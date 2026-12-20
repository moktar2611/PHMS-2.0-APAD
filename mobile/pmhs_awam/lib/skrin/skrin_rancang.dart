import 'package:geolocator/geolocator.dart';
import 'package:material_ui/material_ui.dart';
import 'package:pmhs_teras/pmhs_teras.dart';
import 'package:url_launcher/url_launcher.dart';

import '../aplikasi.dart';
import '../widget/medan_lokasi.dart';
import 'skrin_garis_masa.dart';

/// Journey search over every public mode (bus, MRT, LRT, Monorel, ERL, KTM, ferry) with walking, taxi or e-hailing
/// to and from the station; results show coloured legs, fares and booking links.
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
  List<PilihanSambungan> _sambungan = [];
  String _pilihanSambungan = 'JALAN';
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
    widget.api
        .dapat('api/jp/v1/sambungan')
        .then((d) {
          if (!mounted) return;
          setState(() => _sambungan = (d as List).cast<Map<String, dynamic>>().map(PilihanSambungan.json).toList());
        })
        .catchError((_) {});
  }

  static String _ikonKumpulan(String kumpulan) => switch (kumpulan) {
    'REL' => '🚆',
    'FERI' => '⛴',
    'TEKSI' => '🚕',
    'EHAILING' => '🚗',
    _ => '🚌',
  };

  static String _ikonKaki(Kaki k) {
    if (k.jenis == 'TEKSI') return '🚕';
    if (k.jenis == 'EHAILING') return '🚗';
    if (k.jenis == 'BAS') return '🚌';
    final m = (k.mod ?? '').toUpperCase();
    if (m.contains('FERI') || m.contains('FERRY')) return '⛴';
    if (m.contains('BAS') || m.contains('BUS') || m.contains('BRT')) return '🚌';
    return '🚆';
  }

  Future<void> _buka(String url) async {
    final u = Uri.tryParse(url);
    if (u == null) return;
    await launchUrl(u, mode: LaunchMode.externalApplication);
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
        'sambungan': _pilihanSambungan == 'JALAN' ? null : _pilihanSambungan,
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
                avatar: Text(_ikonKumpulan(m.kumpulan)),
                label: Text(m.namaUntuk(context.paparan.inggeris)),
                side: warnaHex(m.warna) == null ? null : BorderSide(color: Color(warnaHex(m.warna)!), width: 2),
                selected: _modDipilih.contains(m.kod),
                onSelected: (v) => setState(() => v ? _modDipilih.add(m.kod) : (_modDipilih.length > 1 ? _modDipilih.remove(m.kod) : null)),
              ),
          ],
        ),
        if (_sambungan.length > 1) ...[
          const SizedBox(height: 8),
          Text(t('Ke dan dari stesen'), style: Theme.of(context).textTheme.labelLarge),
          const SizedBox(height: 4),
          SegmentedButton<String>(
            segments: [
              for (final x in _sambungan)
                ButtonSegment(
                  value: x.kod,
                  label: Text(context.paparan.inggeris ? x.namaEn : x.nama),
                  icon: Icon(switch (x.kod) {
                    'TEKSI' => Icons.local_taxi,
                    'EHAILING' => Icons.directions_car,
                    _ => Icons.directions_walk,
                  }, size: 18),
                ),
            ],
            selected: {_pilihanSambungan},
            onSelectionChanged: (v) => setState(() => _pilihanSambungan = v.first),
          ),
        ],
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
        if (_hasil != null && _hasil!.atribusi.isNotEmpty) Text(_hasil!.atribusi.join(' · '), style: Theme.of(context).textTheme.bodySmall),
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
      if (h.cadangan.isEmpty) Padding(padding: const EdgeInsets.all(8), child: Text(t('Tiada perjalanan ditemui untuk carian ini.'))),
      for (var i = 0; i < h.cadangan.length; i++) _kadCadangan(context, h.cadangan[i], i),
      if (h.teksi.isNotEmpty)
        Card(
          child: Padding(
            padding: const EdgeInsets.all(12),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Text('🚕 ${t('Anggaran teksi dan e-hailing')}', style: Theme.of(context).textTheme.titleMedium),
                for (final x in h.teksi)
                  Text(
                    '${ringgit(x.tambangSen)}  ${x.kategori == 'EHAILING' ? '🚗 ' : ''}${x.nama} · ~${x.minit} ${t('minit')} · ${x.jarakKm.toStringAsFixed(1)} km',
                  ),
                if (_ke != null && _dari != null)
                  _butangTempah(h.tempahan, _dari!.latitud, _dari!.longitud, _dari!.nama, _ke!.latitud, _ke!.longitud, _ke!.nama),
                const SizedBox(height: 4),
                Text(
                  t('Anggaran tambang meter mengikut tarif teksi APAD, tanpa tol dan caj tambahan.'),
                  style: Theme.of(context).textTheme.bodySmall,
                ),
                if (h.teksi.any((x) => x.kategori == 'EHAILING'))
                  Text(
                    t('Anggaran tambang e-hailing ialah tekaan; harga sebenar ditetapkan oleh platform.'),
                    style: Theme.of(context).textTheme.bodySmall,
                  ),
              ],
            ),
          ),
        ),
    ];
  }

  Widget _butangTempah(List<PautanTempahan> senarai, double dLat, double dLon, String dNama, double kLat, double kLon, String kNama) {
    if (senarai.isEmpty) return const SizedBox.shrink();
    return Wrap(
      spacing: 6,
      children: [
        for (final p in senarai)
          ActionChip(
            avatar: Icon(p.jenis == 'TEKSI' ? Icons.local_taxi : Icons.directions_car, size: 16),
            label: Text('${context.t('Tempah')} ${p.nama}'),
            onPressed: () => _buka(p.url(dLat, dLon, dNama, kLat, kLon, kNama)),
          ),
      ],
    );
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
                '${c.pertukaran == 0 ? t('Terus') : '${c.pertukaran} ${t('pertukaran')}'} · ${jarak(c.jalanM)} ${t('jalan kaki')}'
                '${c.tambangKeretaSen != null ? ' · ${t('Tambang teksi / e-hailing')} ${ringgit(c.tambangKeretaSen!)}' : ''}',
                style: gaya.bodySmall,
              ),
              const SizedBox(height: 6),
              Wrap(
                spacing: 4,
                runSpacing: 4,
                crossAxisAlignment: WrapCrossAlignment.center,
                children: [
                  for (final k in c.kaki)
                    if (k.kenderaan)
                      CipLaluan('${_ikonKaki(k)} ${k.kodLaluan ?? ''}', warna: warnaHex(k.warna), warnaTeks: warnaHex(k.warnaTeks))
                    else if (k.kereta)
                      Chip(label: Text('${_ikonKaki(k)} ${k.minit}'), visualDensity: VisualDensity.compact)
                    else
                      Chip(label: Text('🚶 ${k.minit}'), visualDensity: VisualDensity.compact),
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
    if (k.kereta) {
      final pautan = _hasil?.tempahanUntuk(k.jenis) ?? const <PautanTempahan>[];
      return ListTile(
        dense: true,
        contentPadding: EdgeInsets.zero,
        leading: Text(jam(k.mula), style: const TextStyle(fontWeight: FontWeight.bold)),
        title: Text('${_ikonKaki(k)} ${k.jenis == 'TEKSI' ? t('Teksi') : t('E-hailing')} ${jarak(k.jarakM)} → ${k.keNama}'),
        subtitle: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(
              '${k.minit} ${t('minit')}'
              '${k.minitMenunggu > 0 ? ' (${k.minitMenunggu} ${t('minit')} ${t('menunggu')})' : ''}'
              '${k.tambangSen != null ? ' · ~${ringgit(k.tambangSen!)}' : ''}',
            ),
            _butangTempah(pautan, k.dariLat, k.dariLon, k.dariNama, k.keLat, k.keLon, k.keNama),
          ],
        ),
        trailing: Icon(k.jenis == 'TEKSI' ? Icons.local_taxi : Icons.directions_car),
      );
    }
    if (!k.kenderaan) {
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
          CipLaluan(k.kodLaluan ?? '', warna: warnaHex(k.warna), warnaTeks: warnaHex(k.warnaTeks)),
          const SizedBox(width: 6),
          Expanded(child: Text([if (k.mod != null && k.jadualSahaja) k.mod!, k.namaLaluan ?? ''].join(' · '))),
        ],
      ),
      subtitle: Text(
        '${k.dariNama} → ${k.keNama} · ${k.hentian.length - 1} ${t('hentian/stesen')}'
        '${(k.papanTanda ?? '').isNotEmpty ? ' · ${k.papanTanda}' : ''}'
        '${lewat ? ' · ${t('Lewat')} ${k.lewatSaat ~/ 60} ${t('minit')}' : ''}'
        '${k.jadualSahaja ? ' · ${t('Jadual sahaja')}' : ''}',
      ),
      trailing: k.jadualSahaja ? null : const Icon(Icons.chevron_right),
      onTap: k.perjalananId == null || k.jadualSahaja
          ? null
          : () => Navigator.of(context).push(
              MaterialPageRoute(
                builder: (_) => SkrinGarisMasa(api: widget.api, id: k.perjalananId!),
              ),
            ),
    );
  }
}
