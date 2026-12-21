using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Dapper;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Sistem;

namespace Pmhs.Api.Pentadbiran;

/// <summary>Headline figures for one period, for all companies or one.</summary>
public sealed class AngkaRingkasan
{
    public int Amaran { get; init; }
    public int AmaranKritikal { get; init; }
    public int Sos { get; init; }
    public int AduanBaru { get; init; }
    public int AduanTerbuka { get; init; }
    public int Kenderaan { get; init; }
    public int KenderaanSenyap { get; init; }
    public int PermitLuput { get; init; }
    public int PuspakomLuput { get; init; }
    public int PsvLuput { get; init; }
}

/// <summary>One record with a data gap. Rujukan is the vehicle number, driver id or company id.</summary>
public sealed record IsuData(string Rujukan, string? Nama, string? SyarikatId, string? Butiran);

public sealed record SenaraiIsu(string Kod, string Tajuk, string Penerangan, int Jumlah, IReadOnlyList<IsuData> Baris);

public sealed record LaporanKualiti(DateTimeOffset Dijana, string? SyarikatId, int JamSenyap, int HariDokumen, IReadOnlyList<SenaraiIsu> Senarai);

/// <summary>
/// Data quality (Pentadbiran &gt; Kualiti data) and the weekly summary figures. Gaps that make monitoring blind:
/// vehicles with no recent GPS, missing or expiring permits and PUSPAKOM, drivers never checked with the agencies or with
/// expiring PSV licences, drivers without a company, companies without vehicles. Thresholds are kualiti.* parameters.
/// Officers see every company; an operator sees only its own.
/// </summary>
public static class KualitiData
{
    public const string KunciJamSenyap = "kualiti.jam_senyap";
    public const string KunciHariDokumen = "kualiti.hari_dokumen";
    public const string KunciBarisSenarai = "kualiti.baris_senarai";

    public static IEndpointRouteBuilder MapKualitiData(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/kualiti-data", Laporan).RequireAuthorization(Polisi.PemantauanTelematik).WithTags("Kualiti data");
        return app;
    }

