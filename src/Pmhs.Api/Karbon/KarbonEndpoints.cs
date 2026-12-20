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

namespace Pmhs.Api.Karbon;

// ------------------------------------------------------------------ records

public sealed record JenisTenaga
{
    public string Kod { get; init; } = "";
    public string Nama { get; init; } = "";
    public string Unit { get; init; } = "";
    public decimal KgCo2ePerUnit { get; init; }
    public string? Keterangan { get; init; }
    public string? Sumber { get; init; }
    public bool Aktif { get; init; }
    public int Susunan { get; init; }
    public DateTimeOffset DikemasKiniPada { get; init; }
    public string DikemasKiniOleh { get; init; } = "";
}

public sealed record JenisTenagaMasuk(string Kod, string Nama, string Unit, decimal KgCo2ePerUnit, string? Keterangan = null,
    string? Sumber = null, bool Aktif = true, int Susunan = 100);

public sealed record FaktorMod
{
    public string ModKod { get; init; } = "";
    public string? NamaMod { get; init; }
    public string JenisTenaga { get; init; } = "";
    public string? NamaTenaga { get; init; }
    public string? Unit { get; init; }
    public decimal PenggunaanPer100Km { get; init; }
    public decimal GPerKm { get; init; }
    public bool GarisDasar { get; init; }
    public DateTimeOffset DikemasKiniPada { get; init; }
    public string DikemasKiniOleh { get; init; } = "";
}

public sealed record FaktorModMasuk(decimal PenggunaanPer100Km, bool GarisDasar = false);

public sealed record FaktorKarbon(IReadOnlyList<JenisTenaga> JenisTenaga, IReadOnlyList<FaktorMod> Faktor);

public sealed record JumlahKarbon
{
    public int Kenderaan { get; init; }
    public decimal Km { get; init; }
    public decimal KgCo2e { get; init; }
    public decimal KgCo2eDasar { get; init; }
    public decimal KgPenjimatan => KgCo2eDasar - KgCo2e;
    public decimal? GPerKm => Km > 0 ? Math.Round(KgCo2e * 1000m / Km, 1) : null;
    public int KenderaanTanpaFaktor { get; init; }
}

public sealed record PecahanKarbon
{
    public string Kod { get; init; } = "";
    public string? Nama { get; init; }
    public int Kenderaan { get; init; }
    public decimal Km { get; init; }
    public decimal KgCo2e { get; init; }
    public decimal KgCo2eDasar { get; init; }
    public decimal KgPenjimatan => KgCo2eDasar - KgCo2e;
    public decimal? GPerKm => Km > 0 ? Math.Round(KgCo2e * 1000m / Km, 1) : null;
}

public sealed record TitikKarbon
{
    public DateOnly Tarikh { get; init; }
    public decimal Km { get; init; }
    public decimal KgCo2e { get; init; }
    public decimal KgCo2eDasar { get; init; }
}

public sealed record RingkasanKarbon(DateOnly Bulan, string? Syarikat, JumlahKarbon Jumlah, IReadOnlyList<PecahanKarbon> IkutMod,
    IReadOnlyList<PecahanKarbon> IkutTenaga, IReadOnlyList<PecahanKarbon> IkutSyarikat, IReadOnlyList<TitikKarbon> Trend,
    IReadOnlyList<TitikKarbon> Harian, int KenderaanBerdaftar, int KenderaanTanpaTenaga, int BakiKredit, int KreditDiterbitkanTahunIni,
    int KreditDitebusTahunIni, decimal HargaRujukanRmPerTan, int PenampanPeratus, DateTimeOffset? DikiraPada);

public sealed record KarbonKenderaan
{
    public string NoPendaftaran { get; init; } = "";
    public string SyarikatId { get; init; } = "";
    public string? NamaSyarikat { get; init; }
    public string ModKod { get; init; } = "";
    public string? JenisTenaga { get; init; }
    public string? JenisTenagaDaftar { get; init; }
    public int? TahunDibuat { get; init; }
    public int Hari { get; init; }
    public decimal Km { get; init; }
    public decimal KgCo2e { get; init; }
    public decimal KgCo2eDasar { get; init; }
    public decimal KgPenjimatan => KgCo2eDasar - KgCo2e;
    public decimal? GPerKm => Km > 0 ? Math.Round(KgCo2e * 1000m / Km, 1) : null;
    public bool AdaFaktor { get; init; }
}

public sealed record Penyata
{
    public long Id { get; init; }
    public string NoPenyata { get; init; } = "";
    public string SyarikatId { get; init; } = "";
    public string? NamaSyarikat { get; init; }
    public DateOnly Bulan { get; init; }
    public string Status { get; init; } = "";
    public int Kenderaan { get; init; }
    public int KenderaanTanpaFaktor { get; init; }
    public decimal Km { get; init; }
    public decimal KgCo2e { get; init; }
    public decimal KgCo2eDasar { get; init; }
    public decimal KgPenjimatan { get; init; }
    public int PenampanPeratus { get; init; }
    public int UnitKredit { get; init; }
    public int UnitPenampan { get; init; }
    public string? SiriMula { get; init; }
    public string? SiriAkhir { get; init; }
    public string Parameter { get; init; } = "{}";
    public DateTimeOffset? DikiraPada { get; init; }
    public string? Catatan { get; init; }
    public string? DisahkanOleh { get; init; }
    public DateTimeOffset? DisahkanPada { get; init; }
    public string? DiterbitkanOleh { get; init; }
    public DateTimeOffset? DiterbitkanPada { get; init; }
    public string? DibatalkanOleh { get; init; }
    public DateTimeOffset? DibatalkanPada { get; init; }
    public string DiciptaOleh { get; init; } = "";
    public DateTimeOffset DiciptaPada { get; init; }
}

public sealed record BarisPenyata
{
    public string NoPendaftaran { get; init; } = "";
    public string ModKod { get; init; } = "";
    public string? JenisTenaga { get; init; }
    public int Hari { get; init; }
    public decimal Km { get; init; }
    public decimal KgCo2e { get; init; }
    public decimal KgCo2eDasar { get; init; }
    public decimal KgPenjimatan => KgCo2eDasar - KgCo2e;
    public bool AdaFaktor { get; init; }
}

public sealed record PenyataButiran(Penyata Penyata, IReadOnlyList<BarisPenyata> Kenderaan, IReadOnlyList<TransaksiKredit> Transaksi);

public sealed record TransaksiKredit
{
    public long Id { get; init; }
    public string SyarikatId { get; init; } = "";
    public string? NamaSyarikat { get; init; }
    public string Jenis { get; init; } = "";
    public int Unit { get; init; }
    public long? PenyataId { get; init; }
    public string Rujukan { get; init; } = "";
    public string? PihakLawan { get; init; }
    public string? Catatan { get; init; }
    public string Oleh { get; init; } = "";
    public DateTimeOffset Masa { get; init; }
}

public sealed record BakiKredit
{
    public string SyarikatId { get; init; } = "";
    public string? NamaSyarikat { get; init; }
    public int Diterbitkan { get; init; }
    public int Masuk { get; init; }
    public int Keluar { get; init; }
    public int Ditebus { get; init; }
    public int Dibatalkan { get; init; }
    public int Baki { get; init; }
}

