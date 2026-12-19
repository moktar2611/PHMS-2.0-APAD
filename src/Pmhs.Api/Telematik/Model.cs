namespace Pmhs.Api.Telematik;

/// <summary>One GPS fix pushed by a provider (REST or MQTT). Field codes refer to the draft data dictionary.</summary>
public sealed record KedudukanMasuk(
    DateTimeOffset Masa,              // A03
    string NoPendaftaran,
    string SyarikatId,
    double Latitud,                   // A01
    double Longitud,                  // A02
    float? KelajuanKmj,               // A04
    float? ArahDarjah,                // A05
    string? StatusEnjin = null,       // A06 ON / OFF / IDLE
    float? OdometerKm = null,         // A07
    string? PemanduRujukan = null);   // driver id on the device (card/RFID), mapped to a driver in SF-PDP later

public sealed record KedudukanTerkini(
    string NoPendaftaran,
    string SyarikatId,
    DateTimeOffset Masa,
    double Latitud,
    double Longitud,
    float? KelajuanKmj);

/// <summary>
/// A driving event detected by the provider's device. Jenis uses the provider event codes of the OpenAPI draft
/// (OVERSPEED, HARSH_ACCEL, HARSH_BRAKE, HARSH_TURN, SOS, COLLISION, DEVICE_TAMPER, POWER_CUT, GPS_LOST,
/// IGNITION_ON, IGNITION_OFF). RujukanPeristiwa is the provider's eventId and makes re-sends harmless.
/// </summary>
public sealed record PeristiwaMasuk(
    string RujukanPeristiwa,
    string NoPendaftaran,
    string SyarikatId,
    string Jenis,
    DateTimeOffset Masa,
    double Latitud,
    double Longitud,
    float? KelajuanKmj = null,
    float? HadLajuKmj = null,
    float? DayaG = null,
    int? TempohSaat = null,
    bool AdaRakaman = false);

/// <summary>Second-by-second device data around an impact (accident reconstruction, field E07).</summary>
public sealed record SampelMasuk(
    DateTimeOffset Masa,
    double Latitud,
    double Longitud,
    float? KelajuanKmj = null,
    float? ArahDarjah = null,
    float? PecutanX = null,
    float? PecutanY = null,
    float? PecutanZ = null,
    bool? Brek = null);

public sealed record RakamanMasuk(
    string RujukanPeristiwa,
    string NoPendaftaran,
    string SyarikatId,
    DateTimeOffset MasaHentaman,
    SampelMasuk[] Sampel);

public sealed record RakamanManualMasuk(string NoPendaftaran, DateTimeOffset MasaHentaman, string? Catatan);

/// <summary>Alert codes stored in telematik.amaran.jenis.</summary>
public static class JenisAmaran
{
    public const string LajuBerlebihan = "LAJU_BERLEBIHAN";
    public const string BrekKasar = "BREK_KASAR";
    public const string PecutanKasar = "PECUTAN_KASAR";
    public const string BelokanKasar = "BELOKAN_KASAR";
    public const string HentamanDisyaki = "HENTAMAN_DISYAKI";
    public const string Hentaman = "HENTAMAN";
    public const string Sos = "SOS";
    public const string MasukZonLarangan = "MASUK_ZON_LARANGAN";
    public const string KeluarZonPermit = "KELUAR_ZON_PERMIT";
    public const string Keletihan = "KELETIHAN";
    public const string GangguanPeranti = "GANGGUAN_PERANTI";
}

public static class JenisZon
{
    public const string Larangan = "LARANGAN";
    public const string Permit = "PERMIT";
    public const string Pemantauan = "PEMANTAUAN";

    public static readonly IReadOnlySet<string> Semua = new HashSet<string>(StringComparer.Ordinal) { Larangan, Permit, Pemantauan };
}
