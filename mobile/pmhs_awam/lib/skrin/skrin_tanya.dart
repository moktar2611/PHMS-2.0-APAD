import 'dart:async';

import 'package:material_ui/material_ui.dart';
import 'package:pmhs_teras/pmhs_teras.dart';

import '../aplikasi.dart';

/// "Tanya APAD", the public chatbot: questions about APAD services, complaint status, the next bus at a stop and notices.
/// Answers stream in from APAD's own AI server (POST api/awam/sembang). The greeting, suggested questions, disclaimer and
/// whether the chatbot is shown in the app at all are set by APAD administrators.
class SkrinTanya extends StatefulWidget {
  const SkrinTanya({super.key, required this.api});
  final KlienApi api;

  @override
  State<SkrinTanya> createState() => _SkrinTanyaState();
}

class _SkrinTanyaState extends State<SkrinTanya> {
  Future<StatusChatbotAwam>? _status;
  bool? _enStatus;
  final _mesej = <MesejSembang>[];
  final _kotak = TextEditingController();
  final _skrol = ScrollController();
  String? _sesiId;
  StreamSubscription<PeristiwaSse>? _langganan;
  bool _sesiPenuh = false;

  Future<StatusChatbotAwam> _muat(bool en) async =>
      StatusChatbotAwam.json(await widget.api.dapat('api/awam/sembang/status', {'bahasa': en ? 'en' : 'ms'}) as Map<String, dynamic>);

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    final en = context.paparan.inggeris;
    if (_enStatus != en) {
      _enStatus = en;
      _status = _muat(en);
    }
  }

  @override
  void dispose() {
    _langganan?.cancel();
    _kotak.dispose();
    _skrol.dispose();
    super.dispose();
  }

  void _keBawah() => WidgetsBinding.instance.addPostFrameCallback((_) {
    if (_skrol.hasClients) _skrol.jumpTo(_skrol.position.maxScrollExtent);
  });

  void _baharu() {
    _langganan?.cancel();
    setState(() {
      _langganan = null;
      _mesej.clear();
      _sesiId = null;
      _sesiPenuh = false;
    });
  }

  void _tanya(String soalan, StatusChatbotAwam status) {
    soalan = soalan.trim();
    if (soalan.isEmpty || _langganan != null) return;
    final jawapan = MesejSembang.pembantu()..menaip = true;
    setState(() {
      _kotak.clear();
      _mesej
        ..add(MesejSembang.pengguna(soalan))
        ..add(jawapan);
    });
    _keBawah();
    final gagal = context.t('Permintaan gagal. Sila cuba lagi.');
    void tamat() {
      if (!mounted) return;
      setState(() {
        jawapan.menaip = false;
        if (jawapan.teks.isEmpty && jawapan.ralat == null) jawapan.teks = context.t('(Tiada jawapan.)');
        _langganan = null;
      });
      _keBawah();
    }

    _langganan = widget.api
        .strimPeristiwa('api/awam/sembang', {
          'sesiId': _sesiId,
          'mesej': soalan,
          'bahasa': context.paparan.inggeris ? 'en' : 'ms',
          'saluran': 'APLIKASI',
        })
        .listen(
          (e) {
            setState(() {
              switch (e.nama) {
                case 'mula':
                  _sesiId = e.data['sesiId'] as String?;
                  jawapan.sumber = [
                    for (final d in (e.data['data'] as List? ?? [])) SumberJawapan.json(d as Map<String, dynamic>),
                    for (final r in (e.data['rujukan'] as List? ?? [])) SumberJawapan.json(r as Map<String, dynamic>),
                  ];
                case 'token':
                  jawapan.teks += '${e.data['t'] ?? ''}';
                case 'tamat':
                  jawapan.mesejId = (e.data['mesejId'] as num?)?.toInt();
                case 'ralat':
                  jawapan.ralat = '${e.data['mesej'] ?? ''}';
              }
            });
            _keBawah();
          },
          onError: (Object err) {
            if (err is RalatApi) {
              jawapan.ralat = err.medan['kod']?.first == 'SIBUK' && err.mesej.isEmpty ? status.sibuk : err.mesej;
              _sesiPenuh = err.medan['kod']?.first == 'SESI_PENUH';
            } else {
              jawapan.ralat = gagal;
            }
            tamat();
          },
          onDone: tamat,
          cancelOnError: true,
        );
  }

  Future<void> _nilai(MesejSembang m, int nilai) async {
    setState(() => m.nilai = nilai);
    try {
      await widget.api.pos('api/awam/sembang/maklum-balas', {'sesiId': _sesiId, 'mesejId': m.mesejId, 'nilai': nilai});
    } catch (_) {
      // Feedback is best effort.
    }
  }

  @override
  Widget build(BuildContext context) {
    final t = context.t;
    return FutureBuilder<StatusChatbotAwam>(
      future: _status,
      builder: (context, s) {
        if (s.hasError) return PaparanRalat(s.error!, cubaLagi: () => setState(() => _status = _muat(context.paparan.inggeris)));
        if (!s.hasData) return const Center(child: CircularProgressIndicator());
        final st = s.data!;
        if (!st.aktif || !st.paparAplikasi) {
          return Center(
            child: Padding(
              padding: const EdgeInsets.all(24),
              child: Text(st.dimatikan.isEmpty ? t('Tanya APAD tidak tersedia buat masa ini.') : st.dimatikan, textAlign: TextAlign.center),
            ),
          );
        }
        final skema = Theme.of(context).colorScheme;
        return Column(
          children: [
            Expanded(
              child: ListView(
                controller: _skrol,
                padding: const EdgeInsets.all(12),
                children: [
                  _Gelembung(teks: st.salam, pengguna: false),
                  if (_mesej.isEmpty)
                    Wrap(
                      spacing: 8,
                      runSpacing: 4,
                      children: [for (final c in st.cadangan) ActionChip(label: Text(c), onPressed: () => _tanya(c, st))],
                    ),
                  for (final m in _mesej) _Gelembung(teks: m.teks, pengguna: m.pengguna, mesej: m, nilai: (n) => _nilai(m, n)),
                  if (_sesiPenuh)
                    Align(
                      alignment: Alignment.centerLeft,
                      child: OutlinedButton(onPressed: _baharu, child: Text(t('Mulakan perbualan baharu'))),
                    ),
                ],
              ),
            ),
            Material(
              color: skema.surface,
              elevation: 3,
              child: Padding(
                padding: const EdgeInsets.fromLTRB(12, 8, 8, 4),
                child: Column(
                  mainAxisSize: MainAxisSize.min,
                  children: [
                    Row(
                      children: [
                        IconButton(onPressed: _baharu, tooltip: t('Perbualan baharu'), icon: const Icon(Icons.refresh)),
                        Expanded(
                          child: TextField(
                            controller: _kotak,
                            maxLength: st.panjangMesejMaks,
                            minLines: 1,
                            maxLines: 4,
                            textInputAction: TextInputAction.send,
                            onSubmitted: (v) => _tanya(v, st),
                            decoration: InputDecoration(
                              hintText: t('Taip soalan anda…'),
                              counterText: '',
                              border: const OutlineInputBorder(),
                            ),
                          ),
                        ),
                        const SizedBox(width: 4),
                        _langganan == null
                            ? IconButton.filled(
                                onPressed: () => _tanya(_kotak.text, st),
                                tooltip: t('Hantar'),
                                icon: const Icon(Icons.send),
                              )
                            : IconButton.filledTonal(
                                onPressed: () {
                                  _langganan?.cancel();
                                  final akhir = _mesej.last;
                                  setState(() {
                                    akhir.menaip = false;
                                    akhir.ralat = t('Dihentikan.');
                                    _langganan = null;
                                  });
                                },
                                tooltip: t('Henti'),
                                icon: const Icon(Icons.stop),
                              ),
                      ],
                    ),
                    Text(st.penafian, style: Theme.of(context).textTheme.bodySmall),
                  ],
                ),
              ),
            ),
          ],
        );
      },
    );
  }
}

