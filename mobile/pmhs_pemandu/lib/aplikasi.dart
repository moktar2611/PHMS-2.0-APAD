import 'dart:async';

import 'package:material_ui/material_ui.dart';
import 'package:pmhs_teras/pmhs_teras.dart';

import 'sesi.dart';
import 'skrin/skrin_kemudahan.dart';
import 'skrin/skrin_mesej.dart';
import 'skrin/skrin_notifikasi.dart';
import 'skrin/skrin_semakan.dart';
import 'skrin/skrin_utama.dart';
import 'sos.dart';

/// Everything the screens need: API, offline queue and the admin settings for the app.
class KonteksPemandu {
  KonteksPemandu(this.api, this.gilir, this.tetapan, this.selepasGilir);
  final KlienApi api;
  final BarisGilir gilir;
  final TetapanAplikasi tetapan;
  final VoidCallback selepasGilir;
}

class AplikasiPemandu extends StatelessWidget {
  const AplikasiPemandu({super.key, required this.paparan, required this.sesi, required this.api, required this.gilir});

  final TetapanPaparan paparan;
  final Sesi sesi;
  final KlienApi api;
  final BarisGilir gilir;

  @override
  Widget build(BuildContext context) {
    return SkopPaparan(
      tetapan: paparan,
      child: ListenableBuilder(
        listenable: Listenable.merge([paparan, sesi]),
        builder: (context, _) => MaterialApp(
          title: 'PMHS Pemandu',
          debugShowCheckedModeBanner: false,
          theme: temaPmhs(kontrasTinggi: paparan.kontrasTinggi),
          builder: (context, child) => MediaQuery(
            data: MediaQuery.of(context).copyWith(textScaler: TextScaler.linear(paparan.skalaTeks)),
            child: child!,
          ),
          home: sesi.masuk ? LamanPemandu(sesi: sesi, api: api, gilir: gilir) : SkrinLogMasuk(sesi: sesi),
        ),
      ),
    );
  }
}

class SkrinLogMasuk extends StatefulWidget {
  const SkrinLogMasuk({super.key, required this.sesi});
  final Sesi sesi;

  @override
  State<SkrinLogMasuk> createState() => _SkrinLogMasukState();
}

class _SkrinLogMasukState extends State<SkrinLogMasuk> {
  String? _ralat;

  @override
  Widget build(BuildContext context) {
    final t = context.t;
    return Scaffold(
      appBar: AppBar(title: const Text('PMHS Pemandu'), actions: const [ButangPaparan()]),
      body: Center(
        child: Padding(
          padding: const EdgeInsets.all(24),
          child: Column(
            mainAxisSize: MainAxisSize.min,
            children: [
              const Icon(Icons.badge_outlined, size: 64, color: biruApad),
              const SizedBox(height: 12),
              Text(t('Aplikasi pemandu kenderaan perdagangan berlesen APAD'), textAlign: TextAlign.center),
              const SizedBox(height: 4),
              Text(
                t('Log masuk dengan akaun PMHS anda (nama pengguna = no. kad pengenalan).'),
                textAlign: TextAlign.center,
                style: Theme.of(context).textTheme.bodySmall,
              ),
              const SizedBox(height: 20),
              FilledButton.icon(
                icon: const Icon(Icons.login),
                label: Text(t('Log masuk')),
                onPressed: () async {
                  try {
                    await widget.sesi.logMasuk();
                  } catch (e) {
                    setState(() => _ralat = t('Log masuk tidak berjaya. Cuba lagi.'));
                  }
                },
              ),
              if (_ralat != null)
                Padding(
                  padding: const EdgeInsets.only(top: 12),
                  child: Text(_ralat!, style: const TextStyle(color: merahPmhs)),
                ),
            ],
          ),
        ),
      ),
    );
  }
}

class LamanPemandu extends StatefulWidget {
  const LamanPemandu({super.key, required this.sesi, required this.api, required this.gilir, this.tabAwal = 0});
  final Sesi sesi;
  final KlienApi api;
  final BarisGilir gilir;
  final int tabAwal;

  @override
  State<LamanPemandu> createState() => _LamanPemanduState();
}

