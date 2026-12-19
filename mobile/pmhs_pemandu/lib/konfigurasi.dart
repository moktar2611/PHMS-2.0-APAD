import 'package:flutter/foundation.dart';

/// PMHS API address (`--dart-define=PMHS_API=...`). Web defaults to the serving origin, phones to the emulator host.
Uri alamatApi() {
  const d = String.fromEnvironment('PMHS_API');
  if (d.isNotEmpty) return Uri.parse(d);
  if (kIsWeb) return Uri.base.replace(path: '/', query: '', fragment: '');
  return Uri.parse('http://10.0.2.2:5100/');
}

/// Keycloak realm (`--dart-define=PMHS_KEYCLOAK=https://sso.../realms/pmhs`).
const penerbitKeycloak = String.fromEnvironment('PMHS_KEYCLOAK', defaultValue: 'http://10.0.2.2:8080/realms/pmhs');

/// Public OIDC client for this app (PKCE, no secret), defined in keycloak/realm-pmhs.json.
const idKlien = 'pmhs-aplikasi-pemandu';
const alamatKembali = 'my.gov.apad.pmhs.pemandu:/oauth2redirect';

/// DEVELOPMENT ONLY: a ready access token for the web build used in screenshots and demos
/// (`--dart-define=PMHS_TOKEN_UJIAN=...`). Never set in a release build.
const tokenUjian = String.fromEnvironment('PMHS_TOKEN_UJIAN');
