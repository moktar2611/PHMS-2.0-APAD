import 'package:material_ui/material_ui.dart';
import 'package:shared_preferences/shared_preferences.dart';

/// Display settings the user picks in the app (language, high contrast, text size), kept on the device.
class TetapanPaparan extends ChangeNotifier {
  TetapanPaparan(this._prefs)
    : _en = _prefs?.getBool('pmhs.en') ?? false,
      _kontras = _prefs?.getBool('pmhs.kontras') ?? false,
      _skala = _prefs?.getDouble('pmhs.skala') ?? 1.0;

  final SharedPreferences? _prefs;
  bool _en;
  bool _kontras;
  double _skala;

  bool get inggeris => _en;
  bool get kontrasTinggi => _kontras;
  double get skalaTeks => _skala;

  set inggeris(bool v) {
    _en = v;
    _prefs?.setBool('pmhs.en', v);
    notifyListeners();
  }

  set kontrasTinggi(bool v) {
    _kontras = v;
    _prefs?.setBool('pmhs.kontras', v);
    notifyListeners();
  }

  /// Text size from 0.8x to 1.6x (A- / A+).
  void ubahSaiz(int langkah) {
    _skala = (_skala + langkah * 0.15).clamp(0.8, 1.6);
    _prefs?.setDouble('pmhs.skala', _skala);
    notifyListeners();
  }

  /// Text in the chosen language. Keys are the Bahasa Melayu text; English comes from [inggerisTeks].
  String t(String bm) => _en ? (inggerisTeks[bm] ?? bm) : bm;
}

/// Gives every widget below it access to [TetapanPaparan] through `context.t(...)` and `context.paparan`.
class SkopPaparan extends InheritedNotifier<TetapanPaparan> {
  const SkopPaparan({super.key, required TetapanPaparan tetapan, required super.child}) : super(notifier: tetapan);

  static TetapanPaparan dari(BuildContext context) => context.dependOnInheritedWidgetOfExactType<SkopPaparan>()!.notifier!;
}

extension TeksKonteks on BuildContext {
  TetapanPaparan get paparan => SkopPaparan.dari(this);
  String t(String bm) => SkopPaparan.dari(this).t(bm);
}

/// Language, text size and contrast buttons for an app bar.
class ButangPaparan extends StatelessWidget {
  const ButangPaparan({super.key});

  @override
  Widget build(BuildContext context) {
    final p = context.paparan;
    return PopupMenuButton<String>(
      tooltip: p.t('Paparan dan bahasa'),
      icon: const Icon(Icons.text_fields),
      onSelected: (v) {
        switch (v) {
          case 'bahasa':
            p.inggeris = !p.inggeris;
          case 'kontras':
            p.kontrasTinggi = !p.kontrasTinggi;
          case 'besar':
            p.ubahSaiz(1);
          case 'kecil':
            p.ubahSaiz(-1);
        }
      },
      itemBuilder: (_) => [
        PopupMenuItem(value: 'bahasa', child: Text(p.inggeris ? 'Bahasa Melayu' : 'English')),
        CheckedPopupMenuItem(value: 'kontras', checked: p.kontrasTinggi, child: Text(p.t('Kontras tinggi'))),
        PopupMenuItem(value: 'besar', child: Text('A+  ${p.t('Besarkan teks')}')),
        PopupMenuItem(value: 'kecil', child: Text('A-  ${p.t('Kecilkan teks')}')),
      ],
    );
  }
}

