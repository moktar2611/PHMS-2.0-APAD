using System.Diagnostics.Metrics;

namespace Pmhs.Api.Sistem;

/// <summary>
/// PMHS's own metrics (System.Diagnostics.Metrics). OpenTelemetry exports them when OTEL_EXPORTER_OTLP_ENDPOINT is set
/// (see <see cref="Telemetri"/>); without it they cost next to nothing. Names follow OpenTelemetry conventions so the
/// Grafana dashboard and Prometheus alert rules in deploy/pemantauan can rely on them.
/// </summary>
public static class MetrikPmhs
{
    public const string NamaMeter = "Pmhs.Api";
    private static readonly Meter Meter = new(NamaMeter);

    private static readonly Counter<long> Kerja = Meter.CreateCounter<long>("pmhs.kerja.pusingan", "{round}",
        "Background job rounds, by job and outcome.");
    private static readonly Histogram<double> KerjaTempoh = Meter.CreateHistogram<double>("pmhs.kerja.tempoh", "s",
        "Duration of a background job round.");
    private static readonly Counter<long> Kedudukan = Meter.CreateCounter<long>("pmhs.telematik.kedudukan", "{fix}",
        "GPS fixes received, by channel and whether they were new or duplicates.");
    private static readonly Histogram<double> Kelewatan = Meter.CreateHistogram<double>("pmhs.telematik.kelewatan", "s",
        "Delay between a GPS fix's time and the time PMHS received it.");
    private static readonly Counter<long> Amaran = Meter.CreateCounter<long>("pmhs.telematik.amaran", "{alert}",
        "Alerts raised by the trigger engine.");
    private static readonly Counter<long> Emel = Meter.CreateCounter<long>("pmhs.notifikasi.emel", "{email}",
        "Notification emails, by outcome.");
    private static readonly Counter<long> PushDihantar = Meter.CreateCounter<long>("pmhs.notifikasi.push", "{message}",
        "Push notifications handed to FCM, by app (pemandu, awam) and outcome.");
    private static readonly Counter<long> Eksport = Meter.CreateCounter<long>("pmhs.eksport", "{export}",
        "Report exports, by format.");

    public static void KerjaSelesai(string kod, bool berjaya, double saat)
    {
        var tag = new KeyValuePair<string, object?>("kerja", kod);
        Kerja.Add(1, tag, new("keputusan", berjaya ? "berjaya" : "gagal"));
        KerjaTempoh.Record(saat, tag);
    }

    public static void KedudukanDiterima(string saluran, int baharu, int pendua)
    {
        if (baharu > 0) Kedudukan.Add(baharu, new("saluran", saluran), new("jenis", "baharu"));
        if (pendua > 0) Kedudukan.Add(pendua, new("saluran", saluran), new("jenis", "pendua"));
    }

    public static void KelewatanKedudukan(string saluran, double saat) => Kelewatan.Record(Math.Max(0, saat), new KeyValuePair<string, object?>("saluran", saluran));

    public static void AmaranDicipta(int bilangan)
    {
        if (bilangan > 0) Amaran.Add(bilangan);
    }

    public static void Push(string aplikasi, int berjaya, int gagal)
    {
        if (berjaya > 0) PushDihantar.Add(berjaya, new("aplikasi", aplikasi), new("keputusan", "berjaya"));
        if (gagal > 0) PushDihantar.Add(gagal, new("aplikasi", aplikasi), new("keputusan", "gagal"));
    }

    public static void EmelDihantar(bool berjaya) => Emel.Add(1, new KeyValuePair<string, object?>("keputusan", berjaya ? "berjaya" : "gagal"));

    public static void EksportDibuat(string format) => Eksport.Add(1, new KeyValuePair<string, object?>("format", format));
}