class _LamanPemanduState extends State<LamanPemandu> with WidgetsBindingObserver {
  late int _tab = widget.tabAwal;
  late final Set<int> _dilawati = {widget.tabAwal};
  TetapanAplikasi _tetapan = TetapanAplikasi.lalai();
  Timer? _pemasa;
  int _dalamGilir = 0;
  // Notification bell: unread count, polled at the admin interval (notifikasi.selang_tinjau_saat) while the app is open.
  Timer? _pemasaNotifikasi;
  int _belumDibaca = 0;
  int? _terkiniNotifikasi;
  int _selangNotifikasi = 15;

  @override
  void initState() {
    super.initState();
    WidgetsBinding.instance.addObserver(this);
    _dalamGilir = widget.gilir.bilangan;
    widget.api
        .dapat('api/aplikasi-pemandu/v1/tetapan')
        .then((d) {
          if (mounted) setState(() => _tetapan = TetapanAplikasi.json(d as Map<String, dynamic>));
        })
        .catchError((_) {});
    _hantarGilir();
    _pemasa = Timer.periodic(const Duration(minutes: 1), (_) => _hantarGilir());
    _semakNotifikasi();
    _mulaPush();
  }

  // Push (when the build has APAD's Firebase settings): register this phone for the driver's notifications, keep the
  // token fresh, and refresh the bell when a message arrives while the app is open.
  StreamSubscription<String>? _langganToken;
  StreamSubscription<dynamic>? _langganMesej;
  String? _tokenPush;

  Future<void> _mulaPush() async {
    if (!await PushPmhs.mula()) return;
    Future<void> daftar(String? t) async {
      if (t == null) return;
      _tokenPush = t;
      try {
        await widget.api.pos('api/aplikasi-pemandu/peranti', {'token': t, 'platform': PushPmhs.platform});
      } catch (_) {}
    }

    await daftar(await PushPmhs.token());
    _langganToken = PushPmhs.semasaDiperbaharui.listen(daftar);
    _langganMesej = PushPmhs.semasaTerbuka.listen((_) => _semakNotifikasi());
  }

  Future<void> _logKeluar() async {
    final t = _tokenPush;
    if (t != null) {
      try {
        await widget.api.pos('api/aplikasi-pemandu/peranti/buang', {'token': t, 'platform': PushPmhs.platform});
      } catch (_) {}
    }
    await widget.sesi.logKeluar();
  }

  @override
  void didChangeAppLifecycleState(AppLifecycleState state) {
    if (state == AppLifecycleState.resumed) {
      _hantarGilir();
      _semakNotifikasi();
    } else if (state == AppLifecycleState.paused) {
      _pemasaNotifikasi?.cancel();
    }
  }

  @override
  void dispose() {
    _langganToken?.cancel();
    _langganMesej?.cancel();
    WidgetsBinding.instance.removeObserver(this);
    _pemasa?.cancel();
    _pemasaNotifikasi?.cancel();
    super.dispose();
  }

  Future<void> _semakNotifikasi() async {
    _pemasaNotifikasi?.cancel();
    try {
      final peti = PetiNotifikasi.json(await widget.api.dapat('api/notifikasi', {'had': 5}) as Map<String, dynamic>);
      if (!mounted) return;
      final dahAda = _terkiniNotifikasi;
      final baru = dahAda == null ? const <Notifikasi>[] : peti.item.where((n) => n.id > dahAda && !n.dibaca).toList();
      setState(() {
        _belumDibaca = peti.belumDibaca;
        _terkiniNotifikasi = peti.terkiniId;
        _selangNotifikasi = peti.selangSaat.clamp(5, 300);
      });
      if (baru.isNotEmpty) {
        final t = context.t;
        ScaffoldMessenger.of(context).showSnackBar(
          SnackBar(
            content: Text(baru.length == 1 ? baru.first.tajuk : '${baru.length} ${t('notifikasi baharu')}'),
            action: SnackBarAction(label: t('Lihat'), onPressed: _bukaNotifikasi),
          ),
        );
      }
    } catch (_) {
      // Offline or signed out: try again at the next tick.
    }
    if (mounted) _pemasaNotifikasi = Timer(Duration(seconds: _selangNotifikasi), _semakNotifikasi);
  }