class _Gelembung extends StatelessWidget {
  const _Gelembung({required this.teks, required this.pengguna, this.mesej, this.nilai});
  final String teks;
  final bool pengguna;
  final MesejSembang? mesej;
  final void Function(int)? nilai;

  @override
  Widget build(BuildContext context) {
    final t = context.t;
    final skema = Theme.of(context).colorScheme;
    final m = mesej;
    // Markdown markers the model may use are dropped; the app shows plain text.
    final bersih = teks.replaceAll('**', '').replaceAll(RegExp(r'^#{1,4}\s+', multiLine: true), '');
    return Align(
      alignment: pengguna ? Alignment.centerRight : Alignment.centerLeft,
      child: Container(
        constraints: BoxConstraints(maxWidth: MediaQuery.of(context).size.width * 0.85),
        margin: const EdgeInsets.symmetric(vertical: 4),
        child: Material(
          color: pengguna ? skema.primary : skema.surfaceContainerHighest,
          borderRadius: BorderRadius.circular(12),
          clipBehavior: Clip.antiAlias,
          child: Padding(
            padding: const EdgeInsets.all(12),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                if (m != null && m.menaip && teks.isEmpty)
                  Text(t('Sedang mencari jawapan…'), style: const TextStyle(fontStyle: FontStyle.italic))
                else if (bersih.isNotEmpty)
                  SelectableText(bersih, style: TextStyle(color: pengguna ? skema.onPrimary : null)),
                if (m != null && !m.pengguna && !m.menaip) ...[
                  if (m.sumber.isNotEmpty)
                    ExpansionTile(
                      tilePadding: EdgeInsets.zero,
                      dense: true,
                      title: Text('${t('Rujukan')} (${m.sumber.length})'),
                      children: [
                        for (final s in m.sumber)
                          Align(
                            alignment: Alignment.centerLeft,
                            child: Text('[${s.no}] ${s.tajuk}', style: Theme.of(context).textTheme.bodySmall),
                          ),
                      ],
                    ),
                  if (m.ralat != null)
                    Text(
                      m.ralat!,
                      style: TextStyle(color: skema.error, fontWeight: FontWeight.w600),
                    ),
                  if (m.mesejId != null)
                    m.nilai != null
                        ? Text(t('Terima kasih atas maklum balas anda.'), style: Theme.of(context).textTheme.bodySmall)
                        : Row(
                            mainAxisSize: MainAxisSize.min,
                            children: [
                              Text(t('Adakah jawapan ini membantu?'), style: Theme.of(context).textTheme.bodySmall),
                              IconButton(
                                tooltip: t('Membantu'),
                                onPressed: () => nilai?.call(1),
                                icon: const Icon(Icons.thumb_up_outlined, size: 20),
                              ),
                              IconButton(
                                tooltip: t('Tidak membantu'),
                                onPressed: () => nilai?.call(-1),
                                icon: const Icon(Icons.thumb_down_outlined, size: 20),
                              ),
                            ],
                          ),
                ],
              ],
            ),
          ),
        ),
      ),
    );
  }
}
