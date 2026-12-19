/// Malaysia time is UTC+8 all year (no daylight saving), so times are shown in MYT whatever the phone's zone.
DateTime myt(DateTime t) => t.toUtc().add(const Duration(hours: 8));

String _d2(int n) => n.toString().padLeft(2, '0');

/// "08:05" in Malaysia time.
String jam(DateTime t) {
  final m = myt(t);
  return '${_d2(m.hour)}:${_d2(m.minute)}';
}

/// "19/12/2026 08:05" in Malaysia time.
String tarikhJam(DateTime t) {
  final m = myt(t);
  return '${_d2(m.day)}/${_d2(m.month)}/${m.year} ${_d2(m.hour)}:${_d2(m.minute)}';
}

/// "750 m" or "1.2 km".
String jarak(int meter) => meter < 1000 ? '$meter m' : '${(meter / 1000).toStringAsFixed(1)} km';

/// "RM 12.40" from sen.
String ringgit(int sen) => 'RM ${(sen / 100).toStringAsFixed(2)}';

DateTime? tarikhAtauNull(Object? v) => v == null ? null : DateTime.parse(v as String);

/// Parse a DateTimeOffset from the API.
DateTime masa(Object? v) => DateTime.parse(v as String);
