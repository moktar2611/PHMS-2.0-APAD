using System.Globalization;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Dapper;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Bas;
using Pmhs.Api.PapanPemuka;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Dana;

public sealed record Kontrak
{
    public int Id { get; init; }
    public string NoKontrak { get; init; } = "";
    public string SyarikatId { get; init; } = "";
    public string? NamaSyarikat { get; init; }
    public string Skim { get; init; } = "";
    public int KadarSenPerKm { get; init; }
    public int SasaranTepatMasaPeratus { get; init; }
    public int SasaranPatuhPeratus { get; init; }
    public bool TolakTambang { get; init; }
    public long? HadBulananSen { get; init; }
    public DateOnly SahDari { get; init; }
    public DateOnly? SahHingga { get; init; }
    public bool Aktif { get; init; }
    public int[] LaluanId { get; init; } = [];
    public string[] KodLaluan { get; init; } = [];
    public string AsasKm { get; init; } = AsasKmDana.Rancang;
    public int? PenaltiTepatMasaBp { get; init; }
    public int? PenaltiPatuhBp { get; init; }
    public int? PenaltiKpiMaksPeratus { get; init; }
    public int? PenaltiTidakDijalankanSen { get; init; }

    public TermaKontrak Terma() => new(KadarSenPerKm, SasaranTepatMasaPeratus, SasaranPatuhPeratus, TolakTambang, HadBulananSen,
        AsasKm, PenaltiTepatMasaBp, PenaltiPatuhBp, PenaltiKpiMaksPeratus, PenaltiTidakDijalankanSen);
}

/// <summary>
/// KodLaluan: route codes of the operator in SyarikatId. Null targets and TolakTambang take the system defaults
/// (parameters dana.sasaran_*_lalai, dana.tolak_tambang_sbst / _isbsf). Null penalty rates follow the system parameters.
/// </summary>
public sealed record KontrakMasuk(string NoKontrak, string SyarikatId, string Skim, int KadarSenPerKm, string[] KodLaluan, DateOnly SahDari,
    DateOnly? SahHingga = null, int? SasaranTepatMasaPeratus = null, int? SasaranPatuhPeratus = null, bool? TolakTambang = null,
    long? HadBulananSen = null, bool Aktif = true, string? AsasKm = null, int? PenaltiTepatMasaBp = null, int? PenaltiPatuhBp = null,
    int? PenaltiKpiMaksPeratus = null, int? PenaltiTidakDijalankanSen = null);

public sealed record TuntutanRingkas
{
    public long Id { get; init; }
    public string NoTuntutan { get; init; } = "";
    public int KontrakId { get; init; }
    public string NoKontrak { get; init; } = "";
    public string SyarikatId { get; init; } = "";
    public string? NamaSyarikat { get; init; }
    public string Skim { get; init; } = "";
    public DateOnly Bulan { get; init; }
    public string Status { get; init; } = "";
    public int PerjalananDirancang { get; init; }
    public int PerjalananLayak { get; init; }
    public decimal? PeratusTepatMasa { get; init; }
    public decimal? PeratusPatuh { get; init; }
    public decimal KmLayak { get; init; }
    public long AmaunAsasSen { get; init; }
    public long AmaunLayakSen { get; init; }
    public int PertikaianTerbuka { get; init; }
    public DateTimeOffset? DikiraPada { get; init; }
    public DateTimeOffset DikemasKiniPada { get; init; }
}

public sealed record Tuntutan
{
    public long Id { get; init; }
    public string NoTuntutan { get; init; } = "";
    public int KontrakId { get; init; }
    public string NoKontrak { get; init; } = "";
    public string SyarikatId { get; init; } = "";
    public string? NamaSyarikat { get; init; }
    public string Skim { get; init; } = "";
    public DateOnly Bulan { get; init; }
    public string Status { get; init; } = "";
    public int KadarSenPerKm { get; init; }
    public int PerjalananDirancang { get; init; }
    public int PerjalananDijalankan { get; init; }
    public int PerjalananTidakDijalankan { get; init; }
    public int PerjalananDibatalkan { get; init; }
    public int PerjalananLayak { get; init; }
    public int PerjalananTepatMasa { get; init; }
    public int PerjalananPatuh { get; init; }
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
    public string Parameter { get; init; } = "{}";
    public DateTimeOffset? DikiraPada { get; init; }
    public string? Catatan { get; init; }
    public string? DihantarOleh { get; init; }
    public DateTimeOffset? DihantarPada { get; init; }
    public string? DisahkanOleh { get; init; }
    public DateTimeOffset? DisahkanPada { get; init; }
    public string? DiluluskanOleh { get; init; }
    public DateTimeOffset? DiluluskanPada { get; init; }
    public string? RujukanBayaran { get; init; }
    public DateTimeOffset? DibayarPada { get; init; }
    public string DiciptaOleh { get; init; } = "";
    public DateTimeOffset DiciptaPada { get; init; }
}

public sealed record BarisTuntutan
{
    public long PerjalananId { get; init; }
    public DateOnly Tarikh { get; init; }
    public int LaluanId { get; init; }
    public string KodLaluan { get; init; } = "";
    public DateTimeOffset RancangBertolak { get; init; }
    public string Status { get; init; } = "";
    public bool? TepatMasa { get; init; }
    public bool? Patuh { get; init; }
    public decimal KmRancang { get; init; }
    public decimal KmSebenar { get; init; }
    public int Penumpang { get; init; }
    public long KutipanTambangSen { get; init; }
    public bool DiterimaPertikaian { get; init; }
    public bool Layak { get; init; }
    public string Sebab { get; init; } = "";
    public decimal KmLayak { get; init; }
}

public sealed record RingkasanLaluanTuntutan
{
    public int LaluanId { get; init; }
    public string KodLaluan { get; init; } = "";
    public int Dirancang { get; init; }
    public int Layak { get; init; }
    public int TidakDijalankan { get; init; }
    public decimal KmLayak { get; init; }
    public long KutipanTambangSen { get; init; }
}

public sealed record Pertikaian
{
    public long Id { get; init; }
    public long TuntutanId { get; init; }
    public long? PerjalananId { get; init; }
    public string Sebab { get; init; } = "";
    public string Status { get; init; } = "";
    public string? Keputusan { get; init; }
    public string DibukaOleh { get; init; } = "";
    public DateTimeOffset DibukaPada { get; init; }
    public string? DiputuskanOleh { get; init; }
    public DateTimeOffset? DiputuskanPada { get; init; }
}

public sealed record LogStatusTuntutan
{
    public DateTimeOffset Masa { get; init; }
    public string? Daripada { get; init; }
    public string Kepada { get; init; } = "";
    public string Oleh { get; init; } = "";
    public string? Catatan { get; init; }
}

public sealed record TuntutanButiran(Tuntutan Tuntutan, IReadOnlyList<RingkasanLaluanTuntutan> Laluan, IReadOnlyList<BarisTuntutan> Baris,
    IReadOnlyList<Pertikaian> Pertikaian, IReadOnlyList<LogStatusTuntutan> Log);

/// <summary>Bulan "yyyy-MM".</summary>
public sealed record JanaTuntutanMasuk(int KontrakId, string Bulan);

public sealed record CatatanMasuk(string? Catatan);

public sealed record BayarMasuk(string Rujukan);

public sealed record PertikaianMasuk(long? PerjalananId, string Sebab);

public sealed record PutusPertikaianMasuk(bool Terima, string Keputusan);

