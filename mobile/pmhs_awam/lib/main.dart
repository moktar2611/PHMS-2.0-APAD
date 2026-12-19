import 'package:material_ui/material_ui.dart';
import 'package:pmhs_teras/pmhs_teras.dart';
import 'package:shared_preferences/shared_preferences.dart';

import 'aplikasi.dart';
import 'konfigurasi.dart';

Future<void> main() async {
  WidgetsFlutterBinding.ensureInitialized();
  final prefs = await SharedPreferences.getInstance();
  runApp(AplikasiAwam(paparan: TetapanPaparan(prefs), api: KlienApi(alamatApi())));
}