    private static async Task<IResult> Laporan(string? syarikat, ClaimsPrincipal user, NpgsqlDataSource db, TimeProvider masa, CancellationToken ct)
    {
        var sy = user.BolehLihatSemuaSyarikat() ? (string.IsNullOrWhiteSpace(syarikat) ? null : syarikat.Trim().ToUpperInvariant()) : user.SyarikatId();
        if (!user.BolehLihatSemuaSyarikat() && sy is null) return TypedResults.Forbid();
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await BinaAsync(conn, sy, masa.GetUtcNow(), ct));
    }

    internal static async Task<LaporanKualiti> BinaAsync(NpgsqlConnection conn, string? sy, DateTimeOffset kini, CancellationToken ct)
    {
        var t = await ParameterSistem.BacaAsync(conn, ct);
        var jam = t.GetValueOrDefault(KunciJamSenyap, 24);
        var hari = t.GetValueOrDefault(KunciHariDokumen, 30);
        var had = t.GetValueOrDefault(KunciBarisSenarai, 200);
        var hariIni = DateOnly.FromDateTime(kini.ToOffset(TimeSpan.FromHours(8)).DateTime);
        var p = new { sy, jam, akhir = hariIni.AddDays(hari), had, kini = kini.UtcDateTime };

        async Task<SenaraiIsu> Senarai(string kod, string tajuk, string penerangan, string sql)
        {
            // Each query selects rujukan, nama, syarikat_id, butiran plus count(*) OVER () AS jumlah.
            var baris = (await conn.QueryAsync<(string Rujukan, string? Nama, string? SyarikatId, string? Butiran, long Jumlah)>(
                new CommandDefinition(sql + " LIMIT @had", p, cancellationToken: ct))).ToList();
            return new SenaraiIsu(kod, tajuk, penerangan, baris.Count == 0 ? 0 : (int)baris[0].Jumlah,
                baris.Select(b => new IsuData(b.Rujukan, b.Nama, b.SyarikatId, b.Butiran)).ToList());
        }

        var senarai = new List<SenaraiIsu>
        {
            await Senarai("KENDERAAN_SENYAP", "Kenderaan tanpa isyarat GPS",
                $"Kenderaan aktif yang tidak menghantar kedudukan lebih {jam} jam, atau tidak pernah langsung. Semak peranti atau pautan penyedia telematik.", """
                SELECT k.no_pendaftaran, k.mod_kod, k.syarikat_id,
                       CASE WHEN s.masa IS NULL THEN 'Tiada kedudukan pernah diterima'
                            ELSE 'Kedudukan terakhir ' || to_char(s.masa AT TIME ZONE 'Asia/Kuala_Lumpur', 'DD/MM/YYYY HH24:MI') END,
                       count(*) OVER ()
                FROM teras.kenderaan k LEFT JOIN telematik.keadaan_kenderaan s ON s.no_pendaftaran = k.no_pendaftaran
                WHERE k.aktif AND (@sy::text IS NULL OR k.syarikat_id = @sy)
                  AND (s.masa IS NULL OR s.masa < @kini - make_interval(hours => @jam))
                ORDER BY s.masa NULLS FIRST, k.no_pendaftaran
                """),
            await Senarai("PERMIT", "Permit tiada atau akan tamat",
                $"Kenderaan aktif tanpa kategori atau no. permit, atau permit yang tamat dalam {hari} hari (atau sudah tamat).", """
                SELECT k.no_pendaftaran, k.mod_kod, k.syarikat_id,
                       CASE WHEN k.kategori_permit IS NULL THEN 'Tiada kategori permit'
                            WHEN k.no_permit IS NULL THEN 'Tiada no. permit'
                            WHEN k.permit_luput IS NULL THEN 'Tiada tarikh tamat permit'
                            ELSE 'Permit ' || k.no_permit || ' tamat ' || to_char(k.permit_luput, 'DD/MM/YYYY') END,
                       count(*) OVER ()
                FROM teras.kenderaan k
                WHERE k.aktif AND (@sy::text IS NULL OR k.syarikat_id = @sy)
                  AND (k.kategori_permit IS NULL OR k.no_permit IS NULL OR k.permit_luput IS NULL OR k.permit_luput <= @akhir)
                ORDER BY k.permit_luput NULLS FIRST, k.no_pendaftaran
                """),
            await Senarai("PUSPAKOM", "PUSPAKOM tiada, gagal atau akan tamat",
                $"Kenderaan aktif tanpa rekod PUSPAKOM, dengan keputusan GAGAL, atau tamat dalam {hari} hari.", """
                SELECT k.no_pendaftaran, k.mod_kod, k.syarikat_id,
                       CASE WHEN k.puspakom_luput IS NULL THEN 'Tiada rekod PUSPAKOM'
                            WHEN k.puspakom_keputusan = 'GAGAL' THEN 'Keputusan GAGAL'
                            ELSE 'Tamat ' || to_char(k.puspakom_luput, 'DD/MM/YYYY') END,
                       count(*) OVER ()
                FROM teras.kenderaan k
                WHERE k.aktif AND (@sy::text IS NULL OR k.syarikat_id = @sy)
                  AND (k.puspakom_luput IS NULL OR k.puspakom_keputusan = 'GAGAL' OR k.puspakom_luput <= @akhir)
                ORDER BY k.puspakom_luput NULLS FIRST, k.no_pendaftaran
                """),
            await Senarai("PEMANDU_BELUM_DISEMAK", "Pemandu belum disemak dengan agensi",
                "Pemandu aktif tanpa semakan lengkap JPJ, PDRM dan AADK. Pemandu baharu disemak oleh kerja latar SEGAR_AGENSI_PEMANDU.", """
                SELECT d.id::text, d.nama, d.syarikat_id,
                       CASE WHEN d.agensi_dicuba_pada IS NULL THEN 'Belum dicuba'
                            ELSE 'Cubaan terakhir ' || to_char(d.agensi_dicuba_pada AT TIME ZONE 'Asia/Kuala_Lumpur', 'DD/MM/YYYY HH24:MI') END,
                       count(*) OVER ()
                FROM pemandu.pemandu d
                WHERE d.status = 'AKTIF' AND d.agensi_disemak_pada IS NULL AND (@sy::text IS NULL OR d.syarikat_id = @sy)
                ORDER BY d.dicipta_pada
                """),
            await Senarai("PSV", "Lesen PSV tiada atau akan tamat",
                $"Pemandu aktif yang sudah disemak tetapi tiada lesen PSV sah, atau lesen PSV tamat dalam {hari} hari.", """
                SELECT d.id::text, d.nama, d.syarikat_id,
                       CASE WHEN l.pemandu_id IS NULL THEN 'Tiada lesen PSV'
                            WHEN l.status <> 'SAH' THEN 'Status lesen ' || l.status
                            ELSE 'Tamat ' || to_char(l.tarikh_luput, 'DD/MM/YYYY') END,
                       count(*) OVER ()
                FROM pemandu.pemandu d
                LEFT JOIN LATERAL (SELECT * FROM pemandu.lesen x WHERE x.pemandu_id = d.id AND x.jenis = 'PSV'
                                   ORDER BY x.tarikh_luput DESC NULLS LAST LIMIT 1) l ON true
                WHERE d.status = 'AKTIF' AND d.agensi_disemak_pada IS NOT NULL AND (@sy::text IS NULL OR d.syarikat_id = @sy)
                  AND (l.pemandu_id IS NULL OR l.status <> 'SAH' OR l.tarikh_luput <= @akhir)
                ORDER BY l.tarikh_luput NULLS FIRST, d.nama
                """),
            await Senarai("PEMANDU_TANPA_SYARIKAT", "Pemandu aktif tanpa syarikat",
                "Pemandu berstatus aktif yang tidak berdaftar dengan mana-mana syarikat pengendali.", """
                SELECT d.id::text, d.nama, d.syarikat_id, coalesce('Tel. ' || d.no_telefon, 'Tiada no. telefon'), count(*) OVER ()
                FROM pemandu.pemandu d
                WHERE d.status = 'AKTIF' AND d.syarikat_id IS NULL AND @sy::text IS NULL
                ORDER BY d.nama
                """),
            await Senarai("SYARIKAT_TANPA_KENDERAAN", "Syarikat aktif tanpa kenderaan",
                "Syarikat aktif tanpa sebarang kenderaan aktif berdaftar.", """
                SELECT s.id, s.nama, s.id, coalesce('Lesen ' || s.no_lesen, 'Tiada no. lesen'), count(*) OVER ()
                FROM teras.syarikat s
                WHERE s.aktif AND (@sy::text IS NULL OR s.id = @sy)
                  AND NOT EXISTS (SELECT 1 FROM teras.kenderaan k WHERE k.syarikat_id = s.id AND k.aktif)
                ORDER BY s.id
                """),
        };
        return new LaporanKualiti(kini, sy, jam, hari, senarai);
    }

    /// <summary>Figures for the weekly summary: events in [mula, tamat) and the state at <paramref name="kini"/>.</summary>
    internal static async Task<AngkaRingkasan> AngkaAsync(NpgsqlConnection conn, string? sy, DateTimeOffset mula, DateTimeOffset tamat,
        DateTimeOffset kini, int jam, int hari, CancellationToken ct)
    {
        var akhir = DateOnly.FromDateTime(kini.ToOffset(TimeSpan.FromHours(8)).DateTime).AddDays(hari);
        return await conn.QuerySingleAsync<AngkaRingkasan>(new CommandDefinition("""
            SELECT
              (SELECT count(*)::int FROM telematik.amaran a WHERE a.masa >= @mula AND a.masa < @tamat AND (@sy::text IS NULL OR a.syarikat_id = @sy)) AS Amaran,
              (SELECT count(*)::int FROM telematik.amaran a WHERE a.masa >= @mula AND a.masa < @tamat AND a.tahap = 'KRITIKAL'
                  AND (@sy::text IS NULL OR a.syarikat_id = @sy)) AS AmaranKritikal,
              (SELECT count(*)::int FROM apl.sos s WHERE s.masa_klien >= @mula AND s.masa_klien < @tamat AND (@sy::text IS NULL OR s.syarikat_id = @sy)) AS Sos,
              (SELECT count(*)::int FROM pemandu.aduan d WHERE d.dicipta_pada >= @mula AND d.dicipta_pada < @tamat AND (@sy::text IS NULL OR d.syarikat_id = @sy)) AS AduanBaru,
              (SELECT count(*)::int FROM pemandu.aduan d WHERE d.status IN ('BARU', 'DALAM_SIASATAN') AND (@sy::text IS NULL OR d.syarikat_id = @sy)) AS AduanTerbuka,
              (SELECT count(*)::int FROM teras.kenderaan k WHERE k.aktif AND (@sy::text IS NULL OR k.syarikat_id = @sy)) AS Kenderaan,
              (SELECT count(*)::int FROM teras.kenderaan k LEFT JOIN telematik.keadaan_kenderaan s ON s.no_pendaftaran = k.no_pendaftaran
                  WHERE k.aktif AND (@sy::text IS NULL OR k.syarikat_id = @sy) AND (s.masa IS NULL OR s.masa < @kini - make_interval(hours => @jam))) AS KenderaanSenyap,
              (SELECT count(*)::int FROM teras.kenderaan k WHERE k.aktif AND k.permit_luput <= @akhir AND (@sy::text IS NULL OR k.syarikat_id = @sy)) AS PermitLuput,
              (SELECT count(*)::int FROM teras.kenderaan k WHERE k.aktif AND k.puspakom_luput <= @akhir AND (@sy::text IS NULL OR k.syarikat_id = @sy)) AS PuspakomLuput,
              (SELECT count(DISTINCT d.id)::int FROM pemandu.pemandu d JOIN pemandu.lesen l ON l.pemandu_id = d.id AND l.jenis = 'PSV'
                  WHERE d.status = 'AKTIF' AND l.tarikh_luput <= @akhir AND (@sy::text IS NULL OR d.syarikat_id = @sy)) AS PsvLuput
            """, new { sy, mula = mula.UtcDateTime, tamat = tamat.UtcDateTime, kini = kini.UtcDateTime, jam, akhir }, cancellationToken: ct));
    }
}

