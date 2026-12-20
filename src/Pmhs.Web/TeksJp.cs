using System.Globalization;

namespace Pmhs.Web;

/// <summary>
/// Bahasa Melayu / English for the public Journey Planner pages (proposal: "pilihan bahasa"). Bahasa Melayu is the source text;
/// the language travels in the query string (?bahasa=en) so the static pages need no cookie.
/// </summary>
public static class TeksJp
{
    private static readonly Dictionary<string, string> En = new(StringComparer.Ordinal)
    {
        ["Perancang Perjalanan"] = "Journey Planner",
        ["Rancang perjalanan anda dengan bas awam berlesen APAD, dengan masa ketibaan masa nyata."] =
            "Plan your trip on APAD-licensed public buses, with real-time arrival times.",
        ["Papan ketibaan hentian"] = "Stop departure board",
        ["Dari"] = "From",
        ["Ke"] = "To",
        ["Lokasi pelepasan"] = "Starting point",
        ["Destinasi"] = "Destination",
        ["Taip nama hentian, terminal atau tempat"] = "Type a stop, terminal or place",
        ["Lokasi semasa saya"] = "My current location",
        ["Bertolak pada"] = "Leave at",
        ["Tiba sebelum"] = "Arrive by",
        ["Masa"] = "Time",
        ["Mod pengangkutan"] = "Transport modes",
        ["Keutamaan"] = "Preference",
        ["Laluan terpantas"] = "Fastest",
        ["Kurang pertukaran"] = "Fewest transfers",
        ["Kurang berjalan kaki"] = "Least walking",
        ["Cari perjalanan"] = "Search",
        ["Cadangan perjalanan"] = "Suggested journeys",
        ["Tiada perjalanan bas ditemui untuk carian ini. Cuba masa lain atau lokasi berdekatan hentian."] =
            "No bus journey found. Try another time or a place nearer a stop.",
        ["minit"] = "min",
        ["Terus"] = "Direct",
        ["pertukaran"] = "transfer(s)",
        ["jalan kaki"] = "walk",
        ["Jalan kaki"] = "Walk",
        ["ke"] = "to",
        ["hentian"] = "stops",
        ["Lewat"] = "Late",
        ["Tepat masa"] = "On time",
        ["Langsung"] = "Live",
        ["Dijadualkan"] = "Scheduled",
        ["Garis masa"] = "Timeline",
        ["Anggaran teksi"] = "Taxi estimate",
        ["Anggaran tambang meter mengikut tarif teksi APAD, tanpa tol dan caj tambahan."] =
            "Metered fare estimate on APAD taxi tariffs, excluding tolls and extra charges.",
        ["Notis perjalanan"] = "Travel notices",
        ["Pilih"] = "Select",
        ["Dipilih"] = "Selected",
        ["Status suapan GTFS-RT"] = "GTFS-RT feed status",
        ["perjalanan sedang berjalan"] = "trips running",
        ["bas dengan kedudukan langsung"] = "buses with live position",
        ["Kedudukan terkini"] = "Latest position",
        ["Hentian"] = "Stop",
        ["Cari hentian"] = "Find a stop",
        ["Hentian berdekatan"] = "Nearby stops",
        ["Laluan"] = "Route",
        ["Jadual"] = "Scheduled",
        ["Jangkaan"] = "Expected",
        ["Bas"] = "Bus",
        ["Tiada bas dijadualkan dalam tempoh terdekat."] = "No buses due soon.",
        ["Kebolehcapaian OKU tersedia"] = "Wheelchair accessible",
        ["Dikemas kini"] = "Updated",
        ["Teks"] = "Text",
        ["Kontras tinggi"] = "High contrast",
        ["Perjalanan"] = "Trip",
        ["Sebenar"] = "Actual",
        ["Perjalanan tidak dijumpai atau sudah tamat."] = "Trip not found or already finished.",
        ["Kembali"] = "Back",
        ["Data peta © penyumbang OpenStreetMap. Mematuhi Akta Perlindungan Data Peribadi 2010 (Akta 709): carian tidak disimpan bersama identiti anda."] =
            "Map data © OpenStreetMap contributors. Searches are not stored with your identity (Personal Data Protection Act 2010).",
        ["Pilih lokasi daripada senarai cadangan supaya koordinatnya diketahui."] = "Pick a place from the suggestions so its position is known.",
        ["Hentian tidak dijumpai."] = "Stop not found.",
        ["Bas berhenti-henti"] = "Stage bus",
        ["Bas ekspres"] = "Express bus",
        ["Teksi"] = "Taxi",
        ["Rancang perjalanan anda dengan bas, MRT, LRT, Monorel, ERL, KTM, feri, teksi dan e-hailing dalam satu carian."] =
            "Plan your trip by bus, MRT, LRT, Monorail, ERL, KTM, ferry, taxi and e-hailing in one search.",
        ["Ke dan dari stesen"] = "To and from the station",
        ["E-hailing"] = "E-hailing",
        ["Tiada perjalanan ditemui untuk carian ini. Cuba masa lain, mod lain, atau pilih teksi / e-hailing ke stesen."] =
            "No journey found. Try another time or mode, or take a taxi / e-hailing to the station.",
        ["Anggaran teksi dan e-hailing"] = "Taxi and e-hailing estimates",
        ["Anggaran tambang meter teksi mengikut tarif APAD; anggaran e-hailing hanya panduan kerana platform menetapkan tambang sendiri. Tanpa tol dan caj tambahan."] =
            "Taxi fares are metered estimates on APAD tariffs; e-hailing fares are a guide only as platforms set their own prices. Excluding tolls and extra charges.",
        ["Tempah"] = "Book",
        ["tiba"] = "arrive",
        ["menunggu"] = "waiting",
        ["anggaran"] = "estimate",
        ["Jadual sahaja"] = "Timetable only",
        ["arah"] = "towards",
        ["oleh"] = "by",
        ["Sumber jadual"] = "Timetable sources",
        ["tambang kereta"] = "car fare",
        ["Stesen"] = "Station",
        ["Platform"] = "Platform",
        ["Tiada perkhidmatan dijadualkan dalam tempoh terdekat."] = "No services due soon.",
        ["Bas bandar (Rapid dan lain-lain)"] = "City bus (Rapid and others)",
        ["Monorel"] = "Monorail",
        ["KTM antarabandar"] = "KTM intercity",
        ["Feri"] = "Ferry",
        ["ERL (KLIA Ekspres / KLIA Transit)"] = "ERL (KLIA Ekspres / KLIA Transit)",
    };

