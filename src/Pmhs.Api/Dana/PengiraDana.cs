namespace Pmhs.Api.Dana;

/// <summary>One trip of the claim month as the calculator sees it.</summary>
public sealed record BarisDana(
    long PerjalananId, string Status, bool? TepatMasa, bool? Patuh, decimal KmRancang, decimal KmSebenar,
    int Penumpang, long KutipanTambangSen, bool DiterimaPertikaian);

/// <summary>
/// Contract terms (dana.kontrak) used for one calculation. AsasKm: RANCANG (BOP km), SEBENAR (telematics km) or TERENDAH
/// (lower of the two). Penalti*: contract-specific rates; null = the system parameter.
/// </summary>
public sealed record TermaKontrak(int KadarSenPerKm, int SasaranTepatMasaPeratus, int SasaranPatuhPeratus, bool TolakTambang, long? HadBulananSen,
    string AsasKm = AsasKmDana.Rancang, int? PenaltiTepatMasaBp = null, int? PenaltiPatuhBp = null, int? PenaltiKpiMaksPeratus = null,
    int? PenaltiTidakDijalankanSen = null)
{
    /// <summary>The penalty settings for this contract: its own rates where set, otherwise the system's.</summary>
    public TetapanPenalti Penalti(TetapanPenalti sistem) => new(
        PenaltiTepatMasaBp ?? sistem.TepatMasaBp, PenaltiPatuhBp ?? sistem.PatuhBp,
        PenaltiKpiMaksPeratus ?? sistem.KpiMaksPeratus, PenaltiTidakDijalankanSen ?? sistem.TidakDijalankanSen);
}

public static class AsasKmDana
{
    public const string Rancang = "RANCANG";
    public const string Sebenar = "SEBENAR";
    public const string Terendah = "TERENDAH";
    public static readonly string[] Semua = [Rancang, Sebenar, Terendah];
}

/// <summary>System-wide penalty settings (tadbir.parameter dana.*).</summary>
public sealed record TetapanPenalti(int TepatMasaBp, int PatuhBp, int KpiMaksPeratus, int TidakDijalankanSen);

public sealed record KeputusanBaris(long PerjalananId, bool Layak, string Sebab, decimal KmLayak);

public sealed record KeputusanDana
{
    public required IReadOnlyList<KeputusanBaris> Baris { get; init; }
    public int Dirancang { get; init; }
    public int Dijalankan { get; init; }
    public int TidakDijalankan { get; init; }
    public int Dibatalkan { get; init; }
    public int Layak { get; init; }
    public int TepatMasa { get; init; }
    public int Patuh { get; init; }
    public decimal? PeratusTepatMasa { get; init; }
    public decimal? PeratusPatuh { get; init; }
    public decimal KmLayak { get; init; }
    public decimal KmSebenar { get; init; }
    public long Penumpang { get; init; }
    public long KutipanTambangSen { get; init; }
    public long AmaunAsasSen { get; init; }
    public long PenaltiTepatMasaSen { get; init; }
    public long PenaltiPatuhSen { get; init; }
    public long PenaltiTidakDijalankanSen { get; init; }
    public long PotonganTambangSen { get; init; }
    public long PotonganHadSen { get; init; }
    public long AmaunLayakSen { get; init; }
}

/// <summary>
/// The ISBSF/SBST claim formula. Pure (no database) so it can be unit tested and shown to APAD line by line.
/// <para>GUESS, every rule below, for APAD/BPPP to confirm against the real agreements:</para>
/// <list type="number">
/// <item>A trip is paid when it finished and was compliant (enough stops served), or when APAD accepted a dispute on it.
///   It is paid on the contract's km basis: planned km (the BOP length, default, so detours do not earn more), the km
///   measured by telematics, or the lower of the two. A trip paid after an accepted dispute is paid on planned km.</item>
/// <item>A trip that was not run earns nothing and draws a fixed penalty. A trip cancelled with a reason earns nothing and
///   draws no penalty.</item>
/// <item>Punctuality and compliance are measured over trips that were due (finished + not run, cancelled excluded). For
///   each percentage point below the contract target, a share of the base amount is deducted; together the two KPI
///   penalties are capped at a share of the base.</item>
/// <item>Where the contract says so (SBST gross cost), the farebox the operator collected is netted off.</item>
/// <item>The result never goes below zero and is capped at the contract's monthly ceiling, if any.</item>
/// </list>
/// </summary>
public static class PengiraDana
{
    public const string SebabLayak = "LAYAK";
    public const string SebabTidakPatuh = "TIDAK_PATUH";
    public const string SebabTidakDijalankan = "TIDAK_DIJALANKAN";
    public const string SebabDibatalkan = "DIBATALKAN";
    public const string SebabBelumDinilai = "BELUM_DINILAI";
    public const string SebabPertikaian = "PERTIKAIAN_DITERIMA";