/// <summary>
/// Weekly summary: on ringkasan.hari at or after ringkasan.jam (Malaysia time) it sends RINGKASAN_MINGGUAN to APAD roles
/// and RINGKASAN_SYARIKAT to each company with active vehicles, covering the 7 days before that day. The notification
/// key (type, company, week) stops a second copy after a restart; e-mail follows the rule's "E-mel" box.
/// </summary>
public sealed class PenjanaRingkasan(NpgsqlDataSource db, ILogger<PenjanaRingkasan> log)
{
    private static readonly TimeSpan Myt = TimeSpan.FromHours(8);

    /// <summary>Returns how many notifications were created (0 when it is not time yet, or already sent).</summary>
    public async Task<int> JalankanAsync(DateTimeOffset kini, bool paksa, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var t = await ParameterSistem.BacaAsync(conn, ct);
        if (!paksa && t.GetValueOrDefault("ringkasan.aktif", 1) == 0) return 0;
        var tempatan = kini.ToOffset(Myt);
        var hariMinggu = tempatan.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)tempatan.DayOfWeek;
        if (!paksa && (hariMinggu != t.GetValueOrDefault("ringkasan.hari", 1) || tempatan.Hour < t.GetValueOrDefault("ringkasan.jam", 8))) return 0;

        var tamat = new DateTimeOffset(tempatan.Date, Myt);
        var mula = tamat.AddDays(-7);
        var minggu = string.Create(CultureInfo.InvariantCulture, $"{ISOWeek.GetYear(tamat.Date)}-W{ISOWeek.GetWeekOfYear(tamat.Date):00}:{tamat:yyyyMMdd}");
        var tempoh = string.Create(CultureInfo.InvariantCulture, $"{mula:dd/MM/yyyy} - {tamat.AddDays(-1):dd/MM/yyyy}");
        var jam = t.GetValueOrDefault(KualitiData.KunciJamSenyap, 24);
        var hari = t.GetValueOrDefault(KualitiData.KunciHariDokumen, 30);

