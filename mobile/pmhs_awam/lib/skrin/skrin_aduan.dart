import 'package:material_ui/material_ui.dart';
import 'package:mobile_scanner/mobile_scanner.dart';
import 'package:pmhs_teras/pmhs_teras.dart';

/// Public complaint, sent to the existing complaint API (/api/awam/aduan) used by the web QR page.
class SkrinAduan extends StatefulWidget {
  const SkrinAduan({super.key, required this.api});
  final KlienApi api;

  @override
  State<SkrinAduan> createState() => _SkrinAduanState();
}

/// The driver card QR holds a URL ending in the driver code; keep only the code.
String kodDaripadaQr(String nilai) {
  final v = nilai.trim();
  final u = Uri.tryParse(v);
  if (u != null && u.hasScheme && u.pathSegments.isNotEmpty) return u.pathSegments.last;
  return v;
}

class _SkrinAduanState extends State<SkrinAduan> {
  final _borang = GlobalKey<FormState>();
  final _qr = TextEditingController();
  final _noPendaftaran = TextEditingController();
  final _keterangan = TextEditingController();
  final _nama = TextEditingController();
  final _telefon = TextEditingController();
  final _emel = TextEditingController();
  String _kategori = 'PEMANDUAN_BAHAYA';
  Map<String, List<String>> _medan = {};
  String? _ralat;
  String? _rujukan;
  bool _sedang = false;

  static const _kategoriAduan = {
    'PEMANDUAN_BAHAYA': 'Pemanduan berbahaya',
    'KELAKUAN': 'Kelakuan pemandu',
    'KENDERAAN_TIDAK_SELAMAT': 'Kenderaan tidak selamat',
    'TAMBANG': 'Tambang',
    'LEWAT_TIDAK_HADIR': 'Lewat / tidak hadir',
    'LAIN': 'Lain-lain',
  };

  @override
  void dispose() {
    for (final c in [_qr, _noPendaftaran, _keterangan, _nama, _telefon, _emel]) {
      c.dispose();
    }
    super.dispose();
  }

  Future<void> _imbas() async {
    final kod = await Navigator.of(context).push<String>(
      MaterialPageRoute(
        builder: (c) => Scaffold(
          appBar: AppBar(title: Text(c.t('Imbas kod QR'))),
          body: MobileScanner(
            onDetect: (d) {
              final v = d.barcodes.firstOrNull?.rawValue;
              if (v != null) Navigator.of(c).pop(v);
            },
          ),
        ),
      ),
    );
    if (kod != null) setState(() => _qr.text = kodDaripadaQr(kod));
  }

  String? _ralatMedan(String kunci) => _medan[kunci]?.join(' ');

  Future<void> _hantar() async {
    setState(() {
      _sedang = true;
      _ralat = null;
      _medan = {};
    });
    String? kosong(TextEditingController c) => c.text.trim().isEmpty ? null : c.text.trim();
    try {
      final bukti = await buktiAntiRobot(widget.api);
      final d = await widget.api.pos('api/awam/aduan', {
        'kodQr': kosong(_qr),
        'noPendaftaran': kosong(_noPendaftaran),
        'kategori': _kategori,
        'keterangan': _keterangan.text.trim(),
        'namaPengadu': kosong(_nama),
        'telefonPengadu': kosong(_telefon),
        'emelPengadu': kosong(_emel),
        'bukti': bukti,
      });
      setState(() => _rujukan = (d as Map)['noRujukan'] as String);
    } on RalatApi catch (e) {
      setState(() {
        _medan = e.medan;
        _ralat = e.medan.isEmpty ? e.mesej : null;
      });
    } finally {
      if (mounted) setState(() => _sedang = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final t = context.t;
    if (_rujukan != null) {
      return Center(
        child: Padding(
          padding: const EdgeInsets.all(24),
          child: Column(
            mainAxisSize: MainAxisSize.min,
            children: [
              const Icon(Icons.check_circle, color: hijauPmhs, size: 48),
              Text(t('Aduan diterima. No. rujukan:'), textAlign: TextAlign.center),
              SelectableText(_rujukan!, style: Theme.of(context).textTheme.headlineSmall),
              const SizedBox(height: 12),
              OutlinedButton(onPressed: () => setState(() => _rujukan = null), child: Text(t('Tutup'))),
            ],
          ),
        ),
      );
    }
    return Form(
      key: _borang,
      child: ListView(
        padding: const EdgeInsets.all(16),
        children: [
          TextField(
            controller: _qr,
            decoration: InputDecoration(
              labelText: t('Kod QR pemandu (pilihan)'),
              errorText: _ralatMedan('kodQr'),
              suffixIcon: IconButton(tooltip: t('Imbas kod QR'), onPressed: _imbas, icon: const Icon(Icons.qr_code_scanner)),
            ),
          ),
          const SizedBox(height: 12),
          TextField(
            controller: _noPendaftaran,
            textCapitalization: TextCapitalization.characters,
            decoration: InputDecoration(labelText: t('No. pendaftaran kenderaan'), errorText: _ralatMedan('noPendaftaran')),
          ),
          const SizedBox(height: 12),
          DropdownButtonFormField<String>(
            initialValue: _kategori,
            decoration: InputDecoration(labelText: t('Kategori'), errorText: _ralatMedan('kategori')),
            items: [for (final e in _kategoriAduan.entries) DropdownMenuItem(value: e.key, child: Text(t(e.value)))],
            onChanged: (v) => setState(() => _kategori = v ?? _kategori),
          ),
          const SizedBox(height: 12),
          TextField(
            controller: _keterangan,
            minLines: 3,
            maxLines: 6,
            maxLength: 2000,
            decoration: InputDecoration(labelText: t('Keterangan'), errorText: _ralatMedan('keterangan'), alignLabelWithHint: true),
          ),
          TextField(
            controller: _nama,
            decoration: InputDecoration(labelText: t('Nama (pilihan)'), errorText: _ralatMedan('namaPengadu')),
          ),
          const SizedBox(height: 12),
          TextField(
            controller: _telefon,
            keyboardType: TextInputType.phone,
            decoration: InputDecoration(labelText: t('No. telefon (pilihan)'), errorText: _ralatMedan('telefonPengadu')),
          ),
          const SizedBox(height: 12),
          TextField(
            controller: _emel,
            keyboardType: TextInputType.emailAddress,
            decoration: InputDecoration(labelText: t('E-mel (pilihan)'), errorText: _ralatMedan('emelPengadu')),
          ),
          const SizedBox(height: 16),
          if (_ralat != null)
            Padding(
              padding: const EdgeInsets.only(bottom: 8),
              child: Text(_ralat!, style: const TextStyle(color: merahPmhs)),
            ),
          FilledButton(onPressed: _sedang ? null : _hantar, child: Text(t('Hantar aduan'))),
        ],
      ),
    );
  }
}
