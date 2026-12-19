import 'package:flutter/foundation.dart';

/// PMHS server address. Build with `--dart-define=PMHS_API=https://...`; the web build defaults to the
/// address it is served from (behind the portal's reverse proxy), the phone build to the Android emulator host.
Uri alamatApi() {
  const d = String.fromEnvironment('PMHS_API');
  if (d.isNotEmpty) return Uri.parse(d);
  if (kIsWeb) return Uri.base.replace(path: '/', query: '', fragment: '');
  return Uri.parse('http://10.0.2.2:5100/');
}