        var dicipta = 0;
        var semua = await KualitiData.AngkaAsync(conn, null, mula, tamat, kini, jam, hari, ct);
        dicipta += await CiptaAsync(conn, "RINGKASAN_MINGGUAN", null, null, semua, tempoh, jam, hari, $"RINGKASAN_MINGGUAN:{minggu}", ct);

        var syarikat = await conn.QueryAsync<(string Id, string Nama)>(new CommandDefinition("""
            SELECT s.id, s.nama FROM teras.syarikat s
            WHERE s.aktif AND EXISTS (SELECT 1 FROM teras.kenderaan k WHERE k.syarikat_id = s.id AND k.aktif) ORDER BY s.id
            """, cancellationToken: ct));
        foreach (var (id, nama) in syarikat)
        {
            var a = await KualitiData.AngkaAsync(conn, id, mula, tamat, kini, jam, hari, ct);
            dicipta += await CiptaAsync(conn, "RINGKASAN_SYARIKAT", id, nama, a, tempoh, jam, hari, $"RINGKASAN_SYARIKAT:{id}:{minggu}", ct);
        }
        if (dicipta > 0) log.LogInformation("Ringkasan mingguan {Tempoh}: {Bilangan} notifikasi", tempoh, dicipta);
        return dicipta;
    }

    private static async Task<int> CiptaAsync(NpgsqlConnection conn, string jenis, string? syarikatId, string? nama, AngkaRingkasan a,
        string tempoh, int jam, int hari, string kunci, CancellationToken ct)
    {
        var nilai = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["syarikat"] = nama ?? syarikatId,
            ["tempoh"] = tempoh,
            ["amaran"] = a.Amaran,
            ["amaran_kritikal"] = a.AmaranKritikal,
            ["sos"] = a.Sos,
            ["aduan_baru"] = a.AduanBaru,
            ["aduan_terbuka"] = a.AduanTerbuka,
            ["kenderaan"] = a.Kenderaan,
            ["kenderaan_senyap"] = a.KenderaanSenyap,
            ["jam_senyap"] = jam,
            ["permit_luput"] = a.PermitLuput,
            ["puspakom_luput"] = a.PuspakomLuput,
            ["psv_luput"] = a.PsvLuput,
            ["hari_dokumen"] = hari,
        });
        var id = await conn.ExecuteScalarAsync<long?>(new CommandDefinition(
            "SELECT notifikasi.cipta(@jenis, @syarikatId, NULL, @nilai::jsonb, NULL, 'ringkasan', @kunci)",
            new { jenis, syarikatId, nilai, kunci }, cancellationToken: ct));
        return id is null ? 0 : 1;
    }
}

/// <summary>Checks every 15 minutes whether the weekly summary is due. Off with deployment setting Ringkasan:Aktif = false.</summary>
public sealed class PerkhidmatanRingkasan(PenjanaRingkasan penjana, TimeProvider masa, PencatatKerja kerja, IConfiguration config) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("Ringkasan:Aktif", true)) return;
        while (!stoppingToken.IsCancellationRequested)
        {
            await kerja.JalankanAsync("RINGKASAN_MINGGUAN", ct => penjana.JalankanAsync(masa.GetUtcNow(), false, ct), stoppingToken);
            await Task.Delay(TimeSpan.FromMinutes(15), stoppingToken);
        }
    }
}