public sealed record LaporanDanaBaris
{
    public DateOnly Bulan { get; init; }
    public string Skim { get; init; } = "";
    public int Tuntutan { get; init; }
    public int Dibayar { get; init; }
    public decimal KmLayak { get; init; }
    public long AmaunAsasSen { get; init; }
    public long PenaltiSen { get; init; }
    public long PotonganTambangSen { get; init; }
    public long AmaunLayakSen { get; init; }
    public long AmaunDiluluskanSen { get; init; }
    public long Penumpang { get; init; }
    public long KutipanTambangSen { get; init; }
}

/// <summary>
/// Pengiraan Dana ISBSF/SBST (SF-DANA): contracts, monthly claims computed from evaluated bus trips, disputes, and the
/// verify / approve / pay workflow; plus the fund report (SF-REP). Operators see and act on their own company only.
/// GUESS: who verifies and approves (BPPP officers, approval by a different person than the verifier), and that only
/// a finished month whose trips are all evaluated can be claimed. APAD to confirm.
/// </summary>
public static partial class DanaEndpoints
{
    public static IEndpointRouteBuilder MapDana(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/dana").WithTags("Pengiraan Dana");
        var baca = g.MapGroup("").RequireAuthorization(Polisi.PemantauanTelematik);
        baca.MapGet("/kontrak", SenaraiKontrak);
        baca.MapGet("/tuntutan", SenaraiTuntutan);
        baca.MapGet("/tuntutan/{id:long}", ButiranTuntutan);
        baca.MapGet("/tuntutan/{id:long}/csv", CsvTuntutan);
        baca.MapGet("/laporan", Laporan);

        var urus = g.MapGroup("").RequireAuthorization(Polisi.UrusDana);
        urus.MapPost("/kontrak", CiptaKontrak);
        urus.MapPut("/kontrak/{id:int}", KemasKiniKontrak);
        urus.MapPost("/tuntutan/{id:long}/sahkan", Sahkan);
        urus.MapPost("/tuntutan/{id:long}/luluskan", Luluskan);
        urus.MapPost("/tuntutan/{id:long}/kembalikan", Kembalikan);
        urus.MapPost("/tuntutan/{id:long}/bayar", Bayar);
        urus.MapPost("/pertikaian/{id:long}/putus", PutusPertikaian);

        var tuntut = g.MapGroup("").RequireAuthorization(Polisi.TuntutanDana);
        tuntut.MapPost("/tuntutan", Jana);
        tuntut.MapPost("/tuntutan/{id:long}/kira", KiraSemula);
        tuntut.MapPost("/tuntutan/{id:long}/hantar", Hantar);
        tuntut.MapPost("/tuntutan/{id:long}/pertikaian", BukaPertikaian);
        return app;
    }

    public const string Draf = "DRAF";
    public const string Dihantar = "DIHANTAR";
    public const string Disahkan = "DISAHKAN";
    public const string Diluluskan = "DILULUSKAN";
    public const string Dibayar = "DIBAYAR";
    public const string Dikembalikan = "DIKEMBALIKAN";

    private static readonly string[] BolehDiubahOperator = [Draf, Dikembalikan];

    private static IResult Ralat(string medan, string mesej) => BasEndpoints.Ralat(medan, mesej);

    private static string Inv(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);

    /// <summary>APAD fund officers act on any company; an operator only on its own.</summary>
    private static bool BolehUrus(ClaimsPrincipal user, string syarikat) =>
        user.IsInRole(Peranan.PentadbirSistem) || user.IsInRole(Peranan.PegawaiBppp) || user.SyarikatId() == syarikat;

    // ------------------------------------------------------------------ kontrak

    private const string PilihKontrak = """
        SELECT k.id AS Id, k.no_kontrak AS NoKontrak, k.syarikat_id AS SyarikatId, s.nama AS NamaSyarikat, k.skim AS Skim,
               k.kadar_sen_per_km AS KadarSenPerKm, k.sasaran_tepat_masa_peratus::int AS SasaranTepatMasaPeratus,
               k.sasaran_patuh_peratus::int AS SasaranPatuhPeratus, k.tolak_tambang AS TolakTambang, k.had_bulanan_sen AS HadBulananSen,
               k.sah_dari AS SahDari, k.sah_hingga AS SahHingga, k.aktif AS Aktif, k.asas_km AS AsasKm,
               k.penalti_tepat_masa_bp AS PenaltiTepatMasaBp, k.penalti_patuh_bp AS PenaltiPatuhBp,
               k.penalti_kpi_maks_peratus AS PenaltiKpiMaksPeratus, k.penalti_tidak_dijalankan_sen AS PenaltiTidakDijalankanSen,
               COALESCE((SELECT array_agg(l.id ORDER BY l.kod) FROM dana.kontrak_laluan kl JOIN bas.laluan l ON l.id = kl.laluan_id WHERE kl.kontrak_id = k.id), '{}') AS LaluanId,
               COALESCE((SELECT array_agg(l.kod ORDER BY l.kod) FROM dana.kontrak_laluan kl JOIN bas.laluan l ON l.id = kl.laluan_id WHERE kl.kontrak_id = k.id), '{}') AS KodLaluan
        FROM dana.kontrak k JOIN teras.syarikat s ON s.id = k.syarikat_id
        """;

