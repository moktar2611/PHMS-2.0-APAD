import 'package:material_ui/material_ui.dart';

/// APAD blue, same as the web portal (--biru).
const biruApad = Color(0xFF0B3D6B);
const hijauPmhs = Color(0xFF2E7D32);
const kuningPmhs = Color(0xFFF9A825);
const merahPmhs = Color(0xFFC62828);

/// App theme; [kontrasTinggi] gives a black/yellow high-contrast scheme for low-vision users.
ThemeData temaPmhs({bool kontrasTinggi = false}) {
  if (kontrasTinggi) {
    const skema = ColorScheme.highContrastDark(primary: Color(0xFFFFEB3B), secondary: Color(0xFFFFEB3B), surface: Colors.black);
    return ThemeData(colorScheme: skema, useMaterial3: true, scaffoldBackgroundColor: Colors.black);
  }
  final skema = ColorScheme.fromSeed(seedColor: biruApad, primary: biruApad);
  return ThemeData(
    colorScheme: skema,
    useMaterial3: true,
    appBarTheme: const AppBarTheme(backgroundColor: biruApad, foregroundColor: Colors.white),
    inputDecorationTheme: const InputDecorationTheme(border: OutlineInputBorder(), isDense: true),
  );
}

/// Small coloured pill for a route code, e.g. "T101".
class CipLaluan extends StatelessWidget {
  const CipLaluan(this.kod, {super.key});
  final String kod;

  @override
  Widget build(BuildContext context) {
    final s = Theme.of(context).colorScheme;
    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 6, vertical: 2),
      decoration: BoxDecoration(color: s.primary, borderRadius: BorderRadius.circular(4)),
      child: Text(
        kod,
        style: TextStyle(color: s.onPrimary, fontWeight: FontWeight.bold),
      ),
    );
  }
}

/// Coloured status label (green / amber / red / grey).
class LabelStatus extends StatelessWidget {
  const LabelStatus(this.teks, {super.key, this.warna});
  final String teks;
  final Color? warna;

  @override
  Widget build(BuildContext context) {
    final w = warna ?? Colors.blueGrey;
    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 2),
      decoration: BoxDecoration(color: w.withValues(alpha: .12), borderRadius: BorderRadius.circular(99)),
      child: Text(
        teks,
        style: TextStyle(color: w, fontWeight: FontWeight.w600, fontSize: 12),
      ),
    );
  }
}
