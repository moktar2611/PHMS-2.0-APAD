import 'package:material_ui/material_ui.dart';
import 'package:pmhs_teras/pmhs_teras.dart';

import '../aplikasi.dart';
import 'skrin_ganjaran.dart';

/// Home: profile and licence status, today's readiness, points and today's assignments.
class SkrinUtama extends StatefulWidget {
  const SkrinUtama({super.key, required this.k, required this.bukaTab});
  final KonteksPemandu k;
  final ValueChanged<int> bukaTab;

  @override
  State<SkrinUtama> createState() => _SkrinUtamaState();
}

class _SkrinUtamaState extends State<SkrinUtama> {
  late Future<(ProfilPemandu, Tugasan)> _data = _muat();

  Future<(ProfilPemandu, Tugasan)> _muat() async {
    final r = await Future.wait([
      widget.k.api.dapat('api/aplikasi-pemandu/v1/saya'),
      widget.k.api.dapat('api/aplikasi-pemandu/v1/tugasan'),
    ]);
    return (ProfilPemandu.json(r[0] as Map<String, dynamic>), Tugasan.json(r[1] as Map<String, dynamic>));
  }

  Color _warnaStatus(String? s) => switch (s) {
    'SAH' || 'AKTIF' => hijauPmhs,
    'TAMAT_TEMPOH' || 'GANTUNG' || 'BATAL' || 'DISENARAI_HITAM' => merahPmhs,
    null => Colors.blueGrey,
    _ => kuningPmhs,
  };

  @override
  Widget build(BuildContext context) {
    final t = context.t;
    return FutureBuilder<(ProfilPemandu, Tugasan)>(
      future: _data,
      builder: (context, s) {
        if (s.hasError) return PaparanRalat(s.error!, cubaLagi: () => setState(() => _data = _muat()));
        if (!s.hasData) return const Center(child: CircularProgressIndicator());
        final (p, tg) = s.data!;
        final gaya = Theme.of(context).textTheme;
        return RefreshIndicator(
          onRefresh: () async => setState(() => _data = _muat()),
          child: ListView(
            padding: const EdgeInsets.fromLTRB(12, 12, 12, 88),
            children: [
              Card(
                child: Padding(
                  padding: const EdgeInsets.all(16),
                  child: Row(
                    children: [
                      Expanded(
                        child: Column(
                          crossAxisAlignment: CrossAxisAlignment.start,
                          children: [
                            Text(p.nama, style: gaya.titleMedium?.copyWith(fontWeight: FontWeight.bold)),
                            Text(p.noKpBertopeng),
                            if (p.namaSyarikat != null) Text(p.namaSyarikat!, style: gaya.bodySmall),
                            const SizedBox(height: 6),
                            Wrap(
                              spacing: 6,
                              runSpacing: 4,
                              children: [
                                LabelStatus('PSV: ${t(p.psv ?? 'Tiada')}', warna: _warnaStatus(p.psv)),
                                if (p.gdl != null) LabelStatus('GDL: ${t(p.gdl!)}', warna: _warnaStatus(p.gdl)),
                              ],
                            ),
                            if (p.psvLuput != null)
                              Text('${t('PSV luput')} ${tarikhJam(p.psvLuput!).substring(0, 10)}', style: gaya.bodySmall),
                          ],
                        ),
                      ),
                      Column(
                        children: [
                          Text('${p.skor}', style: gaya.displaySmall?.copyWith(fontWeight: FontWeight.bold)),
                          Text(t('Skor pemandu'), style: gaya.bodySmall),
                          LabelStatus(t(p.kategoriRisiko)),
                        ],
                      ),
                    ],
                  ),
                ),
              ),
              Card(
                child: Column(
                  children: [
                    ListTile(
                      leading: Icon(Icons.directions_bus, color: p.semakanKenderaanLulus ? hijauPmhs : merahPmhs),
                      title: Text('${t('Semakan kenderaan')} ${p.noPendaftaran ?? ''}'),
                      subtitle: Text(p.semakanKenderaanLulus ? t('Lulus hari ini') : t('Belum dibuat atau tidak lulus')),
                      trailing: p.semakanKenderaanLulus
                          ? const Icon(Icons.check_circle, color: hijauPmhs)
                          : const Icon(Icons.chevron_right),
                      onTap: () => widget.bukaTab(1),
                    ),
                    ListTile(
                      leading: Icon(Icons.person, color: p.semakanPemanduLulus ? hijauPmhs : merahPmhs),
                      title: Text(t('Semakan kesihatan pemandu')),
                      subtitle: Text(p.semakanPemanduLulus ? t('Lulus hari ini') : t('Belum dibuat atau tidak lulus')),
                      trailing: p.semakanPemanduLulus ? const Icon(Icons.check_circle, color: hijauPmhs) : const Icon(Icons.chevron_right),
                      onTap: () => widget.bukaTab(1),
                    ),
                    if (p.mesejBelumDibaca > 0)
                      ListTile(
                        leading: Badge(label: Text('${p.mesejBelumDibaca}'), child: const Icon(Icons.chat)),
                        title: Text(t('Mesej baharu daripada pengendali')),
                        onTap: () => widget.bukaTab(2),
                      ),
                  ],
                ),
              ),
              Card(
                child: ListTile(
                  leading: const Icon(Icons.stars, color: kuningPmhs, size: 36),
                  title: Text('${p.jumlahMata} ${t('mata ganjaran')}'),
                  subtitle: Text('+${p.mataBulanIni} ${t('bulan ini')}'),
                  trailing: const Icon(Icons.chevron_right),
                  onTap: () => Navigator.of(context).push(MaterialPageRoute(builder: (_) => SkrinGanjaran(k: widget.k))),
                ),
              ),
              Padding(
                padding: const EdgeInsets.fromLTRB(4, 12, 4, 4),
                child: Text(t('Tugasan hari ini'), style: gaya.titleMedium),
              ),
              if (tg.bas.isEmpty && tg.barangan.isEmpty)
                Padding(padding: const EdgeInsets.all(8), child: Text(t('Tiada tugasan untuk hari ini.'))),
              for (final b in tg.bas)
                Card(
                  child: ListTile(
                    leading: CipLaluan(b.kodLaluan),
                    title: Text('${jam(b.rancangBertolak)} – ${jam(b.rancangTiba)}  ${b.namaLaluan}'),
                    subtitle: Text('${b.hentianPertama} → ${b.hentianAkhir}${b.noPendaftaran == null ? '' : ' · ${b.noPendaftaran}'}'),
                    trailing: LabelStatus(t(b.status), warna: b.status == 'BERJALAN' ? hijauPmhs : null),
                  ),
                ),
              for (final g in tg.barangan)
                Card(
                  child: ListTile(
                    leading: const Icon(Icons.local_shipping),
                    title: Text('${g.noRujukan} · ${g.jenisMuatan}'),
                    subtitle: Text('${g.asalNama} → ${g.destinasiNama}${g.eta == null ? '' : ' · ETA ${jam(g.eta!)}'}'),
                    trailing: LabelStatus(t(g.status)),
                  ),
                ),
            ],
          ),
        );
      },
    );
  }
}