/// English text for both apps. A key with no entry is shown in Bahasa Melayu.
const inggerisTeks = <String, String>{
  // shared
  'Paparan dan bahasa': 'Display and language',
  'Kontras tinggi': 'High contrast',
  'Besarkan teks': 'Larger text',
  'Kecilkan teks': 'Smaller text',
  'Cuba lagi': 'Try again',
  'Muat semula': 'Refresh',
  'minit': 'min',
  'Tutup': 'Close',
  'Hantar': 'Send',
  'Batal': 'Cancel',
  'Tiada sambungan ke pelayan PMHS.': 'No connection to the PMHS server.',
  // public app
  'Perancang Perjalanan': 'Journey Planner',
  'Rancang': 'Plan',
  'Ketibaan': 'Departures',
  'Berdekatan': 'Nearby',
  'Notis': 'Notices',
  'Aduan': 'Complaint',
  'Dari': 'From',
  'Ke': 'To',
  'Taip nama hentian, terminal atau tempat': 'Type a stop, terminal or place',
  'Lokasi semasa saya': 'My current location',
  'Bertolak pada': 'Depart at',
  'Tiba sebelum': 'Arrive by',
  'Sekarang': 'Now',
  'Laluan terpantas': 'Fastest route',
  'Kurang pertukaran': 'Fewer transfers',
  'Kurang berjalan kaki': 'Less walking',
  'Cari perjalanan': 'Find journeys',
  'Pilih lokasi daripada senarai cadangan.': 'Choose a location from the suggestions.',
  'Tiada perjalanan ditemui untuk carian ini.': 'No journeys found for this search.',
  'Ke dan dari stesen': 'To and from the station',
  'Teksi': 'Taxi',
  'E-hailing': 'E-hailing',
  'Tempah': 'Book',
  'Jadual sahaja': 'Timetable only',
  'Platform': 'Platform',
  'menunggu': 'waiting',
  'Anggaran teksi dan e-hailing': 'Taxi and e-hailing estimate',
  'Tambang teksi / e-hailing': 'Taxi / e-hailing fare',
  'Anggaran tambang e-hailing ialah tekaan; harga sebenar ditetapkan oleh platform.':
      'The e-hailing fare is an estimate; the platform sets the real price.',
  'Waktu rel dan feri ialah jadual rasmi, bukan masa langsung.': 'Rail and ferry times are timetabled, not live.',
  'hentian/stesen': 'stops/stations',
  'Terus': 'Direct',
  'pertukaran': 'transfers',
  'jalan kaki': 'walking',
  'Jalan kaki': 'Walk',
  'Bas': 'Bus',
  'hentian': 'stops',
  'Lewat': 'Late',
  'Tepat masa': 'On time',
  'Dijadualkan': 'Scheduled',
  'Langsung': 'Live',
  'Garis masa perjalanan': 'Trip timeline',
  'Anggaran teksi': 'Taxi estimate',
  'Anggaran tambang meter mengikut tarif teksi APAD, tanpa tol dan caj tambahan.':
      'Metered fare estimate from APAD taxi tariffs, excluding tolls and surcharges.',
  'Notis perjalanan': 'Travel notices',
  'Tiada notis aktif.': 'No active notices.',
  'Papan ketibaan hentian': 'Stop departure board',
  'Cari hentian': 'Find a stop',
  'Hentian utama': 'Main stops',
  'Tiada bas dalam tempoh ini.': 'No buses in this period.',
  'Kebolehcapaian OKU tersedia': 'Wheelchair accessible',
  'Dikemas kini': 'Updated',
  'Hentian berdekatan': 'Nearby stops',
  'Benarkan akses lokasi untuk melihat hentian berdekatan.': 'Allow location access to see nearby stops.',
  'Tiada hentian dalam radius ini.': 'No stops within this radius.',
  'Hantar aduan': 'Submit a complaint',
  'Kod QR pemandu (pilihan)': 'Driver QR code (optional)',
  'Imbas kod QR': 'Scan QR code',
  'No. pendaftaran kenderaan': 'Vehicle registration no.',
  'Kategori': 'Category',
  'Keterangan': 'Description',
  'Nama (pilihan)': 'Name (optional)',
  'No. telefon (pilihan)': 'Phone no. (optional)',
  'E-mel (pilihan)': 'Email (optional)',
  'Aduan diterima. No. rujukan:': 'Complaint received. Reference no.:',
  'Pemanduan berbahaya': 'Dangerous driving',
  'Kelakuan pemandu': 'Driver behaviour',
  'Kenderaan tidak selamat': 'Unsafe vehicle',
  'Tambang': 'Fare',
  'Lewat / tidak hadir': 'Late / did not come',
  'Lain-lain': 'Other',
  'Data: penyumbang OpenStreetMap. Carian tidak disimpan bersama identiti anda (Akta 709).':
      'Data: OpenStreetMap contributors. Searches are not stored with your identity (Act 709).',
  // driver app
  'Aplikasi pemandu kenderaan perdagangan berlesen APAD': 'App for APAD-licensed commercial vehicle drivers',
  'Belum ada mata. Lengkapkan semakan harian dan memandu tanpa amaran untuk mengumpul mata.':
      'No points yet. Complete daily checks and drive without alerts to earn points.',
  'Belum dibuat atau tidak lulus': 'Not done or not passed',
  'Catatan kerosakan': 'Defect note',
  'Dengan menandatangani, saya mengesahkan semakan ini benar. Rekod disimpan dengan cap masa dan cincangan SHA-256.':
      'By signing I confirm this check is true. The record is kept with a timestamp and a SHA-256 hash.',
  'Hantar SOS': 'Send SOS',
  'Hantar SOS kecemasan?': 'Send emergency SOS?',
  'Hantar sekarang': 'Send now',
  'Hantar semakan': 'Submit check',
  'Hubungi 999.': 'Call 999.',
  'Item belum dijawab:': 'Items not answered:',
  'Kemudahan': 'Facilities',
  'Kemudahan berdekatan': 'Nearby facilities',
  'Kenderaan': 'Vehicle',
  'Kesihatan pemandu': 'Driver health',
  'Log keluar': 'Sign out',
  'Log masuk': 'Sign in',
  'Log masuk dengan akaun PMHS anda (nama pengguna = no. kad pengenalan).': 'Sign in with your PMHS account (username = IC number).',
  'Log masuk tidak berjaya. Cuba lagi.': 'Sign-in failed. Please try again.',
  'Lulus hari ini': 'Passed today',
  'Mata ganjaran': 'Reward points',
  'Mesej': 'Messages',
  'Mesej baharu daripada pengendali': 'New message from the operator',
  'Mesej tidak dihantar:': 'Message not sent:',
  'No. pendaftaran (kosongkan untuk kenderaan ditugaskan)': 'Registration no. (leave empty for your assigned vehicle)',
  'OK': 'OK',
  'PSV luput': 'PSV expires',
  'Padam': 'Clear',
  'Pengendali dan APAD akan dimaklumkan serta-merta bersama lokasi anda.':
      'Your operator and APAD will be alerted at once with your location.',
  'Rekod luar talian ditolak pelayan:': 'Offline record rejected by the server:',
  'Rosak': 'Defect',
  'SOS dihantar. Bantuan sedang dimaklumkan.': 'SOS sent. Help is being alerted.',
  'SOS gagal:': 'SOS failed:',
  'Sejarah 7 hari': 'Last 7 days',
  'Semakan': 'Checks',
  'Semakan dihantar: LULUS.': 'Check sent: PASSED.',
  'Semakan dihantar: TIDAK LULUS. Pengendali telah dimaklumkan.': 'Check sent: NOT PASSED. Your operator has been alerted.',
  'Semakan harian': 'Daily check',
  'Semakan kenderaan': 'Vehicle check',
  'Semakan kesihatan pemandu': 'Driver health check',
  'Semua': 'All',
  'Sila tandatangan dalam kotak.': 'Please sign in the box.',
  'Skor pemandu': 'Driver score',
  'Tandatangan pemandu': 'Driver signature',
  'Tiada kemudahan dalam radius ini.': 'No facilities within this radius.',
  'Tiada mesej lagi.': 'No messages yet.',
  'Tiada rangkaian. SOS akan dihantar sebaik sahaja ada isyarat. Hubungi 999 jika perlu.':
      'No network. SOS will be sent as soon as there is signal. Call 999 if needed.',
  'Tiada rangkaian. Semakan disimpan dan akan dihantar secara automatik.': 'No network. The check is saved and will be sent automatically.',
  'Tiada tugasan untuk hari ini.': 'No assignments today.',
  'Tugasan hari ini': 'Today\'s assignments',
  'Tulis mesej kepada pengendali': 'Write to your operator',
  'Utama': 'Home',
  'bulan ini': 'this month',
  'jumlah mata': 'total points',
  'mata ganjaran': 'reward points',
  'menunggu rangkaian': 'waiting for network',
  'rekod luar talian telah dihantar.': 'offline records sent.',
  'rekod luar talian terlalu lama dan dibuang.': 'offline records were too old and were dropped.',
  'rekod menunggu rangkaian. Akan dihantar secara automatik.': 'records waiting for network. They will be sent automatically.',
  'Benarkan akses lokasi untuk melihat kemudahan berdekatan.': 'Allow location access to see nearby facilities.',
  'Tiada': 'None',
  'SAH': 'Valid',
  'TAMAT_TEMPOH': 'Expired',
  'GANTUNG': 'Suspended',
  'RENDAH': 'Low risk',
  'SEDERHANA': 'Medium risk',
  'TINGGI': 'High risk',
  'DIJADUALKAN': 'Scheduled',
  'BERJALAN': 'Running',
  'SELESAI': 'Completed',
  'Notifikasi': 'Notifications',
  'belum dibaca': 'unread',
  'notifikasi baharu': 'new notifications',
  'Lihat': 'View',
  'Tandai semua dibaca': 'Mark all as read',
  'Tiada notifikasi.': 'No notifications.',
  'Tanya': 'Ask',
  'Tanya APAD tidak tersedia buat masa ini.': 'Tanya APAD is not available right now.',
  'Mulakan perbualan baharu': 'Start a new conversation',
  'Perbualan baharu': 'New conversation',
  'Taip soalan anda…': 'Type your question…',
  'Henti': 'Stop',
  'Dihentikan.': 'Stopped.',
  '(Tiada jawapan.)': '(No answer.)',
  'Permintaan gagal. Sila cuba lagi.': 'Request failed. Please try again.',
  'Sedang mencari jawapan…': 'Looking for an answer…',
  'Rujukan': 'Sources',
  'Terima kasih atas maklum balas anda.': 'Thank you for your feedback.',
  'Adakah jawapan ini membantu?': 'Was this answer helpful?',
  'Membantu': 'Helpful',
  'Tidak membantu': 'Not helpful',
};
