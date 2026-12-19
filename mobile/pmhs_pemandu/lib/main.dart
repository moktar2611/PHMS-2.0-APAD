import 'package:material_ui/material_ui.dart';
import 'package:pmhs_teras/pmhs_teras.dart';
import 'package:shared_preferences/shared_preferences.dart';

import 'aplikasi.dart';
import 'konfigurasi.dart';
import 'sesi.dart';

Future<void> main() async {
  WidgetsFlutterBinding.ensureInitialized();
  final prefs = await SharedPreferences.getInstance();
  final Sesi sesi = tokenUjian.isNotEmpty ? SesiUjian(tokenUjian) : SesiAppAuth();
  await sesi.pulih();
  final api = KlienApi(alamatApi(), token: sesi.token);
  runApp(AplikasiPemandu(paparan: TetapanPaparan(prefs), sesi: sesi, api: api, gilir: BarisGilir(prefs, api)));
}
