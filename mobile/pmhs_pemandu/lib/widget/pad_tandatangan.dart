import 'dart:typed_data';
import 'dart:ui' as ui;

import 'package:material_ui/material_ui.dart';

/// Holds the strokes of a handwritten signature and turns them into a PNG.
class PengawalTandatangan extends ChangeNotifier {
  final List<List<Offset>> _garisan = [];
  Size _saiz = Size.zero;

  List<List<Offset>> get garisan => _garisan;
  bool get kosong => _garisan.every((g) => g.length < 2);

  void mula(Offset p) {
    _garisan.add([p]);
    notifyListeners();
  }

  void tambah(Offset p) {
    if (_garisan.isEmpty) return;
    _garisan.last.add(p);
    notifyListeners();
  }

  void padam() {
    _garisan.clear();
    notifyListeners();
  }

  /// Black strokes on white, at [skala] times the on-screen size (PNG stays well under the admin size limit).
  Future<Uint8List> png({double skala = 1.0}) async {
    final w = (_saiz.width * skala).ceil().clamp(1, 1200), h = (_saiz.height * skala).ceil().clamp(1, 600);
    final rakam = ui.PictureRecorder();
    final c = Canvas(rakam);
    c.drawRect(Rect.fromLTWH(0, 0, w.toDouble(), h.toDouble()), Paint()..color = Colors.white);
    c.scale(skala);
    _LukisTandatangan(_garisan, Colors.black).paint(c, _saiz);
    final imej = await rakam.endRecording().toImage(w, h);
    final b = await imej.toByteData(format: ui.ImageByteFormat.png);
    return b!.buffer.asUint8List();
  }
}

/// Signature box drawn with a finger or stylus.
class PadTandatangan extends StatelessWidget {
  const PadTandatangan({super.key, required this.pengawal, this.tinggi = 160});
  final PengawalTandatangan pengawal;
  final double tinggi;

  @override
  Widget build(BuildContext context) {
    return LayoutBuilder(
      builder: (context, k) {
        pengawal._saiz = Size(k.maxWidth, tinggi);
        return Container(
          height: tinggi,
          decoration: BoxDecoration(
            color: Colors.white,
            border: Border.all(color: Colors.blueGrey),
            borderRadius: BorderRadius.circular(6),
          ),
          child: ClipRect(
            child: GestureDetector(
              behavior: HitTestBehavior.opaque,
              onPanStart: (d) => pengawal.mula(d.localPosition),
              onPanUpdate: (d) => pengawal.tambah(d.localPosition),
              child: ListenableBuilder(
                listenable: pengawal,
                builder: (_, _) => CustomPaint(painter: _LukisTandatangan(pengawal.garisan, Colors.black), size: Size.infinite),
              ),
            ),
          ),
        );
      },
    );
  }
}

class _LukisTandatangan extends CustomPainter {
  _LukisTandatangan(this.garisan, this.warna);
  final List<List<Offset>> garisan;
  final Color warna;

  @override
  void paint(Canvas canvas, Size size) {
    final p = Paint()
      ..color = warna
      ..strokeWidth = 2.5
      ..strokeCap = StrokeCap.round
      ..style = PaintingStyle.stroke;
    for (final g in garisan) {
      if (g.length < 2) continue;
      final laluan = Path()..moveTo(g.first.dx, g.first.dy);
      for (final x in g.skip(1)) {
        laluan.lineTo(x.dx, x.dy);
      }
      canvas.drawPath(laluan, p);
    }
  }

  @override
  bool shouldRepaint(covariant _LukisTandatangan old) => true;
}