public sealed record AkaunKredit(IReadOnlyList<BakiKredit> Baki, IReadOnlyList<TransaksiKredit> Transaksi, decimal HargaRujukanRmPerTan);

/// <summary>SyarikatId null (APAD officers only): every operator with emission data that month. Bulan "yyyy-MM".</summary>
public sealed record JanaPenyataMasuk(string Bulan, string? SyarikatId = null);

public sealed record CatatanKarbonMasuk(string? Catatan);

/// <summary>Dari null = the caller's own company (operators); APAD officers must name it.</summary>
public sealed record PindahKreditMasuk(string Kepada, int Unit, string? Catatan, string? Dari = null);

public sealed record TebusKreditMasuk(int Unit, string Tujuan, string? SyarikatId = null);

/// <summary>Dates "yyyy-MM-dd", at most 93 days.</summary>
public sealed record KiraSemulaMasuk(DateOnly Dari, DateOnly Hingga);

public static class TindakanAuditKarbon
{
    public const string JenisTenagaDisimpan = "KARBON_JENIS_TENAGA_DISIMPAN";
    public const string FaktorDisimpan = "KARBON_FAKTOR_DISIMPAN";
    public const string FaktorDipadam = "KARBON_FAKTOR_DIPADAM";
    public const string KiraSemula = "KARBON_KIRA_SEMULA";
    public const string PenyataDijana = "KARBON_PENYATA_DIJANA";
    public const string PenyataDikiraSemula = "KARBON_PENYATA_DIKIRA_SEMULA";
    public const string PenyataDisahkan = "KARBON_PENYATA_DISAHKAN";
    public const string KreditDiterbitkan = "KARBON_KREDIT_DITERBITKAN";
    public const string PenyataDibatalkan = "KARBON_PENYATA_DIBATALKAN";
    public const string KreditDipindah = "KARBON_KREDIT_DIPINDAH";
    public const string KreditDitebus = "KARBON_KREDIT_DITEBUS";
}

/// <summary>
/// Pelepasan Karbon &amp; Kredit Karbon: emission per registered vehicle and operator from telematics distance, monthly
/// credit statements (compute, verify, issue with serial numbers, cancel) and the credit ledger (transfer, retire).
/// Operators see and act on their own company only. GUESS: roles, four-eyes rule, buffer; APAD to confirm.
/// </summary>
public static partial class KarbonEndpoints
{
    public const string Draf = "DRAF";
    public const string Disahkan = "DISAHKAN";
    public const string Diterbitkan = "DITERBITKAN";
    public const string Dibatalkan = "DIBATALKAN";

    public static IEndpointRouteBuilder MapKarbon(this IEndpointRouteBuilder app, RouteGroupBuilder pentadbiran)
    {
        var g = app.MapGroup("/api/karbon").WithTags("Pelepasan & Kredit Karbon");
        var baca = g.MapGroup("").RequireAuthorization(Polisi.PemantauanTelematik);
        baca.MapGet("/ringkasan", Ringkasan);
        baca.MapGet("/kenderaan", SenaraiKenderaan);
        baca.MapGet("/kenderaan.csv", CsvKenderaan);
        baca.MapGet("/faktor", SenaraiFaktor);
        baca.MapGet("/penyata", SenaraiPenyata);
        baca.MapGet("/penyata/{id:long}", ButiranPenyata);
        baca.MapGet("/kredit", Akaun);

        var urus = g.MapGroup("").RequireAuthorization(Polisi.UrusKarbon);
        urus.MapPost("/kira-semula", KiraSemula);
        urus.MapPost("/penyata", Jana);
        urus.MapPost("/penyata/{id:long}/kira", KiraSemulaPenyata);
        urus.MapPost("/penyata/{id:long}/sahkan", Sahkan);
        urus.MapPost("/penyata/{id:long}/terbitkan", Terbitkan);
        urus.MapPost("/penyata/{id:long}/batal", Batal);

        var kredit = g.MapGroup("/kredit").RequireAuthorization(Polisi.UrusKreditKarbon);
        kredit.MapPost("/pindah", Pindah);
        kredit.MapPost("/tebus", Tebus);

        var admin = pentadbiran.MapGroup("/karbon");
        admin.MapPut("/jenis-tenaga/{kod}", SimpanJenisTenaga);
        admin.MapPut("/faktor/{mod}/{tenaga}", SimpanFaktor);
        admin.MapDelete("/faktor/{mod}/{tenaga}", PadamFaktor);
        return app;
    }

    private static IResult Ralat(string medan, string mesej) => BasEndpoints.Ralat(medan, mesej);

    private static bool Apad(ClaimsPrincipal u) => u.IsInRole(Peranan.PentadbirSistem) || u.IsInRole(Peranan.PegawaiBppp);

    internal static bool CubaBulan(string? s, DateOnly lalai, out DateOnly bulan)
    {
        if (string.IsNullOrWhiteSpace(s))
        {
            bulan = new DateOnly(lalai.Year, lalai.Month, 1);
            return true;
        }
        return DateOnly.TryParseExact(s.Trim() + "-01", "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out bulan);
    }

    // ------------------------------------------------------------------ dashboard

    private static async Task<IResult> Ringkasan(string? bulan, string? syarikat, ClaimsPrincipal user, NpgsqlDataSource db, PengiraKarbon pengira,
        CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, syarikat, out var skop)) return TypedResults.Forbid();
        if (!CubaBulan(bulan, pengira.HariIni(), out var b)) return Ralat("bulan", "Bulan mesti dalam format TTTT-BB.");
        var akhir = b.AddMonths(1);
        await using var conn = await db.OpenConnectionAsync(ct);
        var t = await ParameterSistem.BacaTetapanAsync(conn, ct);
        var q = new { Dari = b, Hingga = akhir, Skop = skop, Trend = b.AddMonths(-11), Tahun = new DateOnly(b.Year, 1, 1) };
        const string Tapis = "h.tarikh >= @Dari AND h.tarikh < @Hingga AND (@Skop::text IS NULL OR h.syarikat_id = @Skop)";