    private static async Task<IResult> SenaraiKontrak(string? syarikat, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, syarikat, out var skop)) return TypedResults.Forbid();
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<Kontrak>(new CommandDefinition(
            PilihKontrak + " WHERE (@Skop::text IS NULL OR k.syarikat_id = @Skop) ORDER BY k.syarikat_id, k.no_kontrak", new { Skop = skop }, cancellationToken: ct)));
    }

    private static Dictionary<string, string[]> SahkanKontrak(KontrakMasuk k)
    {
        var r = new Dictionary<string, string[]>();
        if (!NoKontrakSah().IsMatch(k.NoKontrak?.Trim() ?? "")) r["noKontrak"] = ["No. kontrak mesti 2 hingga 64 aksara (huruf, nombor, / _ . -)."];
        if (k.Skim is not ("SBST" or "ISBSF")) r["skim"] = ["Skim mesti SBST atau ISBSF."];
        if (k.KadarSenPerKm is < 1 or > 100_000) r["kadarSenPerKm"] = ["Kadar mesti antara 1 sen dan RM1,000 sekilometer."];
        if (k.SasaranTepatMasaPeratus is < 0 or > 100) r["sasaranTepatMasaPeratus"] = ["Sasaran ketepatan masa mesti 0 hingga 100%."];
        if (k.SasaranPatuhPeratus is < 0 or > 100) r["sasaranPatuhPeratus"] = ["Sasaran pematuhan mesti 0 hingga 100%."];
        if (k.AsasKm is not null && !AsasKmDana.Semua.Contains(k.AsasKm)) r["asasKm"] = ["Asas km mesti RANCANG, SEBENAR atau TERENDAH."];
        if (k.PenaltiTepatMasaBp is < 0 or > 1000) r["penaltiTepatMasaBp"] = ["Penalti ketepatan masa mesti 0 hingga 1,000 bp semata."];
        if (k.PenaltiPatuhBp is < 0 or > 1000) r["penaltiPatuhBp"] = ["Penalti pematuhan mesti 0 hingga 1,000 bp semata."];
        if (k.PenaltiKpiMaksPeratus is < 0 or > 100) r["penaltiKpiMaksPeratus"] = ["Had penalti KPI mesti 0 hingga 100%."];
        if (k.PenaltiTidakDijalankanSen is < 0 or > 1_000_000) r["penaltiTidakDijalankanSen"] = ["Penalti perjalanan tidak dijalankan mesti RM0 hingga RM10,000."];
        if (k.HadBulananSen is <= 0) r["hadBulananSen"] = ["Had bulanan mesti lebih daripada sifar atau dibiarkan kosong."];
        if (k.SahHingga is { } h && h < k.SahDari) r["sahHingga"] = ["Tarikh tamat mesti selepas tarikh mula."];
        if (k.KodLaluan is not { Length: > 0 }) r["kodLaluan"] = ["Pilih sekurang-kurangnya satu laluan."];
        return r;
    }

    /// <summary>Resolves route codes for the company and checks no route is in another active contract with an overlapping period.</summary>
    private static async Task<(int[]? Id, IResult? Ralat)> LaluanKontrakAsync(NpgsqlConnection conn, NpgsqlTransaction tx, KontrakMasuk k, string syarikat,
        int? kecualiKontrak, CancellationToken ct)
    {
        var kod = k.KodLaluan.Select(x => x.Trim()).Where(x => x.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        var laluan = (await conn.QueryAsync<(int Id, string Kod)>(new CommandDefinition(
            "SELECT id, kod FROM bas.laluan WHERE syarikat_id = @syarikat AND kod = ANY(@kod)", new { syarikat, kod }, tx, cancellationToken: ct))).ToList();
        var hilang = kod.Except(laluan.Select(l => l.Kod), StringComparer.Ordinal).ToList();
        if (hilang.Count > 0) return (null, Ralat("kodLaluan", $"Laluan tidak dijumpai bagi syarikat {syarikat}: {string.Join(", ", hilang)}."));
        var id = laluan.Select(l => l.Id).ToArray();
        if (k.Aktif)
        {
            var bertindih = (await conn.QueryAsync<string>(new CommandDefinition("""
                SELECT DISTINCT l.kod || ' (' || c.no_kontrak || ')'
                FROM dana.kontrak_laluan kl JOIN dana.kontrak c ON c.id = kl.kontrak_id JOIN bas.laluan l ON l.id = kl.laluan_id
                WHERE kl.laluan_id = ANY(@id) AND c.aktif AND c.id <> COALESCE(@kecuali, 0)
                  AND daterange(c.sah_dari, c.sah_hingga, '[]') && daterange(@Dari, @Hingga, '[]')
                """, new { id, kecuali = kecualiKontrak, Dari = k.SahDari, Hingga = k.SahHingga }, tx, cancellationToken: ct))).ToList();
            if (bertindih.Count > 0) return (null, Ralat("kodLaluan", $"Laluan sudah dalam kontrak aktif lain bagi tempoh bertindih: {string.Join(", ", bertindih)}."));
        }
        return (id, null);
    }

    private static async Task<IResult> CiptaKontrak(KontrakMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var ralat = SahkanKontrak(masuk);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        var syarikat = RujukanEndpoints.NormalkanIdSyarikat(masuk.SyarikatId);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var (laluan, salah) = await LaluanKontrakAsync(conn, tx, masuk, syarikat, null, ct);
        if (salah is not null) return salah;
        int id;
        try
        {
            id = await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
                INSERT INTO dana.kontrak (no_kontrak, syarikat_id, skim, kadar_sen_per_km, sasaran_tepat_masa_peratus, sasaran_patuh_peratus,
                                          tolak_tambang, had_bulanan_sen, sah_dari, sah_hingga, aktif, dicipta_oleh, asas_km,
                                          penalti_tepat_masa_bp, penalti_patuh_bp, penalti_kpi_maks_peratus, penalti_tidak_dijalankan_sen)
                VALUES (@No, @Syarikat, @Skim, @Kadar, @Tepat, @Patuh, @Tolak, @Had, @Dari, @Hingga, @Aktif, @Oleh, @AsasKm,
                        @PTepat, @PPatuh, @PKpi, @PTidak) RETURNING id
                """, Param(masuk, syarikat, JejakAudit.Pelaku(user), await ParameterSistem.BacaAsync(conn, ct, tx)), tx, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Ralat("noKontrak", $"No. kontrak {masuk.NoKontrak.Trim()} sudah wujud.");
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            return Ralat("syarikatId", $"Syarikat {syarikat} tidak wujud.");
        }
        await conn.ExecuteAsync(new CommandDefinition(
            "INSERT INTO dana.kontrak_laluan (kontrak_id, laluan_id) SELECT @id, unnest(@laluan)", new { id, laluan }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAuditDana.KontrakDicipta, masuk.NoKontrak.Trim(), masuk, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/dana/kontrak/{id}", new { id });
    }

    private static async Task<IResult> KemasKiniKontrak(int id, KontrakMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var ralat = SahkanKontrak(masuk);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var sebelum = await conn.QuerySingleOrDefaultAsync<Kontrak>(new CommandDefinition(PilihKontrak + " WHERE k.id = @id FOR UPDATE OF k", new { id }, tx, cancellationToken: ct));
        if (sebelum is null) return TypedResults.NotFound();
        // The company of a contract never changes: its claims belong to that company.
        var (laluan, salah) = await LaluanKontrakAsync(conn, tx, masuk, sebelum.SyarikatId, id, ct);
        if (salah is not null) return salah;
        try
        {
            await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE dana.kontrak SET no_kontrak = @No, skim = @Skim, kadar_sen_per_km = @Kadar, sasaran_tepat_masa_peratus = @Tepat,
                       sasaran_patuh_peratus = @Patuh, tolak_tambang = @Tolak, had_bulanan_sen = @Had, sah_dari = @Dari, sah_hingga = @Hingga,
                       aktif = @Aktif, asas_km = @AsasKm, penalti_tepat_masa_bp = @PTepat, penalti_patuh_bp = @PPatuh,
                       penalti_kpi_maks_peratus = @PKpi, penalti_tidak_dijalankan_sen = @PTidak, dikemas_kini_pada = now()
                WHERE id = @Id
                """, new DynamicParameters(Param(masuk, sebelum.SyarikatId, "", await ParameterSistem.BacaAsync(conn, ct, tx))).Tambah("Id", id),
                tx, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Ralat("noKontrak", $"No. kontrak {masuk.NoKontrak.Trim()} sudah wujud.");
        }
        await conn.ExecuteAsync(new CommandDefinition("""
            DELETE FROM dana.kontrak_laluan WHERE kontrak_id = @id AND laluan_id <> ALL(@laluan);
            INSERT INTO dana.kontrak_laluan (kontrak_id, laluan_id) SELECT @id, unnest(@laluan) ON CONFLICT DO NOTHING;
            """, new { id, laluan }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAuditDana.KontrakDikemasKini, sebelum.NoKontrak, new { sebelum, selepas = masuk }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    private static object Param(KontrakMasuk k, string syarikat, string oleh, IReadOnlyDictionary<string, int> p) => new
    {
        No = k.NoKontrak.Trim(),
        Syarikat = syarikat,
        k.Skim,
        Kadar = k.KadarSenPerKm,
        Tepat = (short)(k.SasaranTepatMasaPeratus ?? p.GetValueOrDefault(KunciParameterDana.SasaranTepatMasaLalai, 90)),
        Patuh = (short)(k.SasaranPatuhPeratus ?? p.GetValueOrDefault(KunciParameterDana.SasaranPatuhLalai, 95)),
        // GUESS (defaults are parameters): SBST is gross cost, fares are netted off; ISBSF lets the operator keep fares.
        Tolak = k.TolakTambang ?? (k.Skim == "SBST"
            ? p.GetValueOrDefault(KunciParameterDana.TolakTambangSbst, 1) == 1
            : p.GetValueOrDefault(KunciParameterDana.TolakTambangIsbsf, 0) == 1),
        Had = k.HadBulananSen,
        Dari = k.SahDari,
        Hingga = k.SahHingga,
        k.Aktif,
        Oleh = oleh,
        AsasKm = k.AsasKm ?? AsasKmDana.Rancang,
        PTepat = k.PenaltiTepatMasaBp,
        PPatuh = k.PenaltiPatuhBp,
        PKpi = k.PenaltiKpiMaksPeratus,
        PTidak = k.PenaltiTidakDijalankanSen,
    };

    // ------------------------------------------------------------------ tuntutan: list, detail, CSV

    private const string PilihRingkas = """
        SELECT t.id AS Id, t.no_tuntutan AS NoTuntutan, t.kontrak_id AS KontrakId, k.no_kontrak AS NoKontrak, t.syarikat_id AS SyarikatId,
               s.nama AS NamaSyarikat, t.skim AS Skim, t.bulan AS Bulan, t.status AS Status, t.perjalanan_dirancang AS PerjalananDirancang,
               t.perjalanan_layak AS PerjalananLayak, t.peratus_tepat_masa AS PeratusTepatMasa, t.peratus_patuh AS PeratusPatuh,
               t.km_layak AS KmLayak, t.amaun_asas_sen AS AmaunAsasSen, t.amaun_layak_sen AS AmaunLayakSen,
               (SELECT count(*)::int FROM dana.pertikaian p WHERE p.tuntutan_id = t.id AND p.status = 'TERBUKA') AS PertikaianTerbuka,
               t.dikira_pada AS DikiraPada, t.dikemas_kini_pada AS DikemasKiniPada
        FROM dana.tuntutan t JOIN dana.kontrak k ON k.id = t.kontrak_id JOIN teras.syarikat s ON s.id = t.syarikat_id
        """;

    private static async Task<IResult> SenaraiTuntutan(string? syarikat, string? status, int? tahun, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, syarikat, out var skop)) return TypedResults.Forbid();
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<TuntutanRingkas>(new CommandDefinition(PilihRingkas + """
             WHERE (@Skop::text IS NULL OR t.syarikat_id = @Skop) AND (@Status::text IS NULL OR t.status = @Status)
               AND (@Tahun::int IS NULL OR extract(year FROM t.bulan) = @Tahun)
             ORDER BY t.bulan DESC, t.syarikat_id, t.no_tuntutan LIMIT 1000
            """, new { Skop = skop, Status = RujukanEndpoints.Kosong(status)?.ToUpperInvariant(), Tahun = tahun }, cancellationToken: ct)));
    }

    private const string PilihTuntutan = """
        SELECT t.id AS Id, t.no_tuntutan AS NoTuntutan, t.kontrak_id AS KontrakId, k.no_kontrak AS NoKontrak, t.syarikat_id AS SyarikatId,
               s.nama AS NamaSyarikat, t.skim AS Skim, t.bulan AS Bulan, t.status AS Status, t.kadar_sen_per_km AS KadarSenPerKm,
               t.perjalanan_dirancang AS PerjalananDirancang, t.perjalanan_dijalankan AS PerjalananDijalankan,
               t.perjalanan_tidak_dijalankan AS PerjalananTidakDijalankan, t.perjalanan_dibatalkan AS PerjalananDibatalkan,
               t.perjalanan_layak AS PerjalananLayak, t.perjalanan_tepat_masa AS PerjalananTepatMasa, t.perjalanan_patuh AS PerjalananPatuh,
               t.peratus_tepat_masa AS PeratusTepatMasa, t.peratus_patuh AS PeratusPatuh, t.km_layak AS KmLayak, t.km_sebenar AS KmSebenar,
               t.penumpang AS Penumpang, t.kutipan_tambang_sen AS KutipanTambangSen, t.amaun_asas_sen AS AmaunAsasSen,
               t.penalti_tepat_masa_sen AS PenaltiTepatMasaSen, t.penalti_patuh_sen AS PenaltiPatuhSen,
               t.penalti_tidak_dijalankan_sen AS PenaltiTidakDijalankanSen, t.potongan_tambang_sen AS PotonganTambangSen,
               t.potongan_had_sen AS PotonganHadSen, t.amaun_layak_sen AS AmaunLayakSen, t.parameter::text AS Parameter, t.dikira_pada AS DikiraPada,
               t.catatan AS Catatan, t.dihantar_oleh AS DihantarOleh, t.dihantar_pada AS DihantarPada, t.disahkan_oleh AS DisahkanOleh,
               t.disahkan_pada AS DisahkanPada, t.diluluskan_oleh AS DiluluskanOleh, t.diluluskan_pada AS DiluluskanPada,
               t.rujukan_bayaran AS RujukanBayaran, t.dibayar_pada AS DibayarPada, t.dicipta_oleh AS DiciptaOleh, t.dicipta_pada AS DiciptaPada
        FROM dana.tuntutan t JOIN dana.kontrak k ON k.id = t.kontrak_id JOIN teras.syarikat s ON s.id = t.syarikat_id
        """;

    /// <summary>Operators get null (shown as 404) for another company's claim.</summary>
    private static async Task<Tuntutan?> TuntutanAsync(NpgsqlConnection conn, long id, ClaimsPrincipal user, CancellationToken ct, NpgsqlTransaction? tx = null, bool kunci = false)
    {
        var t = await conn.QuerySingleOrDefaultAsync<Tuntutan>(new CommandDefinition(
            PilihTuntutan + " WHERE t.id = @id" + (kunci ? " FOR UPDATE OF t" : ""), new { id }, tx, cancellationToken: ct));
        if (t is null || (!user.BolehLihatSemuaSyarikat() && user.SyarikatId() != t.SyarikatId)) return null;
        return t;
    }

    private const string PilihBaris = """
        SELECT b.perjalanan_id AS PerjalananId, b.tarikh AS Tarikh, b.laluan_id AS LaluanId, l.kod AS KodLaluan, b.rancang_bertolak AS RancangBertolak,
               b.status AS Status, b.tepat_masa AS TepatMasa, b.patuh AS Patuh, b.km_rancang AS KmRancang, b.km_sebenar AS KmSebenar,
               b.penumpang AS Penumpang, b.kutipan_tambang_sen AS KutipanTambangSen, b.diterima_pertikaian AS DiterimaPertikaian,
               b.layak AS Layak, b.sebab AS Sebab, b.km_layak AS KmLayak
        FROM dana.tuntutan_perjalanan b JOIN bas.laluan l ON l.id = b.laluan_id
        WHERE b.tuntutan_id = @id ORDER BY b.rancang_bertolak, l.kod
        """;

    private static async Task<IResult> ButiranTuntutan(long id, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var t = await TuntutanAsync(conn, id, user, ct);
        if (t is null) return TypedResults.NotFound();
        var baris = (await conn.QueryAsync<BarisTuntutan>(new CommandDefinition(PilihBaris, new { id }, cancellationToken: ct))).ToList();
        var laluan = baris.GroupBy(b => (b.LaluanId, b.KodLaluan)).OrderBy(g => g.Key.KodLaluan, StringComparer.Ordinal)
            .Select(g => new RingkasanLaluanTuntutan
            {
                LaluanId = g.Key.LaluanId,
                KodLaluan = g.Key.KodLaluan,
                Dirancang = g.Count(),
                Layak = g.Count(b => b.Layak),
                TidakDijalankan = g.Count(b => b.Status == "TIDAK_DIJALANKAN"),
                KmLayak = g.Sum(b => b.KmLayak),
                KutipanTambangSen = g.Sum(b => b.KutipanTambangSen),
            }).ToList();
        var pertikaian = await conn.QueryAsync<Pertikaian>(new CommandDefinition("""
            SELECT id AS Id, tuntutan_id AS TuntutanId, perjalanan_id AS PerjalananId, sebab AS Sebab, status AS Status, keputusan AS Keputusan,
                   dibuka_oleh AS DibukaOleh, dibuka_pada AS DibukaPada, diputuskan_oleh AS DiputuskanOleh, diputuskan_pada AS DiputuskanPada
            FROM dana.pertikaian WHERE tuntutan_id = @id ORDER BY dibuka_pada
            """, new { id }, cancellationToken: ct));
        var log = await conn.QueryAsync<LogStatusTuntutan>(new CommandDefinition("""
            SELECT masa AS Masa, daripada AS Daripada, kepada AS Kepada, oleh AS Oleh, catatan AS Catatan FROM dana.log_status WHERE tuntutan_id = @id ORDER BY masa, id
            """, new { id }, cancellationToken: ct));
        return TypedResults.Ok(new TuntutanButiran(t, laluan, baris, pertikaian.ToList(), log.ToList()));
    }

    /// <summary>Trip lines as CSV (UTF-8 with BOM so Excel opens Malay text correctly).</summary>
    private static async Task<IResult> CsvTuntutan(long id, ClaimsPrincipal user, HttpContext http, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var t = await TuntutanAsync(conn, id, user, ct);
        if (t is null) return TypedResults.NotFound();
        var baris = await conn.QueryAsync<BarisTuntutan>(new CommandDefinition(PilihBaris, new { id }, cancellationToken: ct));
        var sb = new StringBuilder();
        sb.AppendLine("no_tuntutan,perjalanan_id,tarikh,laluan,rancang_bertolak,status,tepat_masa,patuh,km_rancang,km_sebenar,penumpang,kutipan_tambang_rm,pertikaian_diterima,layak,sebab,km_layak");
        foreach (var b in baris)
        {
            sb.AppendLine(string.Join(',',
                t.NoTuntutan, Inv($"{b.PerjalananId}"), b.Tarikh.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture), Csv(b.KodLaluan),
                b.RancangBertolak.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture), b.Status,
                Ya(b.TepatMasa), Ya(b.Patuh), Inv($"{b.KmRancang:0.00}"), Inv($"{b.KmSebenar:0.00}"), Inv($"{b.Penumpang}"),
                Inv($"{b.KutipanTambangSen / 100m:0.00}"), Ya(b.DiterimaPertikaian), Ya(b.Layak), b.Sebab, Inv($"{b.KmLayak:0.00}")));
        }
        var bait = Encoding.UTF8.GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
        await Sistem.EksportEndpoints.RekodAsync(conn, null, user, http, $"Tuntutan dana {t.NoTuntutan}", $"api/dana/tuntutan/{id}/csv", "CSV", baris.Count(), ct);
        return TypedResults.File(bait, "text/csv; charset=utf-8", $"{t.NoTuntutan}.csv");

        static string Ya(bool? b) => b switch { true => "Y", false => "T", null => "" };
        static string Csv(string s) => s.Contains(',') || s.Contains('"') ? $"\"{s.Replace("\"", "\"\"", StringComparison.Ordinal)}\"" : s;
    }

    // ------------------------------------------------------------------ tuntutan: generate and calculate

    private static async Task<IResult> Jana(JanaTuntutanMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, TimeProvider masa, CancellationToken ct)
    {
        if (!DateOnly.TryParseExact(masuk.Bulan + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var bulan))
            return Ralat("bulan", "Bulan mesti dalam format TTTT-BB.");
        var kini = PenilaiOperasi.TarikhTempatan(masa.GetUtcNow());
        if (bulan >= new DateOnly(kini.Year, kini.Month, 1)) return Ralat("bulan", "Tuntutan hanya boleh dijana bagi bulan yang telah tamat.");

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var k = await conn.QuerySingleOrDefaultAsync<Kontrak>(new CommandDefinition(PilihKontrak + " WHERE k.id = @id", new { id = masuk.KontrakId }, tx, cancellationToken: ct));
        if (k is null || !BolehUrus(user, k.SyarikatId)) return Ralat("kontrakId", "Kontrak tidak dijumpai.");
        if (!k.Aktif) return Ralat("kontrakId", "Kontrak tidak aktif.");
        var akhirBulan = bulan.AddMonths(1).AddDays(-1);
        if (k.SahDari > akhirBulan || (k.SahHingga is { } h && h < bulan)) return Ralat("bulan", "Bulan ini di luar tempoh sah kontrak.");

        var no = Inv($"TD-{bulan:yyyyMM}-{k.Id:D4}");
        long id;
        try
        {
            id = await conn.ExecuteScalarAsync<long>(new CommandDefinition("""
                INSERT INTO dana.tuntutan (no_tuntutan, kontrak_id, syarikat_id, skim, bulan, kadar_sen_per_km, dicipta_oleh)
                VALUES (@no, @Kontrak, @Syarikat, @Skim, @bulan, @Kadar, @oleh) RETURNING id
                """, new { no, Kontrak = k.Id, Syarikat = k.SyarikatId, k.Skim, bulan, Kadar = k.KadarSenPerKm, oleh = JejakAudit.Pelaku(user) }, tx, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Ralat("bulan", $"Tuntutan bagi kontrak {k.NoKontrak} bulan {bulan:MM/yyyy} sudah wujud ({no}).");
        }
        var salah = await BinaDanKiraAsync(conn, tx, id, k, bulan, ct);
        if (salah is not null) return salah;
        await LogAsync(conn, tx, id, null, Draf, user, null, ct);
        await audit.RekodAsync(TindakanAuditDana.TuntutanDijana, no, new { kontrak = k.NoKontrak, bulan }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/dana/tuntutan/{id}", new { id, noTuntutan = no });
    }

    private static async Task<IResult> KiraSemula(long id, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var t = await TuntutanAsync(conn, id, user, ct, tx, kunci: true);
        if (t is null || !BolehUrus(user, t.SyarikatId)) return TypedResults.NotFound();
        if (!BolehDiubahOperator.Contains(t.Status)) return Ralat("status", "Hanya tuntutan draf atau yang dikembalikan boleh dikira semula.");
        var k = await conn.QuerySingleAsync<Kontrak>(new CommandDefinition(PilihKontrak + " WHERE k.id = @id", new { id = t.KontrakId }, tx, cancellationToken: ct));
        var salah = await BinaDanKiraAsync(conn, tx, id, k, t.Bulan, ct);
        if (salah is not null) return salah;
        await audit.RekodAsync(TindakanAuditDana.TuntutanDikiraSemula, t.NoTuntutan, null, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// Copies the month's trips on the contract's routes into the claim lines (keeping accepted disputes), then runs the
    /// calculator. Contract terms are read fresh, so a draft follows contract changes until it is submitted.
    /// </summary>
    private static async Task<IResult?> BinaDanKiraAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long id, Kontrak k, DateOnly bulan, CancellationToken ct)
    {
        var dari = new[] { bulan, k.SahDari }.Max();
        var hingga = new[] { bulan.AddMonths(1).AddDays(-1), k.SahHingga ?? DateOnly.MaxValue }.Min();
        var belum = await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT count(*)::int FROM bas.perjalanan p JOIN dana.kontrak_laluan kl ON kl.laluan_id = p.laluan_id AND kl.kontrak_id = @Kontrak
            WHERE p.tarikh BETWEEN @dari AND @hingga AND p.syarikat_id = @Syarikat AND p.status IN ('DIJADUALKAN', 'BERJALAN')
            """, new { Kontrak = k.Id, dari, hingga, Syarikat = k.SyarikatId }, tx, cancellationToken: ct));
        if (belum > 0) return Ralat("bulan", $"{belum} perjalanan dalam bulan ini belum selesai dinilai. Tunggu penilaian perjalanan selesai sebelum menjana tuntutan.");

        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO dana.tuntutan_perjalanan (tuntutan_id, perjalanan_id, tarikh, laluan_id, rancang_bertolak, status, tepat_masa, patuh,
                                                  km_rancang, km_sebenar, penumpang, kutipan_tambang_sen, layak, sebab)
            SELECT @id, p.id, p.tarikh, p.laluan_id, p.rancang_bertolak, p.status, p.tepat_masa, p.patuh,
                   round(COALESCE(p.jarak_rancang_km, 0)::numeric, 2), round(COALESCE(p.jarak_sebenar_km, 0)::numeric, 2),
                   COALESCE(p.penumpang, 0), COALESCE(p.kutipan_tambang_sen, 0), false, 'BELUM_DINILAI'
            FROM bas.perjalanan p JOIN dana.kontrak_laluan kl ON kl.laluan_id = p.laluan_id AND kl.kontrak_id = @Kontrak
            WHERE p.tarikh BETWEEN @dari AND @hingga AND p.syarikat_id = @Syarikat
            ON CONFLICT (tuntutan_id, perjalanan_id) DO UPDATE SET
                status = EXCLUDED.status, tepat_masa = EXCLUDED.tepat_masa, patuh = EXCLUDED.patuh, km_rancang = EXCLUDED.km_rancang,
                km_sebenar = EXCLUDED.km_sebenar, penumpang = EXCLUDED.penumpang, kutipan_tambang_sen = EXCLUDED.kutipan_tambang_sen;
            DELETE FROM dana.tuntutan_perjalanan b
            WHERE b.tuntutan_id = @id AND NOT EXISTS (
                SELECT 1 FROM bas.perjalanan p JOIN dana.kontrak_laluan kl ON kl.laluan_id = p.laluan_id AND kl.kontrak_id = @Kontrak
                WHERE p.id = b.perjalanan_id AND p.tarikh BETWEEN @dari AND @hingga AND p.syarikat_id = @Syarikat);
            """, new { id, Kontrak = k.Id, dari, hingga, Syarikat = k.SyarikatId }, tx, cancellationToken: ct));
        await KiraAsync(conn, tx, id, k.Terma(), ct);
        return null;
    }

    /// <summary>Runs <see cref="PengiraDana"/> on the stored lines and writes the result back.</summary>
    /// <param name="tersimpan">Penalty settings frozen on a submitted claim; null = contract rates over the current system parameters.</param>
    private static async Task KiraAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long id, TermaKontrak terma, CancellationToken ct,
        TetapanPenalti? tersimpan = null)
    {
        var penalti = tersimpan ?? terma.Penalti(await PenaltiSistemAsync(conn, tx, ct));
        var baris = (await conn.QueryAsync<BarisTuntutan>(new CommandDefinition(PilihBaris, new { id }, tx, cancellationToken: ct)))
            .Select(b => new BarisDana(b.PerjalananId, b.Status, b.TepatMasa, b.Patuh, b.KmRancang, b.KmSebenar, b.Penumpang, b.KutipanTambangSen, b.DiterimaPertikaian))
            .ToList();
        var h = PengiraDana.Kira(baris, terma, penalti);

        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE dana.tuntutan_perjalanan b SET layak = u.layak, sebab = u.sebab, km_layak = u.km
            FROM unnest(@Id::bigint[], @Layak::boolean[], @Sebab::text[], @Km::numeric[]) AS u(id, layak, sebab, km)
            WHERE b.tuntutan_id = @T AND b.perjalanan_id = u.id
            """, new
        {
            T = id,
            Id = h.Baris.Select(b => b.PerjalananId).ToArray(),
            Layak = h.Baris.Select(b => b.Layak).ToArray(),
            Sebab = h.Baris.Select(b => b.Sebab).ToArray(),
            Km = h.Baris.Select(b => b.KmLayak).ToArray(),
        }, tx, cancellationToken: ct));

        var parameter = JsonSerializer.Serialize(new { kontrak = terma, penalti }, JsonSerializerOptions.Web);
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE dana.tuntutan SET kadar_sen_per_km = @Kadar, perjalanan_dirancang = @Dirancang, perjalanan_dijalankan = @Dijalankan,
                   perjalanan_tidak_dijalankan = @TidakDijalankan, perjalanan_dibatalkan = @Dibatalkan, perjalanan_layak = @Layak,
                   perjalanan_tepat_masa = @TepatMasa, perjalanan_patuh = @Patuh, peratus_tepat_masa = @PeratusTepatMasa, peratus_patuh = @PeratusPatuh,
                   km_layak = @KmLayak, km_sebenar = @KmSebenar, penumpang = @Penumpang, kutipan_tambang_sen = @KutipanTambangSen,
                   amaun_asas_sen = @AmaunAsasSen, penalti_tepat_masa_sen = @PenaltiTepatMasaSen, penalti_patuh_sen = @PenaltiPatuhSen,
                   penalti_tidak_dijalankan_sen = @PenaltiTidakDijalankanSen, potongan_tambang_sen = @PotonganTambangSen,
                   potongan_had_sen = @PotonganHadSen, amaun_layak_sen = @AmaunLayakSen, parameter = @Parameter::jsonb,
                   dikira_pada = now(), dikemas_kini_pada = now()
            WHERE id = @Id
            """, new
        {
            Id = id,
            Kadar = terma.KadarSenPerKm,
            h.Dirancang,
            h.Dijalankan,
            h.TidakDijalankan,
            h.Dibatalkan,
            h.Layak,
            h.TepatMasa,
            h.Patuh,
            h.PeratusTepatMasa,
            h.PeratusPatuh,
            h.KmLayak,
            h.KmSebenar,
            h.Penumpang,
            h.KutipanTambangSen,
            h.AmaunAsasSen,
            h.PenaltiTepatMasaSen,
            h.PenaltiPatuhSen,
            h.PenaltiTidakDijalankanSen,
            h.PotonganTambangSen,
            h.PotonganHadSen,
            h.AmaunLayakSen,
            Parameter = parameter,
        }, tx, cancellationToken: ct));
    }

    /// <summary>Contract terms frozen at submission (read back from the claim's parameter snapshot).</summary>
    private static async Task<TetapanPenalti> PenaltiSistemAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        var p = await ParameterSistem.BacaAsync(conn, ct, tx);
        return new TetapanPenalti(
            p.GetValueOrDefault(KunciParameterDana.PenaltiTepatMasaBp, 50),
            p.GetValueOrDefault(KunciParameterDana.PenaltiPatuhBp, 50),
            p.GetValueOrDefault(KunciParameterDana.PenaltiKpiMaksPeratus, 10),
            p.GetValueOrDefault(KunciParameterDana.PenaltiTidakDijalankanSen, 5000));
    }

    /// <summary>Contract terms and penalty settings frozen when the claim was submitted.</summary>
    private static (TermaKontrak Terma, TetapanPenalti? Penalti) TermaTersimpan(Tuntutan t)
    {
        using var doc = JsonDocument.Parse(t.Parameter);
        var terma = doc.RootElement.GetProperty("kontrak").Deserialize<TermaKontrak>(JsonSerializerOptions.Web)!;
        var penalti = doc.RootElement.TryGetProperty("penalti", out var e) ? e.Deserialize<TetapanPenalti>(JsonSerializerOptions.Web) : null;
        return (terma, penalti);
    }

    // ------------------------------------------------------------------ workflow

    private static async Task LogAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long id, string? daripada, string kepada, ClaimsPrincipal user, string? catatan, CancellationToken ct) =>
        await conn.ExecuteAsync(new CommandDefinition(
            "INSERT INTO dana.log_status (tuntutan_id, daripada, kepada, oleh, catatan) VALUES (@id, @daripada, @kepada, @oleh, @catatan)",
            new { id, daripada, kepada, oleh = JejakAudit.Pelaku(user), catatan }, tx, cancellationToken: ct));

    private static async Task<IResult> Hantar(long id, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var t = await TuntutanAsync(conn, id, user, ct, tx, kunci: true);
        if (t is null || !BolehUrus(user, t.SyarikatId)) return TypedResults.NotFound();
        if (!BolehDiubahOperator.Contains(t.Status)) return Ralat("status", "Hanya tuntutan draf atau yang dikembalikan boleh dihantar.");
        // Submit what the system shows now: rebuild from the latest trip evaluation first.
        var k = await conn.QuerySingleAsync<Kontrak>(new CommandDefinition(PilihKontrak + " WHERE k.id = @id", new { id = t.KontrakId }, tx, cancellationToken: ct));
        var salah = await BinaDanKiraAsync(conn, tx, id, k, t.Bulan, ct);
        if (salah is not null) return salah;
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE dana.tuntutan SET status = 'DIHANTAR', dihantar_oleh = @oleh, dihantar_pada = now(), dikemas_kini_pada = now() WHERE id = @id
            """, new { id, oleh = JejakAudit.Pelaku(user) }, tx, cancellationToken: ct));
        await LogAsync(conn, tx, id, t.Status, Dihantar, user, null, ct);
        await audit.RekodAsync(TindakanAuditDana.TuntutanDihantar, t.NoTuntutan, null, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> Sahkan(long id, CatatanMasuk? masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var t = await TuntutanAsync(conn, id, user, ct, tx, kunci: true);
        if (t is null) return TypedResults.NotFound();
        if (t.Status != Dihantar) return Ralat("status", "Hanya tuntutan yang telah dihantar boleh disahkan.");
        var terbuka = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT count(*)::int FROM dana.pertikaian WHERE tuntutan_id = @id AND status = 'TERBUKA'", new { id }, tx, cancellationToken: ct));
        if (terbuka > 0) return Ralat("pertikaian", $"Putuskan {terbuka} pertikaian terbuka sebelum mengesahkan tuntutan.");
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE dana.tuntutan SET status = 'DISAHKAN', disahkan_oleh = @oleh, disahkan_pada = now(), dikemas_kini_pada = now() WHERE id = @id
            """, new { id, oleh = JejakAudit.Pelaku(user) }, tx, cancellationToken: ct));
        await LogAsync(conn, tx, id, t.Status, Disahkan, user, RujukanEndpoints.Kosong(masuk?.Catatan), ct);
        await audit.RekodAsync(TindakanAuditDana.TuntutanDisahkan, t.NoTuntutan, new { t.AmaunLayakSen }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>Approval. GUESS: maker-checker, the verifier may not approve the same claim (parameter dana.pegawai_berbeza, 1 = on).</summary>
    private static async Task<IResult> Luluskan(long id, CatatanMasuk? masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var t = await TuntutanAsync(conn, id, user, ct, tx, kunci: true);
        if (t is null) return TypedResults.NotFound();
        if (t.Status != Disahkan) return Ralat("status", "Hanya tuntutan yang telah disahkan boleh diluluskan.");
        var oleh = JejakAudit.Pelaku(user);
        var p = await ParameterSistem.BacaAsync(conn, ct, tx);
        if (p.GetValueOrDefault(KunciParameterDana.PegawaiBerbeza, 1) == 1 && t.DisahkanOleh == oleh) return Ralat("pengguna", "Tuntutan mesti diluluskan oleh pegawai lain daripada pegawai yang mengesahkannya.");
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE dana.tuntutan SET status = 'DILULUSKAN', diluluskan_oleh = @oleh, diluluskan_pada = now(), dikemas_kini_pada = now() WHERE id = @id
            """, new { id, oleh }, tx, cancellationToken: ct));
        await LogAsync(conn, tx, id, t.Status, Diluluskan, user, RujukanEndpoints.Kosong(masuk?.Catatan), ct);
        await audit.RekodAsync(TindakanAuditDana.TuntutanDiluluskan, t.NoTuntutan, new { t.AmaunLayakSen }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> Kembalikan(long id, CatatanMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var catatan = masuk.Catatan?.Trim() ?? "";
        if (catatan.Length is < 5 or > 1000) return Ralat("catatan", "Nyatakan sebab tuntutan dikembalikan (5 hingga 1000 aksara).");
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var t = await TuntutanAsync(conn, id, user, ct, tx, kunci: true);
        if (t is null) return TypedResults.NotFound();
        if (t.Status is not (Dihantar or Disahkan)) return Ralat("status", "Hanya tuntutan yang dihantar atau disahkan boleh dikembalikan.");
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE dana.tuntutan SET status = 'DIKEMBALIKAN', catatan = @catatan, disahkan_oleh = NULL, disahkan_pada = NULL, dikemas_kini_pada = now()
            WHERE id = @id
            """, new { id, catatan }, tx, cancellationToken: ct));
        await LogAsync(conn, tx, id, t.Status, Dikembalikan, user, catatan, ct);
        await audit.RekodAsync(TindakanAuditDana.TuntutanDikembalikan, t.NoTuntutan, new { catatan }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>Marks an approved claim paid with the payment reference (e.g. the iGFMAS voucher). The payment itself is outside PMHS.</summary>
    private static async Task<IResult> Bayar(long id, BayarMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var rujukan = masuk.Rujukan?.Trim() ?? "";
        if (rujukan.Length is < 3 or > 64) return Ralat("rujukan", "Rujukan bayaran mesti 3 hingga 64 aksara.");
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var t = await TuntutanAsync(conn, id, user, ct, tx, kunci: true);
        if (t is null) return TypedResults.NotFound();
        if (t.Status != Diluluskan) return Ralat("status", "Hanya tuntutan yang telah diluluskan boleh ditanda dibayar.");
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE dana.tuntutan SET status = 'DIBAYAR', rujukan_bayaran = @rujukan, dibayar_pada = now(), dikemas_kini_pada = now() WHERE id = @id
            """, new { id, rujukan }, tx, cancellationToken: ct));
        await LogAsync(conn, tx, id, t.Status, Dibayar, user, rujukan, ct);
        await audit.RekodAsync(TindakanAuditDana.TuntutanDibayar, t.NoTuntutan, new { rujukan, t.AmaunLayakSen }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    // ------------------------------------------------------------------ disputes

    private static async Task<IResult> BukaPertikaian(long id, PertikaianMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var sebab = masuk.Sebab?.Trim() ?? "";
        if (sebab.Length is < 10 or > 1000) return Ralat("sebab", "Nyatakan sebab pertikaian (10 hingga 1000 aksara).");
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var t = await TuntutanAsync(conn, id, user, ct, tx, kunci: true);
        if (t is null || !BolehUrus(user, t.SyarikatId)) return TypedResults.NotFound();
        if (t.Status is not (Draf or Dihantar or Dikembalikan)) return Ralat("status", "Pertikaian hanya boleh dibuka sebelum tuntutan disahkan.");
        if (masuk.PerjalananId is { } pid)
        {
            var layak = await conn.ExecuteScalarAsync<bool?>(new CommandDefinition(
                "SELECT layak FROM dana.tuntutan_perjalanan WHERE tuntutan_id = @id AND perjalanan_id = @pid", new { id, pid }, tx, cancellationToken: ct));
            if (layak is null) return Ralat("perjalananId", "Perjalanan ini bukan sebahagian daripada tuntutan.");
            if (layak == true) return Ralat("perjalananId", "Perjalanan ini sudah layak dibayar.");
        }
        long pertikaianId;
        try
        {
            pertikaianId = await conn.ExecuteScalarAsync<long>(new CommandDefinition("""
                INSERT INTO dana.pertikaian (tuntutan_id, perjalanan_id, sebab, dibuka_oleh) VALUES (@id, @pid, @sebab, @oleh) RETURNING id
                """, new { id, pid = masuk.PerjalananId, sebab, oleh = JejakAudit.Pelaku(user) }, tx, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return Ralat("perjalananId", "Sudah ada pertikaian terbuka bagi perkara ini.");
        }
        await audit.RekodAsync(TindakanAuditDana.PertikaianDibuka, t.NoTuntutan, new { pertikaianId, masuk.PerjalananId, sebab }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/dana/tuntutan/{id}", new { id = pertikaianId });
    }

    /// <summary>An accepted dispute on a trip line makes that trip payable and recalculates the claim from its frozen lines.</summary>
    private static async Task<IResult> PutusPertikaian(long id, PutusPertikaianMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var keputusan = masuk.Keputusan?.Trim() ?? "";
        if (keputusan.Length is < 5 or > 1000) return Ralat("keputusan", "Nyatakan keputusan dan alasannya (5 hingga 1000 aksara).");
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var p = await conn.QuerySingleOrDefaultAsync<Pertikaian>(new CommandDefinition("""
            SELECT id AS Id, tuntutan_id AS TuntutanId, perjalanan_id AS PerjalananId, sebab AS Sebab, status AS Status, dibuka_oleh AS DibukaOleh, dibuka_pada AS DibukaPada
            FROM dana.pertikaian WHERE id = @id FOR UPDATE
            """, new { id }, tx, cancellationToken: ct));
        if (p is null) return TypedResults.NotFound();
        if (p.Status != "TERBUKA") return Ralat("status", "Pertikaian ini sudah diputuskan.");
        var t = (await TuntutanAsync(conn, p.TuntutanId, user, ct, tx, kunci: true))!;
        if (t.Status is not (Draf or Dihantar or Dikembalikan)) return Ralat("status", "Tuntutan ini tidak lagi menerima keputusan pertikaian.");

        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE dana.pertikaian SET status = @status, keputusan = @keputusan, diputuskan_oleh = @oleh, diputuskan_pada = now() WHERE id = @id
            """, new { id, status = masuk.Terima ? "DITERIMA" : "DITOLAK", keputusan, oleh = JejakAudit.Pelaku(user) }, tx, cancellationToken: ct));
        if (masuk.Terima && p.PerjalananId is { } pid)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE dana.tuntutan_perjalanan SET diterima_pertikaian = true WHERE tuntutan_id = @t AND perjalanan_id = @pid",
                new { t = t.Id, pid }, tx, cancellationToken: ct));
            if (t.DikiraPada is null || t.Status == Draf || t.Status == Dikembalikan)
                await KiraAsync(conn, tx, t.Id, await TermaSemasaAsync(conn, tx, t.KontrakId, ct), ct);
            else
            {
                var (terma, penalti) = TermaTersimpan(t);
                await KiraAsync(conn, tx, t.Id, terma, ct, penalti);
            }
        }
        await audit.RekodAsync(TindakanAuditDana.PertikaianDiputuskan, t.NoTuntutan, new { pertikaianId = id, masuk.Terima, keputusan }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<TermaKontrak> TermaSemasaAsync(NpgsqlConnection conn, NpgsqlTransaction tx, int kontrakId, CancellationToken ct)
    {
        var k = await conn.QuerySingleAsync<Kontrak>(new CommandDefinition(PilihKontrak + " WHERE k.id = @id", new { id = kontrakId }, tx, cancellationToken: ct));
        return k.Terma();
    }

    // ------------------------------------------------------------------ report (SF-REP)

    private static async Task<IResult> Laporan(int? tahun, string? syarikat, ClaimsPrincipal user, NpgsqlDataSource db, TimeProvider masa, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, syarikat, out var skop)) return TypedResults.Forbid();
        var t = tahun ?? PenilaiOperasi.TarikhTempatan(masa.GetUtcNow()).Year;
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<LaporanDanaBaris>(new CommandDefinition("""
            SELECT bulan AS Bulan, skim AS Skim, count(*)::int AS Tuntutan, count(*) FILTER (WHERE status = 'DIBAYAR')::int AS Dibayar,
                   sum(km_layak) AS KmLayak, sum(amaun_asas_sen)::bigint AS AmaunAsasSen,
                   sum(penalti_tepat_masa_sen + penalti_patuh_sen + penalti_tidak_dijalankan_sen)::bigint AS PenaltiSen,
                   sum(potongan_tambang_sen)::bigint AS PotonganTambangSen, sum(amaun_layak_sen)::bigint AS AmaunLayakSen,
                   COALESCE(sum(amaun_layak_sen) FILTER (WHERE status IN ('DILULUSKAN', 'DIBAYAR')), 0)::bigint AS AmaunDiluluskanSen,
                   sum(penumpang)::bigint AS Penumpang, sum(kutipan_tambang_sen)::bigint AS KutipanTambangSen
            FROM dana.tuntutan
            WHERE extract(year FROM bulan) = @t AND (@Skop::text IS NULL OR syarikat_id = @Skop)
            GROUP BY bulan, skim ORDER BY bulan, skim
            """, new { t, Skop = skop }, cancellationToken: ct));
        return TypedResults.Ok(new { tahun = t, baris = rows });
    }

    [GeneratedRegex("^[A-Za-z0-9/_.-]{2,64}$")]
    private static partial Regex NoKontrakSah();
}

