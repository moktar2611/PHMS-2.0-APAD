import 'package:firebase_core/firebase_core.dart';
import 'package:firebase_messaging/firebase_messaging.dart';
import 'package:flutter/foundation.dart';

/// Push notifications through Firebase Cloud Messaging. APAD's Firebase project is given at build time:
///   flutter build apk --dart-define=FCM_API_KEY=... --dart-define=FCM_APP_ID=... \
///     --dart-define=FCM_SENDER_ID=... --dart-define=FCM_PROJECT_ID=...
/// Without them push is simply off and the apps work as before (the inbox still refreshes when opened).
class PushPmhs {
  PushPmhs._();

  static const _apiKey = String.fromEnvironment('FCM_API_KEY');
  static const _appId = String.fromEnvironment('FCM_APP_ID');
  static const _senderId = String.fromEnvironment('FCM_SENDER_ID');
  static const _projectId = String.fromEnvironment('FCM_PROJECT_ID');

  static bool get dikonfigurasi => _apiKey.isNotEmpty && _appId.isNotEmpty && _senderId.isNotEmpty && _projectId.isNotEmpty;

  static bool _sedia = false;

  /// Starts Firebase and asks for permission. Returns false when push is not configured or not allowed.
  static Future<bool> mula() async {
    if (_sedia) return true;
    if (!dikonfigurasi || kIsWeb) return false;
    try {
      await Firebase.initializeApp(
        options: const FirebaseOptions(apiKey: _apiKey, appId: _appId, messagingSenderId: _senderId, projectId: _projectId),
      );
      final izin = await FirebaseMessaging.instance.requestPermission();
      _sedia = izin.authorizationStatus != AuthorizationStatus.denied;
    } catch (e) {
      debugPrint('Push tidak dapat dimulakan: $e');
      _sedia = false;
    }
    return _sedia;
  }

  /// The device token for the driver app, kept fresh with [semasaDiperbaharui].
  // register()/onRegistered need FID registration switched on in each app's native config, so the
  // token API stays until that is set up for the production apps.
  // ignore: deprecated_member_use
  static Future<String?> token() async => _sedia ? FirebaseMessaging.instance.getToken() : null;

  // ignore: deprecated_member_use
  static Stream<String> get semasaDiperbaharui => _sedia ? FirebaseMessaging.instance.onTokenRefresh : const Stream.empty();

  /// Public app: announcements go to everyone on the topic (no account, nothing stored about the phone).
  static Future<void> langganTopik(String topik) async {
    if (_sedia) await FirebaseMessaging.instance.subscribeToTopic(topik);
  }

  /// Messages that arrive while the app is open (shown by the app as a banner or by refreshing the inbox).
  static Stream<RemoteMessage> get semasaTerbuka => _sedia ? FirebaseMessaging.onMessage : const Stream.empty();

  /// Platform name the API expects.
  static String get platform => defaultTargetPlatform == TargetPlatform.iOS ? 'ios' : 'android';
}