    /// <param name="penalti">System penalty settings; the contract's own rates win where it has them.</param>
    public static KeputusanDana Kira(IReadOnlyList<BarisDana> baris, TermaKontrak kontrak, TetapanPenalti penalti)
    {
        penalti = kontrak.Penalti(penalti);
        var hasil = new List<KeputusanBaris>(baris.Count);
        int dijalankan = 0, tidak = 0, batal = 0, layak = 0, tepat = 0, patuh = 0, wajib = 0, tidakDikenakan = 0;
        decimal kmLayak = 0, kmSebenar = 0;
        long penumpang = 0, kutipan = 0;

        foreach (var b in baris)
        {
            var dijalan = b.Status is "SELESAI" or "BERJALAN";
            if (dijalan) dijalankan++;
            if (b.Status == "TIDAK_DIJALANKAN") tidak++;
            if (b.Status == "DIBATALKAN") batal++;
            if (b.Status is "SELESAI" or "TIDAK_DIJALANKAN") wajib++;
            kmSebenar += b.KmSebenar;
            penumpang += b.Penumpang;
            kutipan += b.KutipanTambangSen;

            // An accepted dispute counts the trip as run, on time and compliant.
            var tepatBaris = b.DiterimaPertikaian || b.TepatMasa == true;
            var patuhBaris = b.DiterimaPertikaian || b.Patuh == true;
            if (b.Status is "SELESAI" or "TIDAK_DIJALANKAN")
            {
                if (tepatBaris) tepat++;
                if (patuhBaris) patuh++;
            }

            var (ok, sebab) = b switch
            {
                { DiterimaPertikaian: true } => (true, SebabPertikaian),
                { Status: "SELESAI", Patuh: true } => (true, SebabLayak),
                { Status: "SELESAI" } => (false, SebabTidakPatuh),
                { Status: "TIDAK_DIJALANKAN" } => (false, SebabTidakDijalankan),
                { Status: "DIBATALKAN" } => (false, SebabDibatalkan),
                _ => (false, SebabBelumDinilai),
            };
            if (b.Status == "TIDAK_DIJALANKAN" && !b.DiterimaPertikaian) tidakDikenakan++;
            var km = ok ? KmBayar(b, kontrak.AsasKm) : 0m;
            if (ok) layak++;
            kmLayak += km;
            hasil.Add(new KeputusanBaris(b.PerjalananId, ok, sebab, km));
        }

        decimal? pTepat = wajib == 0 ? null : Math.Round(100m * tepat / wajib, 1, MidpointRounding.AwayFromZero);
        decimal? pPatuh = wajib == 0 ? null : Math.Round(100m * patuh / wajib, 1, MidpointRounding.AwayFromZero);

        var asas = Sen(kmLayak * kontrak.KadarSenPerKm);
        var kurangTepat = pTepat is { } t ? Math.Max(0m, kontrak.SasaranTepatMasaPeratus - t) : 0m;
        var kurangPatuh = pPatuh is { } p ? Math.Max(0m, kontrak.SasaranPatuhPeratus - p) : 0m;
        var penTepat = Sen(asas * kurangTepat * penalti.TepatMasaBp / 10_000m);
        var penPatuh = Sen(asas * kurangPatuh * penalti.PatuhBp / 10_000m);
        var hadKpi = Sen(asas * penalti.KpiMaksPeratus / 100m);
        if (penTepat + penPatuh > hadKpi)
        {
            // Scale both down to the cap, keeping their proportion; any rounding sen goes to punctuality.
            var jumlah = penTepat + penPatuh;
            var baruPatuh = Sen((decimal)penPatuh * hadKpi / jumlah);
            penPatuh = baruPatuh;
            penTepat = hadKpi - baruPatuh;
        }
        var penTidak = (long)tidakDikenakan * penalti.TidakDijalankanSen;
        var tambang = kontrak.TolakTambang ? kutipan : 0;

        var bersih = Math.Max(0, asas - penTepat - penPatuh - penTidak - tambang);
        var potHad = kontrak.HadBulananSen is { } had && bersih > had ? bersih - had : 0;

        return new KeputusanDana
        {
            Baris = hasil,
            Dirancang = baris.Count,
            Dijalankan = dijalankan,
            TidakDijalankan = tidak,
            Dibatalkan = batal,
            Layak = layak,
            TepatMasa = tepat,
            Patuh = patuh,
            PeratusTepatMasa = pTepat,
            PeratusPatuh = pPatuh,
            KmLayak = kmLayak,
            KmSebenar = kmSebenar,
            Penumpang = penumpang,
            KutipanTambangSen = kutipan,
            AmaunAsasSen = asas,
            PenaltiTepatMasaSen = penTepat,
            PenaltiPatuhSen = penPatuh,
            PenaltiTidakDijalankanSen = penTidak,
            PotonganTambangSen = tambang,
            PotonganHadSen = potHad,
            AmaunLayakSen = bersih - potHad,
        };
    }

    private static long Sen(decimal nilai) => (long)Math.Round(nilai, 0, MidpointRounding.AwayFromZero);

    /// <summary>Km paid for an eligible trip. An accepted dispute has no trustworthy measured km, so it is paid on plan.</summary>
    public static decimal KmBayar(BarisDana b, string asasKm) => b.DiterimaPertikaian ? b.KmRancang : asasKm switch
    {
        AsasKmDana.Sebenar => b.KmSebenar,
        AsasKmDana.Terendah => Math.Min(b.KmRancang, b.KmSebenar),
        _ => b.KmRancang,
    };
}
