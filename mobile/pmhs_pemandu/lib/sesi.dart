import 'package:flutter/foundation.dart';
import 'package:flutter_appauth/flutter_appauth.dart';
import 'package:flutter_secure_storage/flutter_secure_storage.dart';

import 'konfigurasi.dart';

/// Driver sign-in. The driver signs in with their PMHS account (username = 12-digit IC) in the system browser
/// (Keycloak, with OTP), never inside the app.
abstract class Sesi extends ChangeNotifier {
  bool get masuk;
  Future<String?> token();
  Future<void> pulih();
  Future<void> logMasuk();
  Future<void> logKeluar();
}

/// OIDC authorization code + PKCE through flutter_appauth. The refresh token is kept in the phone's secure storage
/// (Android Keystore / iOS Keychain), so the driver stays signed in as long as Keycloak allows.
class SesiAppAuth extends Sesi {
  SesiAppAuth({FlutterAppAuth? appAuth, FlutterSecureStorage? stor})
    : _appAuth = appAuth ?? const FlutterAppAuth(),
      _stor = stor ?? const FlutterSecureStorage();

  final FlutterAppAuth _appAuth;
  final FlutterSecureStorage _stor;
  static const _kunciRefresh = 'pmhs.refresh';
  static const _kunciId = 'pmhs.id_token';
  String? _akses;
  DateTime? _tamat;
  String? _refresh;
  String? _idToken;

  static const _skop = ['openid', 'profile'];
  bool get _tidakSelamat => penerbitKeycloak.startsWith('http://');

  @override
  bool get masuk => _refresh != null || _akses != null;

  void _simpan(TokenResponse r) {
    _akses = r.accessToken;
    _tamat = r.accessTokenExpirationDateTime;
    _refresh = r.refreshToken ?? _refresh;
    _idToken = r.idToken ?? _idToken;
    if (_refresh != null) _stor.write(key: _kunciRefresh, value: _refresh);
    if (_idToken != null) _stor.write(key: _kunciId, value: _idToken);
  }

  @override
  Future<void> pulih() async {
    _refresh = await _stor.read(key: _kunciRefresh);
    _idToken = await _stor.read(key: _kunciId);
    if (_refresh != null) {
      try {
        await _segarkan();
      } catch (_) {
        // offline: keep the refresh token and try again on the next request
      }
    }
    notifyListeners();
  }

  Future<void> _segarkan() async {
    final r = await _appAuth.token(
      TokenRequest(
        idKlien,
        alamatKembali,
        issuer: penerbitKeycloak,
        refreshToken: _refresh,
        scopes: _skop,
        allowInsecureConnections: _tidakSelamat,
      ),
    );
    _simpan(r);
  }

  @override
  Future<String?> token() async {
    if (_akses != null && _tamat != null && _tamat!.isAfter(DateTime.now().add(const Duration(seconds: 30)))) return _akses;
    if (_refresh == null) return null;
    try {
      await _segarkan();
    } on FlutterAppAuthPlatformException {
      await _kosongkan();
      return null;
    }
    return _akses;
  }

  @override
  Future<void> logMasuk() async {
    final r = await _appAuth.authorizeAndExchangeCode(
      AuthorizationTokenRequest(idKlien, alamatKembali, issuer: penerbitKeycloak, scopes: _skop, allowInsecureConnections: _tidakSelamat),
    );
    _simpan(r);
    notifyListeners();
  }

  Future<void> _kosongkan() async {
    _akses = _refresh = _idToken = null;
    await _stor.deleteAll();
    notifyListeners();
  }

  @override
  Future<void> logKeluar() async {
    final id = _idToken;
    await _kosongkan();
    if (id != null) {
      try {
        await _appAuth.endSession(
          EndSessionRequest(
            idTokenHint: id,
            postLogoutRedirectUrl: alamatKembali,
            issuer: penerbitKeycloak,
            allowInsecureConnections: _tidakSelamat,
          ),
        );
      } catch (_) {}
    }
  }
}

/// Fixed token for development builds and tests.
class SesiUjian extends Sesi {
  SesiUjian(this._token);
  String? _token;

  @override
  bool get masuk => _token != null;
  @override
  Future<String?> token() async => _token;
  @override
  Future<void> pulih() async {}
  @override
  Future<void> logMasuk() async {}
  @override
  Future<void> logKeluar() async {
    _token = null;
    notifyListeners();
  }
}
