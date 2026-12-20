import 'package:material_ui/material_ui.dart';
import 'package:pmhs_teras/pmhs_teras.dart';

import 'skrin/skrin_aduan.dart';
import 'skrin/skrin_berdekatan.dart';
import 'skrin/skrin_ketibaan.dart';
import 'skrin/skrin_notis.dart';
import 'skrin/skrin_rancang.dart';
import 'skrin/skrin_tanya.dart';

/// Public app: Journey Planner, departure boards, nearby stops, notices, complaints and the Tanya APAD chatbot. No sign-in.
class AplikasiAwam extends StatelessWidget {
  const AplikasiAwam({super.key, required this.paparan, required this.api, this.tabAwal = 0});

  final TetapanPaparan paparan;
  final KlienApi api;
  final int tabAwal;

  @override
  Widget build(BuildContext context) {
    return SkopPaparan(
      tetapan: paparan,
      child: ListenableBuilder(
        listenable: paparan,
        builder: (context, _) => MaterialApp(
          title: 'PMHS Journey Planner',
          debugShowCheckedModeBanner: false,
          theme: temaPmhs(kontrasTinggi: paparan.kontrasTinggi),
          builder: (context, child) => MediaQuery(
            data: MediaQuery.of(context).copyWith(textScaler: TextScaler.linear(paparan.skalaTeks)),
            child: child!,
          ),
          home: LamanUtama(api: api, tabAwal: tabAwal),
        ),
      ),
    );
  }
}

class LamanUtama extends StatefulWidget {
  const LamanUtama({super.key, required this.api, this.tabAwal = 0});
  final KlienApi api;
  final int tabAwal;

  @override
  State<LamanUtama> createState() => _LamanUtamaState();
}

class _LamanUtamaState extends State<LamanUtama> {
  late int _tab = widget.tabAwal;
  late final Set<int> _dilawati = {widget.tabAwal};
  String? _hentianDipilih;

  @override
  void initState() {
    super.initState();
    // Public announcements as push notifications (topic, no account), when the build has APAD's Firebase settings.
    PushPmhs.mula().then((ok) {
      if (ok) PushPmhs.langganTopik('pmhs-awam');
    });
  }

  void _bukaPapan(String kod) => setState(() {
    _hentianDipilih = kod;
    _tab = 1;
    _dilawati.add(1);
  });

  @override
  Widget build(BuildContext context) {
    final t = context.t;
    final tajuk = [
      t('Perancang Perjalanan'),
      t('Papan ketibaan hentian'),
      t('Hentian berdekatan'),
      t('Notis perjalanan'),
      t('Hantar aduan'),
      'Tanya APAD',
    ];
    final skrin = [
      SkrinRancang(api: widget.api),
      SkrinKetibaan(key: ValueKey(_hentianDipilih), api: widget.api, kodAwal: _hentianDipilih),
      SkrinBerdekatan(api: widget.api, bukaPapan: _bukaPapan),
      SkrinNotis(api: widget.api),
      SkrinAduan(api: widget.api),
      SkrinTanya(api: widget.api),
    ];
    return Scaffold(
      appBar: AppBar(title: Text(tajuk[_tab]), actions: const [ButangPaparan()]),
      // Tabs are built when first opened, so location is only asked for on the Nearby tab.
      body: SafeArea(
        child: IndexedStack(
          index: _tab,
          children: [for (var i = 0; i < skrin.length; i++) _dilawati.contains(i) ? skrin[i] : const SizedBox()],
        ),
      ),
      bottomNavigationBar: NavigationBar(
        selectedIndex: _tab,
        onDestinationSelected: (i) => setState(() {
          _tab = i;
          _dilawati.add(i);
        }),
        destinations: [
          NavigationDestination(
            icon: const Icon(Icons.directions_bus_outlined),
            selectedIcon: const Icon(Icons.directions_bus),
            label: t('Rancang'),
          ),
          NavigationDestination(icon: const Icon(Icons.schedule), label: t('Ketibaan')),
          NavigationDestination(icon: const Icon(Icons.near_me_outlined), label: t('Berdekatan')),
          NavigationDestination(icon: const Icon(Icons.campaign_outlined), label: t('Notis')),
          NavigationDestination(icon: const Icon(Icons.report_outlined), label: t('Aduan')),
          NavigationDestination(
            icon: const Icon(Icons.chat_bubble_outline),
            selectedIcon: const Icon(Icons.chat_bubble),
            label: t('Tanya'),
          ),
        ],
      ),
    );
  }
}

/// Shown when a request fails, with a retry button.
class PaparanRalat extends StatelessWidget {
  const PaparanRalat(this.ralat, {super.key, required this.cubaLagi});
  final Object ralat;
  final VoidCallback cubaLagi;

  @override
  Widget build(BuildContext context) => Center(
    child: Padding(
      padding: const EdgeInsets.all(24),
      child: Column(
        mainAxisSize: MainAxisSize.min,
        children: [
          const Icon(Icons.cloud_off, size: 40),
          const SizedBox(height: 8),
          Text(context.t(ralat is RalatApi ? (ralat as RalatApi).mesej : '$ralat'), textAlign: TextAlign.center),
          const SizedBox(height: 8),
          OutlinedButton(onPressed: cubaLagi, child: Text(context.t('Cuba lagi'))),
        ],
      ),
    ),
  );
}
