import 'dart:convert';

import 'package:shared_preferences/shared_preferences.dart';

import 'api.dart';

/// One POST waiting to be sent. The body carries a client UUID, so sending it twice is harmless.
class ItemGilir {
  ItemGilir(this.laluan, this.badan, this.dicipta);
  factory ItemGilir.json(Map<String, dynamic> j) =>
      ItemGilir(j['laluan'] as String, j['badan'] as Map<String, dynamic>, DateTime.parse(j['dicipta'] as String));
  final String laluan;
  final Map<String, dynamic> badan;
  final DateTime dicipta;
  Map<String, dynamic> toJson() => {'laluan': laluan, 'badan': badan, 'dicipta': dicipta.toUtc().toIso8601String()};
}

/// Result of sending what is queued.
class HasilHantar {
  HasilHantar(this.dihantar, this.ditolak, this.luput, this.baki);
  final int dihantar;
  final List<String> ditolak;
  final int luput;
  final int baki;
}

/// Offline queue for the driver app (checklists, messages, SOS when there is no signal).
/// Items are kept on the device in shared preferences and sent in order when the network is back.
/// Items older than the admin setting apl.jam_maks_luar_talian are dropped and reported.
class BarisGilir {
  BarisGilir(this._prefs, this._api, {this.kunci = 'pmhs.baris_gilir', DateTime Function()? jam}) : _jam = jam ?? DateTime.now;

  final SharedPreferences _prefs;
  final KlienApi _api;
  final String kunci;
  final DateTime Function() _jam;
  bool _sedang = false;

  List<ItemGilir> get item {
    final s = _prefs.getString(kunci);
    if (s == null) return [];
    return (jsonDecode(s) as List).cast<Map<String, dynamic>>().map(ItemGilir.json).toList();
  }

  int get bilangan => item.length;

  Future<void> _simpan(List<ItemGilir> s) => _prefs.setString(kunci, jsonEncode(s.map((e) => e.toJson()).toList()));

  /// Send now; when there is no network, queue it and return false. Other errors are thrown.
  Future<bool> hantarAtauGilir(String laluan, Map<String, dynamic> badan) async {
    try {
      await _api.pos(laluan, badan);
      return true;
    } on RalatApi catch (e) {
      if (!e.rangkaian && e.status < 500) rethrow;
      await _simpan([...item, ItemGilir(laluan, badan, _jam())]);
      return false;
    }
  }

  /// Send the queue in order. Stops at the first network/server failure so order is kept.
  Future<HasilHantar> hantar({required Duration maksUmur}) async {
    if (_sedang) return HasilHantar(0, const [], 0, bilangan);
    _sedang = true;
    try {
      var baki = item;
      var dihantar = 0, luput = 0;
      final ditolak = <String>[];
      while (baki.isNotEmpty) {
        final x = baki.first;
        if (_jam().difference(x.dicipta) > maksUmur) {
          luput++;
        } else {
          try {
            await _api.pos(x.laluan, x.badan);
            dihantar++;
          } on RalatApi catch (e) {
            if (e.rangkaian || e.status >= 500 || e.status == 401) break;
            ditolak.add(e.toString());
          }
        }
        baki = baki.sublist(1);
        await _simpan(baki);
      }
      return HasilHantar(dihantar, ditolak, luput, baki.length);
    } finally {
      _sedang = false;
    }
  }
}
