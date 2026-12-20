import 'package:material_ui/material_ui.dart';

/// APAD palette, same as the web portal (taken from www.apad.gov.my): strip blue, footer blue, navy, gold accent.
const biruApad = Color(0xFF1545B3);
const biruGelapApad = Color(0xFF00428A);
const biruTuaApad = Color(0xFF131949);
const biruMudaApad = Color(0xFFECF5FF);
const emasApad = Color(0xFFF5B800);
const hijauPmhs = Color(0xFF2E7D32);
const kuningPmhs = Color(0xFFF9A825);
const merahPmhs = Color(0xFFC62828);

/// App theme; [kontrasTinggi] gives a black/yellow high-contrast scheme for low-vision users.
ThemeData temaPmhs({bool kontrasTinggi = false}) {
  if (kontrasTinggi) {
    const skema = ColorScheme.highContrastDark(primary: Color(0xFFFFEB3B), secondary: Color(0xFFFFEB3B), surface: Colors.black);
    return ThemeData(colorScheme: skema, useMaterial3: true, scaffoldBackgroundColor: Colors.black);
  }
  final skema = ColorScheme.fromSeed(seedColor: biruApad, primary: biruApad, secondary: emasApad, tertiary: biruGelapApad);
  return ThemeData(
    colorScheme: skema,
    useMaterial3: true,
    scaffoldBackgroundColor: biruMudaApad,
    appBarTheme: const AppBarTheme(backgroundColor: biruApad, foregroundColor: Colors.white),
    cardTheme: const CardThemeData(color: Colors.white, surfaceTintColor: Colors.white),
    navigationBarTheme: const NavigationBarThemeData(backgroundColor: Colors.white, indicatorColor: Color(0xFFE4EDFF)),
    filledButtonTheme: FilledButtonThemeData(
      style: FilledButton.styleFrom(backgroundColor: biruApad, foregroundColor: Colors.white),
    ),
    inputDecorationTheme: const InputDecorationTheme(border: OutlineInputBorder(), isDense: true),
  );
}

/// Small coloured pill for a route code, e.g. "T101".
class CipLaluan extends StatelessWidget {
  const CipLaluan(this.kod, {super.key, this.warna, this.warnaTeks});
  final String kod;

  /// Route colour as ARGB (from the timetable feed or the mode); theme primary when null.
  final int? warna;
  final int? warnaTeks;

  @override
  Widget build(BuildContext context) {
    final s = Theme.of(context).colorScheme;
    final latar = warna == null ? s.primary : Color(warna!);
    final teks = warnaTeks != null
        ? Color(warnaTeks!)
        : warna == null
        ? s.onPrimary
        : (latar.computeLuminance() > .5 ? Colors.black : Colors.white);
    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 6, vertical: 2),
      decoration: BoxDecoration(color: latar, borderRadius: BorderRadius.circular(4)),
      child: Text(
        kod,
        style: TextStyle(color: teks, fontWeight: FontWeight.bold),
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