        var jumlah = await conn.QuerySingleAsync<JumlahKarbon>(new CommandDefinition($"""
            SELECT count(DISTINCT h.no_pendaftaran)::int AS Kenderaan, COALESCE(sum(h.km), 0) AS Km, COALESCE(sum(h.kg_co2e), 0) AS KgCo2e,
                   COALESCE(sum(h.kg_co2e_dasar), 0) AS KgCo2eDasar,
                   count(DISTINCT h.no_pendaftaran) FILTER (WHERE NOT h.ada_faktor)::int AS KenderaanTanpaFaktor
            FROM karbon.harian h WHERE {Tapis}
            """, q, cancellationToken: ct));
        var ikutMod = await conn.QueryAsync<PecahanKarbon>(new CommandDefinition($"""
            SELECT h.mod_kod AS Kod, m.nama AS Nama, count(DISTINCT h.no_pendaftaran)::int AS Kenderaan, sum(h.km) AS Km,
                   sum(h.kg_co2e) AS KgCo2e, sum(h.kg_co2e_dasar) AS KgCo2eDasar
            FROM karbon.harian h LEFT JOIN teras.mod_kenderaan m ON m.kod = h.mod_kod
            WHERE {Tapis} GROUP BY h.mod_kod, m.nama ORDER BY sum(h.kg_co2e) DESC
            """, q, cancellationToken: ct));
        var ikutTenaga = await conn.QueryAsync<PecahanKarbon>(new CommandDefinition($"""
            SELECT COALESCE(h.jenis_tenaga, '-') AS Kod, t.nama AS Nama, count(DISTINCT h.no_pendaftaran)::int AS Kenderaan, sum(h.km) AS Km,
                   sum(h.kg_co2e) AS KgCo2e, sum(h.kg_co2e_dasar) AS KgCo2eDasar
            FROM karbon.harian h LEFT JOIN karbon.jenis_tenaga t ON t.kod = h.jenis_tenaga
            WHERE {Tapis} GROUP BY h.jenis_tenaga, t.nama ORDER BY sum(h.kg_co2e) DESC
            """, q, cancellationToken: ct));
        var ikutSyarikat = await conn.QueryAsync<PecahanKarbon>(new CommandDefinition($"""
            SELECT h.syarikat_id AS Kod, s.nama AS Nama, count(DISTINCT h.no_pendaftaran)::int AS Kenderaan, sum(h.km) AS Km,
                   sum(h.kg_co2e) AS KgCo2e, sum(h.kg_co2e_dasar) AS KgCo2eDasar
            FROM karbon.harian h LEFT JOIN teras.syarikat s ON s.id = h.syarikat_id
            WHERE {Tapis} GROUP BY h.syarikat_id, s.nama ORDER BY sum(h.kg_co2e) DESC
            """, q, cancellationToken: ct));
        var trend = await conn.QueryAsync<TitikKarbon>(new CommandDefinition("""
            SELECT date_trunc('month', h.tarikh)::date AS Tarikh, sum(h.km) AS Km, sum(h.kg_co2e) AS KgCo2e, sum(h.kg_co2e_dasar) AS KgCo2eDasar
            FROM karbon.harian h
            WHERE h.tarikh >= @Trend AND h.tarikh < @Hingga AND (@Skop::text IS NULL OR h.syarikat_id = @Skop)
            GROUP BY 1 ORDER BY 1
            """, q, cancellationToken: ct));
        var harian = await conn.QueryAsync<TitikKarbon>(new CommandDefinition($"""
            SELECT h.tarikh AS Tarikh, sum(h.km) AS Km, sum(h.kg_co2e) AS KgCo2e, sum(h.kg_co2e_dasar) AS KgCo2eDasar
            FROM karbon.harian h WHERE {Tapis} GROUP BY 1 ORDER BY 1
            """, q, cancellationToken: ct));
        var lain = await conn.QuerySingleAsync<(int Berdaftar, int TanpaTenaga, int Baki, int Terbit, int Tebus, DateTime? Dikira)>(new CommandDefinition("""
            SELECT (SELECT count(*)::int FROM teras.kenderaan k WHERE k.aktif AND (@Skop::text IS NULL OR k.syarikat_id = @Skop)),
                   (SELECT count(*)::int FROM teras.kenderaan k WHERE k.aktif AND k.jenis_tenaga IS NULL AND (@Skop::text IS NULL OR k.syarikat_id = @Skop)),
                   (SELECT COALESCE(sum(x.unit), 0)::int FROM karbon.transaksi x WHERE @Skop::text IS NULL OR x.syarikat_id = @Skop),
                   (SELECT COALESCE(sum(x.unit), 0)::int FROM karbon.transaksi x WHERE x.jenis = 'TERBIT' AND x.masa >= @Tahun
                        AND (@Skop::text IS NULL OR x.syarikat_id = @Skop)),
                   (SELECT COALESCE(-sum(x.unit), 0)::int FROM karbon.transaksi x WHERE x.jenis = 'TEBUS' AND x.masa >= @Tahun
                        AND (@Skop::text IS NULL OR x.syarikat_id = @Skop)),
                   (SELECT max(h.dikira_pada) FROM karbon.harian h WHERE h.tarikh >= @Dari AND h.tarikh < @Hingga)
            """, q, cancellationToken: ct));
        return TypedResults.Ok(new RingkasanKarbon(b, skop, jumlah, ikutMod.ToList(), ikutTenaga.ToList(), ikutSyarikat.ToList(), trend.ToList(),
            harian.ToList(), lain.Berdaftar, lain.TanpaTenaga, lain.Baki, lain.Terbit, lain.Tebus,
            t.Perpuluhan(KunciParameterKarbon.HargaRujukanSenPerTan, 48m), t.Integer(KunciParameterKarbon.PenampanPeratus, 10),
            lain.Dikira is { } d ? new DateTimeOffset(DateTime.SpecifyKind(d, DateTimeKind.Utc)) : null));
    }

    private const string SqlKenderaan = """
        SELECT h.no_pendaftaran AS NoPendaftaran, h.syarikat_id AS SyarikatId, s.nama AS NamaSyarikat, h.mod_kod AS ModKod,
               (array_agg(h.jenis_tenaga ORDER BY h.tarikh DESC))[1] AS JenisTenaga, k.jenis_tenaga AS JenisTenagaDaftar,
               k.tahun_dibuat::int AS TahunDibuat, count(*)::int AS Hari, sum(h.km) AS Km, sum(h.kg_co2e) AS KgCo2e,
               sum(h.kg_co2e_dasar) AS KgCo2eDasar, bool_and(h.ada_faktor) AS AdaFaktor
        FROM karbon.harian h
        LEFT JOIN teras.syarikat s ON s.id = h.syarikat_id
        LEFT JOIN teras.kenderaan k ON k.no_pendaftaran = h.no_pendaftaran
        WHERE h.tarikh >= @Dari AND h.tarikh < @Hingga AND (@Skop::text IS NULL OR h.syarikat_id = @Skop)
          AND (@Mod::text IS NULL OR h.mod_kod = @Mod) AND (@Tenaga::text IS NULL OR h.jenis_tenaga = @Tenaga)
          AND (@Carian::text IS NULL OR h.no_pendaftaran LIKE '%' || @Carian || '%')
        GROUP BY h.no_pendaftaran, h.syarikat_id, s.nama, h.mod_kod, k.jenis_tenaga, k.tahun_dibuat
        ORDER BY sum(h.kg_co2e) DESC
        LIMIT 5000
        """;

    private static async Task<(IResult? Ralat, List<KarbonKenderaan> Baris)> BacaKenderaanAsync(string? bulan, string? syarikat, string? mod,
        string? tenaga, string? carian, ClaimsPrincipal user, NpgsqlDataSource db, PengiraKarbon pengira, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, syarikat, out var skop)) return (TypedResults.Forbid(), []);
        if (!CubaBulan(bulan, pengira.HariIni(), out var b)) return (Ralat("bulan", "Bulan mesti dalam format TTTT-BB."), []);
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<KarbonKenderaan>(new CommandDefinition(SqlKenderaan, new
        {
            Dari = b,
            Hingga = b.AddMonths(1),
            Skop = skop,
            Mod = RujukanEndpoints.Kosong(mod)?.ToUpperInvariant(),
            Tenaga = RujukanEndpoints.Kosong(tenaga)?.ToUpperInvariant(),
            Carian = RujukanEndpoints.Kosong(RujukanEndpoints.NormalkanNoPendaftaran(carian)),
        }, cancellationToken: ct));
        return (null, rows.ToList());
    }

    private static async Task<IResult> SenaraiKenderaan(string? bulan, string? syarikat, string? mod, string? tenaga, string? carian,
        ClaimsPrincipal user, NpgsqlDataSource db, PengiraKarbon pengira, CancellationToken ct)
    {
        var (salah, baris) = await BacaKenderaanAsync(bulan, syarikat, mod, tenaga, carian, user, db, pengira, ct);
        return salah ?? TypedResults.Ok(baris);
    }

    private static async Task<IResult> CsvKenderaan(string? bulan, string? syarikat, string? mod, string? tenaga, string? carian,
        ClaimsPrincipal user, HttpContext http, NpgsqlDataSource db, PengiraKarbon pengira, CancellationToken ct)
    {
        var (salah, baris) = await BacaKenderaanAsync(bulan, syarikat, mod, tenaga, carian, user, db, pengira, ct);
        if (salah is not null) return salah;
        await using (var conn = await db.OpenConnectionAsync(ct))
        {
            await Sistem.EksportEndpoints.RekodAsync(conn, null, user, http, $"Pelepasan karbon kenderaan {bulan ?? "semasa"}",
                "api/karbon/kenderaan.csv" + http.Request.QueryString, "CSV", baris.Count, ct);
        }
        var sb = new StringBuilder("no_pendaftaran,syarikat_id,mod,jenis_tenaga,tahun_dibuat,hari,km,kg_co2e,kg_co2e_garis_dasar,kg_penjimatan,g_per_km,ada_faktor\n");
        foreach (var r in baris)
        {
            sb.Append(CultureInfo.InvariantCulture, $"{r.NoPendaftaran},{r.SyarikatId},{r.ModKod},{r.JenisTenaga},{r.TahunDibuat},{r.Hari},{r.Km},{r.KgCo2e},")
              .Append(CultureInfo.InvariantCulture, $"{r.KgCo2eDasar},{r.KgPenjimatan},{r.GPerKm},{(r.AdaFaktor ? "Y" : "T")}\n");
        }
        return TypedResults.File(Encoding.UTF8.GetBytes(sb.ToString()), "text/csv; charset=utf-8", $"pelepasan-karbon-{bulan ?? "semasa"}.csv");
    }

    // ------------------------------------------------------------------ factors

    private const string PilihFaktor = """
        SELECT f.mod_kod AS ModKod, m.nama AS NamaMod, f.jenis_tenaga AS JenisTenaga, t.nama AS NamaTenaga, t.unit AS Unit,
               f.penggunaan_per_100km AS PenggunaanPer100Km, round(f.penggunaan_per_100km * t.kg_co2e_per_unit * 10, 1) AS GPerKm,
               f.garis_dasar AS GarisDasar, f.dikemas_kini_pada AS DikemasKiniPada, f.dikemas_kini_oleh AS DikemasKiniOleh
        FROM karbon.faktor_mod f
        JOIN teras.mod_kenderaan m ON m.kod = f.mod_kod
        JOIN karbon.jenis_tenaga t ON t.kod = f.jenis_tenaga
        """;

    private static async Task<IResult> SenaraiFaktor(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var tenaga = await conn.QueryAsync<JenisTenaga>(new CommandDefinition("""
            SELECT kod AS Kod, nama AS Nama, unit AS Unit, kg_co2e_per_unit AS KgCo2ePerUnit, keterangan AS Keterangan, sumber AS Sumber,
                   aktif AS Aktif, susunan::int AS Susunan, dikemas_kini_pada AS DikemasKiniPada, dikemas_kini_oleh AS DikemasKiniOleh
            FROM karbon.jenis_tenaga ORDER BY susunan, nama
            """, cancellationToken: ct));
        var faktor = await conn.QueryAsync<FaktorMod>(new CommandDefinition(
            PilihFaktor + " ORDER BY m.susunan, m.nama, f.garis_dasar DESC, t.susunan", cancellationToken: ct));
        return TypedResults.Ok(new FaktorKarbon(tenaga.ToList(), faktor.ToList()));
    }

    [GeneratedRegex("^[A-Z0-9_]{2,32}$")]
    private static partial Regex KodSah();

    private static async Task<IResult> SimpanJenisTenaga(string kod, JenisTenagaMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit,
        CancellationToken ct)
    {
        var k = kod.Trim().ToUpperInvariant();
        var r = new Dictionary<string, string[]>();
        if (!KodSah().IsMatch(k)) r["kod"] = ["Kod mesti 2 hingga 32 huruf besar, nombor atau _."];
        if (masuk.Nama?.Trim().Length is not (>= 2 and <= 100)) r["nama"] = ["Nama mesti 2 hingga 100 aksara."];
        if (masuk.Unit is not ("L" or "kg" or "kWh")) r["unit"] = ["Unit mesti L, kg atau kWh."];
        if (masuk.KgCo2ePerUnit is < 0 or > 100 || decimal.Round(masuk.KgCo2ePerUnit, 4) != masuk.KgCo2ePerUnit)
            r["kgCo2ePerUnit"] = ["Faktor pelepasan mesti antara 0 dan 100 kg CO2e seunit, hingga 4 tempat perpuluhan."];
        if (masuk.Susunan is < 0 or > 32000) r["susunan"] = ["Susunan mesti 0 hingga 32,000."];
        if (r.Count > 0) return TypedResults.ValidationProblem(r);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var baru = await conn.ExecuteScalarAsync<bool>(new CommandDefinition("""
            INSERT INTO karbon.jenis_tenaga (kod, nama, unit, kg_co2e_per_unit, keterangan, sumber, aktif, susunan, dikemas_kini_oleh)
            VALUES (@k, @Nama, @Unit, @KgCo2ePerUnit, @Keterangan, @Sumber, @Aktif, @Susunan, @oleh)
            ON CONFLICT (kod) DO UPDATE SET nama = EXCLUDED.nama, unit = EXCLUDED.unit, kg_co2e_per_unit = EXCLUDED.kg_co2e_per_unit,
                keterangan = EXCLUDED.keterangan, sumber = EXCLUDED.sumber, aktif = EXCLUDED.aktif, susunan = EXCLUDED.susunan,
                dikemas_kini_pada = now(), dikemas_kini_oleh = EXCLUDED.dikemas_kini_oleh
            RETURNING xmax = 0
            """, new
        {
            k,
            Nama = masuk.Nama!.Trim(),
            masuk.Unit,
            masuk.KgCo2ePerUnit,
            Keterangan = RujukanEndpoints.Kosong(masuk.Keterangan),
            Sumber = RujukanEndpoints.Kosong(masuk.Sumber),
            masuk.Aktif,
            Susunan = (short)masuk.Susunan,
            oleh = JejakAudit.Pelaku(user),
        }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAuditKarbon.JenisTenagaDisimpan, k, masuk, ct, conn, tx);
        await tx.CommitAsync(ct);
        return baru ? TypedResults.Created($"/api/pentadbiran/karbon/jenis-tenaga/{k}", new { kod = k }) : TypedResults.NoContent();
    }

    private static async Task<IResult> SimpanFaktor(string mod, string tenaga, FaktorModMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db,
        JejakAudit audit, CancellationToken ct)
    {
        if (masuk.PenggunaanPer100Km is < 0 or > 1000 || decimal.Round(masuk.PenggunaanPer100Km, 2) != masuk.PenggunaanPer100Km)
            return Ralat("penggunaanPer100Km", "Penggunaan mesti antara 0 dan 1,000 seunit per 100 km, hingga 2 tempat perpuluhan.");
        var m = mod.Trim().ToUpperInvariant();
        var t = tenaga.Trim().ToUpperInvariant();
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var oleh = JejakAudit.Pelaku(user);
        try
        {
            // A new baseline replaces the mode's old one.
            if (masuk.GarisDasar)
            {
                await conn.ExecuteAsync(new CommandDefinition(
                    "UPDATE karbon.faktor_mod SET garis_dasar = false, dikemas_kini_pada = now(), dikemas_kini_oleh = @oleh WHERE mod_kod = @m AND garis_dasar AND jenis_tenaga <> @t",
                    new { m, t, oleh }, tx, cancellationToken: ct));
            }
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO karbon.faktor_mod (mod_kod, jenis_tenaga, penggunaan_per_100km, garis_dasar, dikemas_kini_oleh)
                VALUES (@m, @t, @PenggunaanPer100Km, @GarisDasar, @oleh)
                ON CONFLICT (mod_kod, jenis_tenaga) DO UPDATE SET penggunaan_per_100km = EXCLUDED.penggunaan_per_100km,
                    garis_dasar = EXCLUDED.garis_dasar, dikemas_kini_pada = now(), dikemas_kini_oleh = EXCLUDED.dikemas_kini_oleh
                """, new { m, t, masuk.PenggunaanPer100Km, masuk.GarisDasar, oleh }, tx, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            return e.ConstraintName?.Contains("tenaga", StringComparison.Ordinal) == true
                ? Ralat("jenisTenaga", $"Jenis tenaga {t} tidak wujud.")
                : Ralat("modKod", $"Mod kenderaan {m} tidak wujud.");
        }
        await audit.RekodAsync(TindakanAuditKarbon.FaktorDisimpan, $"{m}/{t}", masuk, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> PadamFaktor(string mod, string tenaga, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var m = mod.Trim().ToUpperInvariant();
        var t = tenaga.Trim().ToUpperInvariant();
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var n = await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM karbon.faktor_mod WHERE mod_kod = @m AND jenis_tenaga = @t", new { m, t }, tx, cancellationToken: ct));
        if (n == 0) return TypedResults.NotFound();
        await audit.RekodAsync(TindakanAuditKarbon.FaktorDipadam, $"{m}/{t}", null, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> KiraSemula(KiraSemulaMasuk masuk, NpgsqlDataSource db, JejakAudit audit, PengiraKarbon pengira, CancellationToken ct)
    {
        if (masuk.Hingga < masuk.Dari) return Ralat("hingga", "Tarikh akhir mesti selepas tarikh mula.");
        if (masuk.Hingga.DayNumber - masuk.Dari.DayNumber > 92) return Ralat("hingga", "Kira semula paling lama 93 hari sekali gus.");
        if (masuk.Hingga > pengira.HariIni()) return Ralat("hingga", "Tarikh akhir tidak boleh selepas hari ini.");
        var n = await pengira.KiraAsync(masuk.Dari, masuk.Hingga, ct);
        await audit.RekodAsync(TindakanAuditKarbon.KiraSemula, $"{masuk.Dari:yyyy-MM-dd}/{masuk.Hingga:yyyy-MM-dd}", new { kenderaanHari = n }, ct);
        return TypedResults.Ok(new { kenderaanHari = n });
    }

    // ------------------------------------------------------------------ statements

    private const string PilihPenyata = """
        SELECT p.id AS Id, p.no_penyata AS NoPenyata, p.syarikat_id AS SyarikatId, s.nama AS NamaSyarikat, p.bulan AS Bulan, p.status AS Status,
               p.kenderaan AS Kenderaan, p.kenderaan_tanpa_faktor AS KenderaanTanpaFaktor, p.km AS Km, p.kg_co2e AS KgCo2e,
               p.kg_co2e_dasar AS KgCo2eDasar, p.kg_penjimatan AS KgPenjimatan, p.penampan_peratus::int AS PenampanPeratus,
               p.unit_kredit AS UnitKredit, p.unit_penampan AS UnitPenampan, p.siri_mula AS SiriMula, p.siri_akhir AS SiriAkhir,
               p.parameter::text AS Parameter, p.dikira_pada AS DikiraPada, p.catatan AS Catatan, p.disahkan_oleh AS DisahkanOleh,
               p.disahkan_pada AS DisahkanPada, p.diterbitkan_oleh AS DiterbitkanOleh, p.diterbitkan_pada AS DiterbitkanPada,
               p.dibatalkan_oleh AS DibatalkanOleh, p.dibatalkan_pada AS DibatalkanPada, p.dicipta_oleh AS DiciptaOleh, p.dicipta_pada AS DiciptaPada
        FROM karbon.penyata p JOIN teras.syarikat s ON s.id = p.syarikat_id
        """;

    private const string PilihTransaksi = """
        SELECT x.id AS Id, x.syarikat_id AS SyarikatId, s.nama AS NamaSyarikat, x.jenis AS Jenis, x.unit AS Unit, x.penyata_id AS PenyataId,
               x.rujukan AS Rujukan, x.pihak_lawan AS PihakLawan, x.catatan AS Catatan, x.oleh AS Oleh, x.masa AS Masa
        FROM karbon.transaksi x JOIN teras.syarikat s ON s.id = x.syarikat_id
        """;

    private static async Task<IResult> SenaraiPenyata(string? syarikat, string? status, int? tahun, ClaimsPrincipal user, NpgsqlDataSource db,
        CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, syarikat, out var skop)) return TypedResults.Forbid();
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<Penyata>(new CommandDefinition(PilihPenyata + """
             WHERE (@Skop::text IS NULL OR p.syarikat_id = @Skop) AND (@Status::text IS NULL OR p.status = @Status)
               AND (@Tahun::int IS NULL OR extract(year FROM p.bulan) = @Tahun)
             ORDER BY p.bulan DESC, p.syarikat_id LIMIT 1000
            """, new { Skop = skop, Status = RujukanEndpoints.Kosong(status)?.ToUpperInvariant(), Tahun = tahun }, cancellationToken: ct)));
    }

    private static async Task<IResult> ButiranPenyata(long id, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var p = await conn.QuerySingleOrDefaultAsync<Penyata>(new CommandDefinition(PilihPenyata + " WHERE p.id = @id", new { id }, cancellationToken: ct));
        if (p is null || (!user.BolehLihatSemuaSyarikat() && user.SyarikatId() != p.SyarikatId)) return TypedResults.NotFound();
        var baris = await conn.QueryAsync<BarisPenyata>(new CommandDefinition("""
            SELECT no_pendaftaran AS NoPendaftaran, mod_kod AS ModKod, jenis_tenaga AS JenisTenaga, hari AS Hari, km AS Km, kg_co2e AS KgCo2e,
                   kg_co2e_dasar AS KgCo2eDasar, ada_faktor AS AdaFaktor
            FROM karbon.penyata_kenderaan WHERE penyata_id = @id ORDER BY kg_co2e_dasar - kg_co2e DESC, no_pendaftaran
            """, new { id }, cancellationToken: ct));
        var tx = await conn.QueryAsync<TransaksiKredit>(new CommandDefinition(PilihTransaksi + " WHERE x.penyata_id = @id ORDER BY x.id", new { id }, cancellationToken: ct));
        return TypedResults.Ok(new PenyataButiran(p, baris.ToList(), tx.ToList()));
    }

    private static async Task<IResult> Jana(JanaPenyataMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, PengiraKarbon pengira,
        CancellationToken ct)
    {
        if (!CubaBulan(masuk.Bulan, pengira.HariIni(), out var bulan) || string.IsNullOrWhiteSpace(masuk.Bulan))
            return Ralat("bulan", "Bulan mesti dalam format TTTT-BB.");
        var kini = pengira.HariIni();
        if (bulan >= new DateOnly(kini.Year, kini.Month, 1)) return Ralat("bulan", "Penyata hanya boleh dijana bagi bulan yang telah tamat.");
        var syarikat = RujukanEndpoints.Kosong(masuk.SyarikatId) is { } s ? RujukanEndpoints.NormalkanIdSyarikat(s) : null;

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        // Fresh daily figures for the whole month first, so a statement never rests on a half-computed day.
        await conn.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(hashtext('karbon.jana'))", transaction: tx, cancellationToken: ct));
        await PengiraKarbon.KiraAsync(conn, tx, bulan, bulan.AddMonths(1).AddDays(-1), ct);

        var calon = (await conn.QueryAsync<string>(new CommandDefinition("""
            SELECT DISTINCT h.syarikat_id FROM karbon.harian h
            WHERE h.tarikh >= @Dari AND h.tarikh < @Hingga AND (@Syarikat::text IS NULL OR h.syarikat_id = @Syarikat)
              AND NOT EXISTS (SELECT 1 FROM karbon.penyata p WHERE p.syarikat_id = h.syarikat_id AND p.bulan = @Dari AND p.status <> 'DIBATALKAN')
            ORDER BY 1
            """, new { Dari = bulan, Hingga = bulan.AddMonths(1), Syarikat = syarikat }, tx, cancellationToken: ct))).ToList();
        if (syarikat is not null && calon.Count == 0)
        {
            var ada = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
                "SELECT no_penyata FROM karbon.penyata WHERE syarikat_id = @syarikat AND bulan = @bulan AND status <> 'DIBATALKAN'",
                new { syarikat, bulan }, tx, cancellationToken: ct));
            return ada is not null
                ? Ralat("bulan", $"Penyata bagi {syarikat} bulan {bulan:MM/yyyy} sudah wujud ({ada}).")
                : Ralat("syarikatId", $"Tiada data pelepasan bagi {syarikat} pada bulan {bulan:MM/yyyy}.");
        }

        var oleh = JejakAudit.Pelaku(user);
        var dicipta = new List<object>();
        foreach (var sy in calon)
        {
            var no = string.Create(CultureInfo.InvariantCulture, $"KRB-{bulan:yyyyMM}-{sy}");
            var bil = await conn.ExecuteScalarAsync<int>(new CommandDefinition(
                "SELECT count(*)::int FROM karbon.penyata WHERE syarikat_id = @sy AND bulan = @bulan", new { sy, bulan }, tx, cancellationToken: ct));
            if (bil > 0) no += string.Create(CultureInfo.InvariantCulture, $"-{bil + 1}");
            var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition("""
                INSERT INTO karbon.penyata (no_penyata, syarikat_id, bulan, dicipta_oleh) VALUES (@no, @sy, @bulan, @oleh) RETURNING id
                """, new { no, sy, bulan, oleh }, tx, cancellationToken: ct));
            await BinaAsync(conn, tx, id, sy, bulan, ct);
            await audit.RekodAsync(TindakanAuditKarbon.PenyataDijana, no, new { bulan, syarikat = sy }, ct, conn, tx);
            dicipta.Add(new { id, noPenyata = no, syarikatId = sy });
        }
        await tx.CommitAsync(ct);
        return TypedResults.Ok(new { dicipta });
    }

    /// <summary>Freezes the month's vehicle lines and totals into the statement and computes the credit units.</summary>
    private static async Task BinaAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long id, string syarikat, DateOnly bulan, CancellationToken ct)
    {
        var q = new { id, syarikat, Dari = bulan, Hingga = bulan.AddMonths(1) };
        await conn.ExecuteAsync(new CommandDefinition("""
            DELETE FROM karbon.penyata_kenderaan WHERE penyata_id = @id;
            INSERT INTO karbon.penyata_kenderaan (penyata_id, no_pendaftaran, mod_kod, jenis_tenaga, hari, km, kg_co2e, kg_co2e_dasar, ada_faktor)
            SELECT @id, h.no_pendaftaran, (array_agg(h.mod_kod ORDER BY h.tarikh DESC))[1], (array_agg(h.jenis_tenaga ORDER BY h.tarikh DESC))[1],
                   count(*), sum(h.km), sum(h.kg_co2e), sum(h.kg_co2e_dasar), bool_and(h.ada_faktor)
            FROM karbon.harian h
            WHERE h.syarikat_id = @syarikat AND h.tarikh >= @Dari AND h.tarikh < @Hingga
            GROUP BY h.no_pendaftaran;
            """, q, tx, cancellationToken: ct));
        var j = await conn.QuerySingleAsync<(int Kenderaan, int TanpaFaktor, decimal Km, decimal Kg, decimal KgDasar)>(new CommandDefinition("""
            SELECT count(*)::int, count(*) FILTER (WHERE NOT ada_faktor)::int, COALESCE(sum(km), 0), COALESCE(sum(kg_co2e), 0), COALESCE(sum(kg_co2e_dasar), 0)
            FROM karbon.penyata_kenderaan WHERE penyata_id = @id
            """, q, tx, cancellationToken: ct));
        var p = await ParameterSistem.BacaAsync(conn, ct, tx);
        var penampan = p.GetValueOrDefault(KunciParameterKarbon.PenampanPeratus, 10);
        var jimat = j.KgDasar - j.Kg;
        var (unit, unitPenampan) = PengiraKarbon.KiraUnit(jimat, penampan);
        var faktor = (await conn.QueryAsync<(string Mod, string Tenaga, decimal Penggunaan, bool Dasar, decimal Kg)>(new CommandDefinition("""
            SELECT f.mod_kod, f.jenis_tenaga, f.penggunaan_per_100km, f.garis_dasar, t.kg_co2e_per_unit
            FROM karbon.faktor_mod f JOIN karbon.jenis_tenaga t ON t.kod = f.jenis_tenaga
            WHERE f.mod_kod IN (SELECT DISTINCT mod_kod FROM karbon.penyata_kenderaan WHERE penyata_id = @id)
            ORDER BY 1, 2
            """, q, tx, cancellationToken: ct)))
            .Select(f => new { mod = f.Mod, tenaga = f.Tenaga, penggunaanPer100Km = f.Penggunaan, garisDasar = f.Dasar, kgCo2ePerUnit = f.Kg });
        var parameter = JsonSerializer.Serialize(new
        {
            penampanPeratus = penampan,
            jurangMaksSaat = p.GetValueOrDefault(KunciParameterKarbon.JurangMaksSaat, 300),
            lajuMaksKmj = p.GetValueOrDefault(KunciParameterKarbon.LajuMaksKmj, 160),
            faktor,
        }, JsonSerializerOptions.Web);
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE karbon.penyata SET kenderaan = @Kenderaan, kenderaan_tanpa_faktor = @TanpaFaktor, km = @Km, kg_co2e = @Kg,
                   kg_co2e_dasar = @KgDasar, kg_penjimatan = @jimat, penampan_peratus = @penampan, unit_kredit = @unit,
                   unit_penampan = @unitPenampan, parameter = @parameter::jsonb, dikira_pada = now()
            WHERE id = @id
            """, new { id, j.Kenderaan, j.TanpaFaktor, j.Km, j.Kg, j.KgDasar, jimat, penampan = (short)penampan, unit, unitPenampan, parameter },
            tx, cancellationToken: ct));
    }

    private static async Task<(Penyata? P, IResult? Ralat)> KunciAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long id, CancellationToken ct)
    {
        var p = await conn.QuerySingleOrDefaultAsync<Penyata>(new CommandDefinition(PilihPenyata + " WHERE p.id = @id FOR UPDATE OF p",
            new { id }, tx, cancellationToken: ct));
        return p is null ? (null, TypedResults.NotFound()) : (p, null);
    }

    private static async Task<IResult> KiraSemulaPenyata(long id, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var (p, salah) = await KunciAsync(conn, tx, id, ct);
        if (salah is not null) return salah;
        if (p!.Status != Draf) return Ralat("status", "Hanya penyata draf boleh dikira semula.");
        await PengiraKarbon.KiraAsync(conn, tx, p.Bulan, p.Bulan.AddMonths(1).AddDays(-1), ct);
        await BinaAsync(conn, tx, id, p.SyarikatId, p.Bulan, ct);
        await audit.RekodAsync(TindakanAuditKarbon.PenyataDikiraSemula, p.NoPenyata, null, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> Sahkan(long id, CatatanKarbonMasuk? masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit,
        CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var (p, salah) = await KunciAsync(conn, tx, id, ct);
        if (salah is not null) return salah;
        if (p!.Status != Draf) return Ralat("status", "Hanya penyata draf boleh disahkan.");
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE karbon.penyata SET status = 'DISAHKAN', disahkan_oleh = @oleh, disahkan_pada = now(), catatan = COALESCE(@catatan, catatan)
            WHERE id = @id
            """, new { id, oleh = JejakAudit.Pelaku(user), catatan = RujukanEndpoints.Kosong(masuk?.Catatan) }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAuditKarbon.PenyataDisahkan, p.NoPenyata, new { masuk?.Catatan }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> Terbitkan(long id, CatatanKarbonMasuk? masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit,
        CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var (p, salah) = await KunciAsync(conn, tx, id, ct);
        if (salah is not null) return salah;
        if (p!.Status != Disahkan) return Ralat("status", "Hanya penyata yang telah disahkan boleh diterbitkan.");
        var tetapan = await ParameterSistem.BacaAsync(conn, ct, tx);
        if (tetapan.GetValueOrDefault(KunciParameterKarbon.PenerbitanAktif, 1) != 1)
            return Ralat("status", "Penerbitan kredit karbon dimatikan dalam Parameter sistem (karbon.penerbitan_aktif).");
        var oleh = JejakAudit.Pelaku(user);
        if (tetapan.GetValueOrDefault(KunciParameterKarbon.PengesahBerbeza, 1) == 1 && string.Equals(p.DisahkanOleh, oleh, StringComparison.Ordinal))
            return Ralat("status", "Kredit mesti diterbitkan oleh pegawai lain daripada pegawai yang mengesahkan penyata.");

        string? mula = null, akhir = null;
        if (p.UnitKredit > 0)
        {
            mula = PengiraKarbon.NoSiri(p.Bulan, p.SyarikatId, 1);
            akhir = PengiraKarbon.NoSiri(p.Bulan, p.SyarikatId, p.UnitKredit);
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO karbon.transaksi (syarikat_id, jenis, unit, penyata_id, rujukan, catatan, oleh)
                VALUES (@SyarikatId, 'TERBIT', @UnitKredit, @Id, @NoPenyata, @catatan, @oleh)
                """, new { p.SyarikatId, p.UnitKredit, p.Id, p.NoPenyata, catatan = $"Siri {mula} hingga {akhir}", oleh }, tx, cancellationToken: ct));
        }
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE karbon.penyata SET status = 'DITERBITKAN', diterbitkan_oleh = @oleh, diterbitkan_pada = now(), siri_mula = @mula, siri_akhir = @akhir,
                   catatan = COALESCE(@catatan, catatan)
            WHERE id = @id
            """, new { id, oleh, mula, akhir, catatan = RujukanEndpoints.Kosong(masuk?.Catatan) }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAuditKarbon.KreditDiterbitkan, p.NoPenyata, new { p.UnitKredit, p.UnitPenampan, mula, akhir }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> Batal(long id, CatatanKarbonMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit,
        CancellationToken ct)
    {
        var catatan = RujukanEndpoints.Kosong(masuk.Catatan);
        if (catatan is null || catatan.Length > 500) return Ralat("catatan", "Nyatakan sebab pembatalan (hingga 500 aksara).");
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var (p, salah) = await KunciAsync(conn, tx, id, ct);
        if (salah is not null) return salah;
        if (p!.Status is Dibatalkan) return Ralat("status", "Penyata sudah dibatalkan.");
        var oleh = JejakAudit.Pelaku(user);
        if (p.Status == Diterbitkan && p.UnitKredit > 0)
        {
            // Issued credits are taken back only if the operator still holds them all (none moved or retired since).
            await conn.ExecuteAsync(new CommandDefinition("SELECT 1 FROM teras.syarikat WHERE id = @SyarikatId FOR UPDATE", new { p.SyarikatId }, tx, cancellationToken: ct));
            var baki = await BakiAsync(conn, tx, p.SyarikatId, ct);
            if (baki < p.UnitKredit)
                return Ralat("status", $"Baki kredit {p.SyarikatId} ({baki} unit) kurang daripada {p.UnitKredit} unit yang diterbitkan. Kredit telah dipindah atau ditebus.");
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO karbon.transaksi (syarikat_id, jenis, unit, penyata_id, rujukan, catatan, oleh)
                VALUES (@SyarikatId, 'BATAL', -@UnitKredit, @Id, @NoPenyata, @catatan, @oleh)
                """, new { p.SyarikatId, p.UnitKredit, p.Id, p.NoPenyata, catatan, oleh }, tx, cancellationToken: ct));
        }
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE karbon.penyata SET status = 'DIBATALKAN', dibatalkan_oleh = @oleh, dibatalkan_pada = now(), catatan = @catatan WHERE id = @id
            """, new { id, oleh, catatan }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAuditKarbon.PenyataDibatalkan, p.NoPenyata, new { statusAsal = p.Status, catatan }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    // ------------------------------------------------------------------ credit ledger

    private static Task<int> BakiAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string syarikat, CancellationToken ct) =>
        conn.ExecuteScalarAsync<int>(new CommandDefinition(
            "SELECT COALESCE(sum(unit), 0)::int FROM karbon.transaksi WHERE syarikat_id = @syarikat", new { syarikat }, tx, cancellationToken: ct));

    private static async Task<IResult> Akaun(string? syarikat, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, syarikat, out var skop)) return TypedResults.Forbid();
        await using var conn = await db.OpenConnectionAsync(ct);
        var baki = await conn.QueryAsync<BakiKredit>(new CommandDefinition("""
            SELECT x.syarikat_id AS SyarikatId, s.nama AS NamaSyarikat,
                   COALESCE(sum(x.unit) FILTER (WHERE x.jenis = 'TERBIT'), 0)::int AS Diterbitkan,
                   COALESCE(sum(x.unit) FILTER (WHERE x.jenis = 'PINDAH_MASUK'), 0)::int AS Masuk,
                   COALESCE(-sum(x.unit) FILTER (WHERE x.jenis = 'PINDAH_KELUAR'), 0)::int AS Keluar,
                   COALESCE(-sum(x.unit) FILTER (WHERE x.jenis = 'TEBUS'), 0)::int AS Ditebus,
                   COALESCE(-sum(x.unit) FILTER (WHERE x.jenis = 'BATAL'), 0)::int AS Dibatalkan,
                   sum(x.unit)::int AS Baki
            FROM karbon.transaksi x JOIN teras.syarikat s ON s.id = x.syarikat_id
            WHERE @Skop::text IS NULL OR x.syarikat_id = @Skop
            GROUP BY x.syarikat_id, s.nama ORDER BY sum(x.unit) DESC, x.syarikat_id
            """, new { Skop = skop }, cancellationToken: ct));
        var tx = await conn.QueryAsync<TransaksiKredit>(new CommandDefinition(PilihTransaksi + """
             WHERE @Skop::text IS NULL OR x.syarikat_id = @Skop ORDER BY x.masa DESC, x.id DESC LIMIT 500
            """, new { Skop = skop }, cancellationToken: ct));
        var t = await ParameterSistem.BacaTetapanAsync(conn, ct);
        return TypedResults.Ok(new AkaunKredit(baki.ToList(), tx.ToList(), t.Perpuluhan(KunciParameterKarbon.HargaRujukanSenPerTan, 48m)));
    }

    /// <summary>The company an action is for: operators always their own; APAD officers must name one.</summary>
    private static string? SyarikatTindakan(ClaimsPrincipal user, string? diminta) =>
        Apad(user) ? RujukanEndpoints.Kosong(diminta) is { } s ? RujukanEndpoints.NormalkanIdSyarikat(s) : null : user.SyarikatId();

    private static async Task<IResult> Pindah(PindahKreditMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var dari = SyarikatTindakan(user, masuk.Dari);
        if (dari is null) return Ralat("dari", "Pilih syarikat yang memindahkan kredit.");
        var kepada = RujukanEndpoints.Kosong(masuk.Kepada) is { } k ? RujukanEndpoints.NormalkanIdSyarikat(k) : null;
        if (kepada is null) return Ralat("kepada", "Pilih syarikat penerima.");
        if (kepada == dari) return Ralat("kepada", "Syarikat penerima mesti berbeza.");
        if (masuk.Unit is < 1 or > 10_000_000) return Ralat("unit", "Bilangan unit mesti sekurang-kurangnya 1.");
        if (masuk.Catatan?.Length > 500) return Ralat("catatan", "Catatan hingga 500 aksara.");

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        // Lock both accounts in a fixed order so two opposite transfers cannot deadlock or overspend.
        var dikunci = (await conn.QueryAsync<string>(new CommandDefinition(
            "SELECT id FROM teras.syarikat WHERE id = ANY(@id) AND aktif ORDER BY id FOR UPDATE", new { id = new[] { dari, kepada } }, tx, cancellationToken: ct))).ToList();
        if (!dikunci.Contains(kepada)) return Ralat("kepada", $"Syarikat {kepada} tidak wujud atau tidak aktif.");
        if (!dikunci.Contains(dari)) return Ralat("dari", $"Syarikat {dari} tidak wujud atau tidak aktif.");
        var baki = await BakiAsync(conn, tx, dari, ct);
        if (baki < masuk.Unit) return Ralat("unit", $"Baki kredit tidak mencukupi ({baki} unit).");
        var oleh = JejakAudit.Pelaku(user);
        var rujukan = "PND-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var catatan = RujukanEndpoints.Kosong(masuk.Catatan);
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO karbon.transaksi (syarikat_id, jenis, unit, rujukan, pihak_lawan, catatan, oleh) VALUES
                (@dari, 'PINDAH_KELUAR', -@Unit, @rujukan, @kepada, @catatan, @oleh),
                (@kepada, 'PINDAH_MASUK', @Unit, @rujukan, @dari, @catatan, @oleh)
            """, new { dari, kepada, masuk.Unit, rujukan, catatan, oleh }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAuditKarbon.KreditDipindah, rujukan, new { dari, kepada, masuk.Unit, catatan }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(new { rujukan });
    }

    private static async Task<IResult> Tebus(TebusKreditMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var sy = SyarikatTindakan(user, masuk.SyarikatId);
        if (sy is null) return Ralat("syarikatId", "Pilih syarikat.");
        if (masuk.Unit is < 1 or > 10_000_000) return Ralat("unit", "Bilangan unit mesti sekurang-kurangnya 1.");
        var tujuan = RujukanEndpoints.Kosong(masuk.Tujuan);
        if (tujuan is null || tujuan.Length > 500) return Ralat("tujuan", "Nyatakan tujuan penebusan (hingga 500 aksara).");
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        if (await conn.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT id FROM teras.syarikat WHERE id = @sy FOR UPDATE", new { sy }, tx, cancellationToken: ct)) is null)
            return Ralat("syarikatId", $"Syarikat {sy} tidak wujud.");
        var baki = await BakiAsync(conn, tx, sy, ct);
        if (baki < masuk.Unit) return Ralat("unit", $"Baki kredit tidak mencukupi ({baki} unit).");
        var rujukan = "TBS-" + DateTime.UtcNow.ToString("yyyyMMddHHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO karbon.transaksi (syarikat_id, jenis, unit, rujukan, catatan, oleh) VALUES (@sy, 'TEBUS', -@Unit, @rujukan, @tujuan, @oleh)
            """, new { sy, masuk.Unit, rujukan, tujuan, oleh = JejakAudit.Pelaku(user) }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAuditKarbon.KreditDitebus, rujukan, new { syarikat = sy, masuk.Unit, tujuan }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(new { rujukan });
    }
}
