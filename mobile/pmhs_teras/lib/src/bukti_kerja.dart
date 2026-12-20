import 'dart:convert';

import 'package:crypto/crypto.dart';
import 'package:flutter/foundation.dart';

import 'api.dart';

/// Anti-robot check for public forms (complaints): fetches a proof-of-work challenge from api/awam/cabaran and finds
/// the number n with SHA-256(salt + n) == challenge (ALTCHA-compatible). Returns the value for the "bukti" field, or
/// null when the server does not require one (parameter captcha.aktif = 0). Runs off the UI thread.
Future<String?> buktiAntiRobot(KlienApi api) async {
  final c = await api.dapat('api/awam/cabaran') as Map;
  if (c['aktif'] != true) return null;
  final salt = c['salt'] as String;
  final challenge = c['challenge'] as String;
  final n = await compute(selesaikanCabaran, (salt, challenge, (c['maxnumber'] as num).toInt()));
  if (n == null) throw RalatApi(400, 'Pengesahan anti-robot gagal. Cuba lagi.');
  return base64.encode(
    utf8.encode(jsonEncode({'algorithm': c['algorithm'], 'challenge': challenge, 'number': n, 'salt': salt, 'signature': c['signature']})),
  );
}

/// The search itself (top level so it can run in another isolate). Null when no number up to the maximum matches.
int? selesaikanCabaran((String, String, int) c) {
  final (salt, challenge, maks) = c;
  for (var n = 0; n <= maks; n++) {
    if (sha256.convert(utf8.encode('$salt$n')).toString() == challenge) return n;
  }
  return null;
}