    public static bool Inggeris(string? bahasa) => string.Equals(bahasa, "en", StringComparison.OrdinalIgnoreCase);

    public static string T(string? bahasa, string bm) => Inggeris(bahasa) && En.TryGetValue(bm, out var en) ? en : bm;

    public static string Jam(DateTimeOffset t) => t.ToOffset(TimeSpan.FromHours(8)).ToString("HH:mm", CultureInfo.InvariantCulture);

    /// <summary>Icon for a mode group (BAS, REL, FERI, TEKSI, EHAILING) or a leg type (JALAN).</summary>
    public static string Ikon(string? kumpulan) => kumpulan switch
    {
        "REL" => "🚆",
        "FERI" => "⛴",
        "TEKSI" => "🚕",
        "EHAILING" => "🚗",
        "JALAN" => "🚶",
        "LAIN" => "🚐",
        _ => "🚌",
    };

    /// <summary>Black or white text for a #RRGGBB background, whichever reads better (WCAG relative luminance).</summary>
    public static string TeksAtas(string? warna)
    {
        if (warna is not { Length: 7 } || warna[0] != '#' || !int.TryParse(warna[1..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v))
            return "#fff";
        static double L(int c) { var s = c / 255d; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        var l = 0.2126 * L((v >> 16) & 255) + 0.7152 * L((v >> 8) & 255) + 0.0722 * L(v & 255);
        return l > 0.4 ? "#000" : "#fff";
    }

    public static string Jarak(int m) => m >= 1000 ? string.Create(CultureInfo.InvariantCulture, $"{m / 1000d:0.0} km") : $"{m} m";
}