  Future<void> _bukaNotifikasi() async {
    await Navigator.of(context).push(
      MaterialPageRoute<void>(
        builder: (_) => SkrinNotifikasi(api: widget.api, bukaTab: (i) => setState(() => _dilawati.add(_tab = i))),
      ),
    );
    _semakNotifikasi();
  }

  Future<void> _hantarGilir() async {
    if (widget.gilir.bilangan == 0) {
      if (_dalamGilir != 0 && mounted) setState(() => _dalamGilir = 0);
      return;
    }
    final h = await widget.gilir.hantar(maksUmur: Duration(hours: _tetapan.jamMaksLuarTalian));
    if (!mounted) return;
    setState(() => _dalamGilir = h.baki);
    final t = context.t;
    final m = ScaffoldMessenger.of(context);
    if (h.dihantar > 0) m.showSnackBar(SnackBar(content: Text('${h.dihantar} ${t('rekod luar talian telah dihantar.')}')));
    for (final r in h.ditolak) {
      m.showSnackBar(SnackBar(content: Text('${t('Rekod luar talian ditolak pelayan:')} $r')));
    }
    if (h.luput > 0) m.showSnackBar(SnackBar(content: Text('${h.luput} ${t('rekod luar talian terlalu lama dan dibuang.')}')));
  }

  void _selepasGilir() => setState(() => _dalamGilir = widget.gilir.bilangan);

  @override
  Widget build(BuildContext context) {
    final t = context.t;
    final k = KonteksPemandu(widget.api, widget.gilir, _tetapan, _selepasGilir);
    final skrin = [
      SkrinUtama(k: k, bukaTab: (i) => setState(() => _dilawati.add(_tab = i))),
      SkrinSemakan(k: k),
      SkrinMesej(k: k),
      SkrinKemudahan(k: k),
    ];
    final tajuk = [t('Utama'), t('Semakan harian'), t('Mesej'), t('Kemudahan berdekatan')];
    return Scaffold(
      appBar: AppBar(
        title: Text(tajuk[_tab]),
        actions: [
          IconButton(
            tooltip: _belumDibaca == 0 ? t('Notifikasi') : '${t('Notifikasi')}: $_belumDibaca ${t('belum dibaca')}',
            onPressed: _bukaNotifikasi,
            icon: Badge(
              isLabelVisible: _belumDibaca > 0,
              label: Text(_belumDibaca > 99 ? '99+' : '$_belumDibaca'),
              backgroundColor: emasApad,
              textColor: biruTuaApad,
              child: Icon(_belumDibaca > 0 ? Icons.notifications_active : Icons.notifications_none),
            ),
          ),
          const ButangPaparan(),
          IconButton(tooltip: t('Log keluar'), onPressed: _logKeluar, icon: const Icon(Icons.logout)),
        ],
      ),
      body: SafeArea(
        child: Column(
          children: [
            if (_dalamGilir > 0)
              MaterialBanner(
                leading: const Icon(Icons.cloud_upload_outlined),
                content: Text('$_dalamGilir ${t('rekod menunggu rangkaian. Akan dihantar secara automatik.')}'),
                actions: [TextButton(onPressed: _hantarGilir, child: Text(t('Hantar sekarang')))],
              ),
            Expanded(
              child: IndexedStack(
                index: _tab,
                children: [for (var i = 0; i < skrin.length; i++) _dilawati.contains(i) ? skrin[i] : const SizedBox()],
              ),
            ),
          ],
        ),
      ),
      floatingActionButton: ButangSos(k: k),
      bottomNavigationBar: NavigationBar(
        selectedIndex: _tab,
        onDestinationSelected: (i) => setState(() => _dilawati.add(_tab = i)),
        destinations: [
          NavigationDestination(icon: const Icon(Icons.home_outlined), selectedIcon: const Icon(Icons.home), label: t('Utama')),
          NavigationDestination(icon: const Icon(Icons.fact_check_outlined), label: t('Semakan')),
          NavigationDestination(icon: const Icon(Icons.chat_outlined), label: t('Mesej')),
          NavigationDestination(icon: const Icon(Icons.local_gas_station_outlined), label: t('Kemudahan')),
        ],
      ),
    );
  }
}

/// Error with retry, shared by the driver screens.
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