public static class KunciParameterDana
{
    public const string PenaltiTepatMasaBp = "dana.penalti_tepat_masa_bp";
    public const string PenaltiPatuhBp = "dana.penalti_patuh_bp";
    public const string PenaltiKpiMaksPeratus = "dana.penalti_kpi_maks_peratus";
    public const string PenaltiTidakDijalankanSen = "dana.penalti_tidak_dijalankan_sen";
    public const string SasaranTepatMasaLalai = "dana.sasaran_tepat_masa_lalai";
    public const string SasaranPatuhLalai = "dana.sasaran_patuh_lalai";
    public const string TolakTambangSbst = "dana.tolak_tambang_sbst";
    public const string TolakTambangIsbsf = "dana.tolak_tambang_isbsf";
    public const string PegawaiBerbeza = "dana.pegawai_berbeza";
}

public static class TindakanAuditDana
{
    public const string KontrakDicipta = "KONTRAK_DANA_DICIPTA";
    public const string KontrakDikemasKini = "KONTRAK_DANA_DIKEMAS_KINI";
    public const string TuntutanDijana = "TUNTUTAN_DANA_DIJANA";
    public const string TuntutanDikiraSemula = "TUNTUTAN_DANA_DIKIRA_SEMULA";
    public const string TuntutanDihantar = "TUNTUTAN_DANA_DIHANTAR";
    public const string TuntutanDisahkan = "TUNTUTAN_DANA_DISAHKAN";
    public const string TuntutanDiluluskan = "TUNTUTAN_DANA_DILULUSKAN";
    public const string TuntutanDikembalikan = "TUNTUTAN_DANA_DIKEMBALIKAN";
    public const string TuntutanDibayar = "TUNTUTAN_DANA_DIBAYAR";
    public const string PertikaianDibuka = "PERTIKAIAN_DANA_DIBUKA";
    public const string PertikaianDiputuskan = "PERTIKAIAN_DANA_DIPUTUSKAN";
}
