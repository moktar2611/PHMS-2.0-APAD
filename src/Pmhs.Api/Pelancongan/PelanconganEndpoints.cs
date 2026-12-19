using System.Security.Claims;
using Dapper;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Bas;
using Pmhs.Api.Integrasi;
using Pmhs.Api.PapanPemuka;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Pelancongan;

// ---------------------------------------------------------------------------------------------
// MOTAC connector (SF-API). The proposal lists MOTAC "Lesen perniagaan pelancongan TOBTAB kenderaan pelancongan"
// over REST/SOAP. APAD has no interface spec or access yet, so only a STUB exists.
// ---------------------------------------------------------------------------------------------

/// <summary>A TOBTAB licence as MOTAC reports it. Status: SAH, TAMAT, DIGANTUNG.</summary>
public sealed record LesenTobtabMotac(string Status, string? NamaPemegang, DateOnly? TarikhLuput);

public sealed record NotifikasiMotac(string NoLesenTobtab, string NoPendaftaran, string NamaSyarikat, string Mesej);

public interface IMotac : ISambunganAgensi
{
    /// <summary>Null when MOTAC has no such licence.</summary>
    Task<LesenTobtabMotac?> SemakLesenAsync(string noLesen, CancellationToken ct);

    /// <summary>Forwards an APAD notice about a tourism vehicle; returns MOTAC's reference.</summary>
    Task<string> HantarNotifikasiAsync(NotifikasiMotac notifikasi, CancellationToken ct);
}

/// <summary>
/// STUB. Deterministic from the licence number's last digit: 0 = no record, 1 = expired, 2 = suspended, otherwise valid
/// for 60 × digit days. GUESS: TOBTAB licences are per company (KPK/LN numbers), not per vehicle.
/// </summary>
public sealed class StubMotac(TetapanIntegrasi t) : StubAgensi(t), IMotac
{
    public override string Kod => "MOTAC";

    public override string Nama => "MOTAC (lesen TOBTAB)";

    public Task<LesenTobtabMotac?> SemakLesenAsync(string noLesen, CancellationToken ct)
    {
        GagalJikaDiminta();
        var akhir = noLesen.LastOrDefault(char.IsDigit);
        var d = akhir == default ? 5 : akhir - '0';
        LesenTobtabMotac? l = d switch
        {
            0 => null,
            1 => new("TAMAT", "Pemegang lesen (stub)", Hari(-15)),
            2 => new("DIGANTUNG", "Pemegang lesen (stub)", Hari(200)),
            _ => new("SAH", "Pemegang lesen (stub)", Hari(60 * d)),
        };
        return Task.FromResult(l);
    }

    public Task<string> HantarNotifikasiAsync(NotifikasiMotac notifikasi, CancellationToken ct)
    {
        GagalJikaDiminta();
        return Task.FromResult($"MOTAC-STUB-{DateTime.UtcNow:yyyyMMddHHmmss}-{notifikasi.NoPendaftaran}");
    }
}

/// <summary>Refreshes TOBTAB status from MOTAC. Failures leave the last known status and are logged in integrasi.log_panggilan.</summary>
public sealed class PenyemakTobtab(NpgsqlDataSource db, IMotac motac, PencatatIntegrasi pencatat)
{
    /// <param name="syarikat">One company, or null for all.</param>
    /// <param name="lapukJam">Only licences last checked more than this many hours ago (null = all).</param>
    public async Task<(int Disemak, IReadOnlyList<string> Gagal)> SemakAsync(string? syarikat, int? lapukJam, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var senarai = (await conn.QueryAsync<(string Syarikat, string NoLesen)>(new CommandDefinition("""
            SELECT syarikat_id, no_lesen FROM pelancongan.lesen_tobtab
            WHERE (@syarikat::text IS NULL OR syarikat_id = @syarikat)
              AND (@lapukJam::int IS NULL OR disemak_pada IS NULL OR disemak_pada < now() - make_interval(hours => @lapukJam))
            ORDER BY syarikat_id
            """, new { syarikat, lapukJam }, cancellationToken: ct))).ToList();
        var gagal = new List<string>();
        var n = 0;
        foreach (var (s, no) in senarai)
        {
            LesenTobtabMotac? l;
            try
            {
                l = await pencatat.PanggilAsync(motac.Kod, "semak-lesen-tobtab", null, c => motac.SemakLesenAsync(no, c), ct);
            }
            catch (AgensiTidakTersediaException)
            {
                gagal.Add(s);
                continue;
            }
            await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE pelancongan.lesen_tobtab SET status = @Status, nama_pemegang = @Nama, tarikh_luput = @Luput, disemak_pada = now()
                WHERE syarikat_id = @s AND no_lesen = @no
                """, new { s, no, Status = l?.Status ?? "TIADA_REKOD", Nama = l?.NamaPemegang, Luput = l?.TarikhLuput }, cancellationToken: ct));
            n++;
        }
        return (n, gagal);
    }
}

/// <summary>Hourly pass that re-checks licences older than pel.semak_tobtab_jam (off with Pelancongan:SemakTobtabAktif=false).</summary>
public sealed class PerkhidmatanTobtab(PenyemakTobtab penyemak, NpgsqlDataSource db, IConfiguration config, ILogger<PerkhidmatanTobtab> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("Pelancongan:SemakTobtabAktif", true)) return;
        using var pemasa = new PeriodicTimer(TimeSpan.FromHours(1));
        do
        {
            try
            {
                await using var conn = await db.OpenConnectionAsync(stoppingToken);
                var jam = (await ParameterSistem.BacaAsync(conn, stoppingToken)).GetValueOrDefault(KunciParameterPel.SemakTobtabJam, 24);
                var (n, gagal) = await penyemak.SemakAsync(null, jam, stoppingToken);
                if (n + gagal.Count > 0) log.LogInformation("Semakan TOBTAB: {N} disemak, {Gagal} gagal", n, gagal.Count);
            }
            catch (NpgsqlException e)
            {
                log.LogWarning(e, "Semakan TOBTAB berkala gagal");
            }
        }
        while (await pemasa.WaitForNextTickAsync(stoppingToken));
    }
}

public sealed record KenderaanPelancongan
{
    public string NoPendaftaran { get; init; } = "";
    public string Kelas { get; init; } = "";               // permit category code in group PELANCONGAN (e.g. BP, TPP)
    public string? NamaKelas { get; init; }
    public string SyarikatId { get; init; } = "";
    public string? NamaSyarikat { get; init; }
    public string? NoLesenTobtab { get; init; }
    public string StatusTobtab { get; init; } = "";        // SAH, TAMAT, DIGANTUNG, TIADA_REKOD, BELUM_DISEMAK, BELUM_DIDAFTAR
    public DateOnly? TobtabLuput { get; init; }
    public Guid? PemanduId { get; init; }
    public string? NamaPemandu { get; init; }
    public string? StatusPsv { get; init; }
    public DateOnly? PsvLuput { get; init; }
    public double? Latitud { get; init; }
    public double? Longitud { get; init; }
    public double? KelajuanKmj { get; init; }
    public DateTimeOffset? MasaKedudukan { get; init; }
    public string StatusGps { get; init; } = "";           // AKTIF, TIDAK_AKTIF, TIADA
    public string? NoPermit { get; init; }
    public DateOnly? PermitLuput { get; init; }
    public string StatusPermit { get; init; } = "";
    public DateOnly? PuspakomLuput { get; init; }
    public string StatusPuspakom { get; init; } = "";
    public int AmaranHariIni { get; init; }
    public string? AmaranTerakhirJenis { get; init; }
    public string? AmaranTerakhirMesej { get; init; }
    public long? AmaranTerakhirId { get; init; }
}

public sealed record KelasBilangan(string Kod, string Nama, int Bilangan);

/// <summary>IkutKelas: every PELANCONGAN permit category with its vehicle count (zero included, for the class filter).</summary>
public sealed record RingkasanPelancongan(int Jumlah, IReadOnlyList<KelasBilangan> IkutKelas, int GpsAktif, double? PeratusGpsAktif, int TobtabSah, double? PeratusTobtabSah,
    int AmaranHariIni, int KenderaanBeramaran);

public sealed record LesenTobtab
{
    public string SyarikatId { get; init; } = "";
    public string? NamaSyarikat { get; init; }
    public int BilanganKenderaan { get; init; }
    public string? NoLesen { get; init; }
    public string Status { get; init; } = "";
    public string? NamaPemegang { get; init; }
    public DateOnly? TarikhLuput { get; init; }
    public DateTimeOffset? DisemakPada { get; init; }
    public string? DikemasKiniOleh { get; init; }
}

public sealed record LesenTobtabMasuk(string NoLesen);

public sealed record Notifikasi
{
    public long Id { get; init; }
    public string NoPendaftaran { get; init; } = "";
    public string SyarikatId { get; init; } = "";
    public string? NamaSyarikat { get; init; }
    public string Sasaran { get; init; } = "";
    public string Mesej { get; init; } = "";
    public long? AmaranId { get; init; }
    public string? RujukanLuar { get; init; }
    public string DihantarOleh { get; init; } = "";
    public DateTimeOffset DihantarPada { get; init; }
    public string? DiakuiOleh { get; init; }
    public DateTimeOffset? DiakuiPada { get; init; }
}

/// <summary>Sasaran: PENGENDALI (operator sees it in the portal) or MOTAC (sent through the connector).</summary>
public sealed record NotifikasiMasuk(string NoPendaftaran, string Sasaran, string Mesej, long? AmaranId = null);

/// <summary>
/// Mod Kenderaan Pelancongan (SF-PEL): the tourism vehicle repository (BP bas persiaran, TPP teksi / kereta sewa
/// pelancongan) with live GPS, driver and PSV, APAD permit, PUSPAKOM, TOBTAB licence and today's alerts; TOBTAB licence
/// management with MOTAC checks; and notices to operators or MOTAC. Speeding, fatigue and leaving a permit zone come
/// from the Telematik Berpusat trigger engine (PERMIT zones for modes BAS_PERSIARAN / KERETA_PELANCONGAN).
/// </summary>
public static class PelanconganEndpoints
{
    public static IEndpointRouteBuilder MapPelancongan(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/pelancongan").WithTags("Mod Pelancongan");
        var baca = g.MapGroup("").RequireAuthorization(Polisi.PemantauanTelematik);
        baca.MapGet("/kenderaan", SenaraiKenderaan);
        baca.MapGet("/tobtab", SenaraiTobtab);
        baca.MapGet("/notifikasi", SenaraiNotifikasi);

        var urus = g.MapGroup("").RequireAuthorization(Polisi.UrusPelancongan);
        urus.MapPut("/tobtab/{syarikat}", SimpanTobtab);
        urus.MapPost("/tobtab/semak", SemakTobtab);
        urus.MapPost("/notifikasi", HantarNotifikasi);

        g.MapPost("/notifikasi/{id:long}/akui", AkuiNotifikasi).RequireAuthorization(Polisi.Pengendali);
        return app;
    }

    /// <summary>
    /// Tourism vehicles (alias k): a permit category in group PELANCONGAN, or no category yet and a mode that has a
    /// PELANCONGAN category. Categories and groups are master data (Pentadbiran > Mod & kategori permit), not code.
    /// </summary>
    public const string SyaratPelancongan = """
        (k.kategori_permit IN (SELECT kod FROM teras.kategori_permit WHERE kumpulan = 'PELANCONGAN')
         OR (k.kategori_permit IS NULL AND k.mod_kod IN (SELECT mod_kod FROM teras.kategori_permit WHERE kumpulan = 'PELANCONGAN')))
        """;

    /// <summary>The vehicle's tourism class (alias k): its category, or the first PELANCONGAN category of its mode.</summary>
    private const string KelasPelancongan = """
        COALESCE(k.kategori_permit, (SELECT min(kp.kod) FROM teras.kategori_permit kp WHERE kp.kumpulan = 'PELANCONGAN' AND kp.mod_kod = k.mod_kod))
        """;

    private static async Task<IResult> SenaraiKenderaan(string? syarikat, string? kelas, string? tobtab, string? gps, bool? amaran, string? carian,
        ClaimsPrincipal user, NpgsqlDataSource db, TimeProvider masa, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, syarikat, out var skop)) return TypedResults.Forbid();
        await using var conn = await db.OpenConnectionAsync(ct);
        var p = await ParameterSistem.BacaAsync(conn, ct);
        var minitAktif = p.GetValueOrDefault(KunciParameter.MinitAktif, 15);
        var hariAmaran = p.GetValueOrDefault(KunciParameterBas.HariAmaranTamat, 30);
        var kini = masa.GetUtcNow();
        var hari = PenilaiOperasi.TarikhTempatan(kini);
        var mulaHari = new DateTimeOffset(hari.ToDateTime(TimeOnly.MinValue), PenilaiOperasi.OffsetMalaysia);

        var semua = (await conn.QueryAsync<KenderaanPelancongan>(new CommandDefinition($"""
            WITH k AS (
                SELECT k.* FROM teras.kenderaan k
                WHERE k.aktif AND {SyaratPelancongan} AND (@Skop::text IS NULL OR k.syarikat_id = @Skop)
            ), terkini AS (
                SELECT DISTINCT ON (d.no_pendaftaran) d.no_pendaftaran, d.masa, ST_Y(d.lokasi::geometry) AS lat, ST_X(d.lokasi::geometry) AS lon, d.kelajuan_kmj
                FROM telematik.kedudukan d JOIN k ON k.no_pendaftaran = d.no_pendaftaran
                WHERE d.masa > @Kini - INTERVAL '1 day' AND d.masa <= @Kini + INTERVAL '5 minutes'
                ORDER BY d.no_pendaftaran, d.masa DESC
            )
            SELECT k.no_pendaftaran AS NoPendaftaran,
                   {KelasPelancongan} AS Kelas, (SELECT kp.nama FROM teras.kategori_permit kp WHERE kp.kod = {KelasPelancongan}) AS NamaKelas,
                   k.syarikat_id AS SyarikatId, s.nama AS NamaSyarikat, t.no_lesen AS NoLesenTobtab,
                   CASE WHEN t.syarikat_id IS NULL THEN 'BELUM_DIDAFTAR'
                        WHEN t.status = 'SAH' AND t.tarikh_luput < @Hari THEN 'TAMAT' ELSE t.status END AS StatusTobtab,
                   t.tarikh_luput AS TobtabLuput,
                   pm.id AS PemanduId, pm.nama AS NamaPemandu, psv.status AS StatusPsv, psv.tarikh_luput AS PsvLuput,
                   tk.lat AS Latitud, tk.lon AS Longitud, tk.kelajuan_kmj::float8 AS KelajuanKmj, tk.masa AS MasaKedudukan,
                   CASE WHEN tk.masa IS NULL THEN 'TIADA' WHEN tk.masa > @Kini - make_interval(mins => @MinitAktif) THEN 'AKTIF' ELSE 'TIDAK_AKTIF' END AS StatusGps,
                   k.no_permit AS NoPermit, k.permit_luput AS PermitLuput,
                   CASE WHEN k.permit_luput IS NULL THEN 'TIADA_REKOD' WHEN k.permit_luput < @Hari THEN 'TAMAT'
                        WHEN k.permit_luput < @Hari + @HariAmaran THEN 'HAMPIR_TAMAT' ELSE 'SAH' END AS StatusPermit,
                   k.puspakom_luput AS PuspakomLuput,
                   CASE WHEN k.puspakom_keputusan = 'GAGAL' THEN 'GAGAL' WHEN k.puspakom_luput IS NULL THEN 'TIADA_REKOD'
                        WHEN k.puspakom_luput < @Hari THEN 'TAMAT' WHEN k.puspakom_luput < @Hari + @HariAmaran THEN 'HAMPIR_TAMAT' ELSE 'SAH' END AS StatusPuspakom,
                   COALESCE(a.bilangan, 0) AS AmaranHariIni, a.jenis AS AmaranTerakhirJenis, a.mesej AS AmaranTerakhirMesej, a.id AS AmaranTerakhirId
            FROM k
            JOIN teras.syarikat s ON s.id = k.syarikat_id
            LEFT JOIN pelancongan.lesen_tobtab t ON t.syarikat_id = k.syarikat_id
            LEFT JOIN pemandu.penugasan pg ON pg.no_pendaftaran = k.no_pendaftaran AND pg.tamat IS NULL
            LEFT JOIN pemandu.pemandu pm ON pm.id = pg.pemandu_id
            LEFT JOIN LATERAL (SELECT l.status, l.tarikh_luput FROM pemandu.lesen l WHERE l.pemandu_id = pm.id AND l.jenis = 'PSV'
                               ORDER BY l.tarikh_luput DESC NULLS LAST LIMIT 1) psv ON true
            LEFT JOIN terkini tk ON tk.no_pendaftaran = k.no_pendaftaran
            LEFT JOIN LATERAL (SELECT x.id, x.jenis, x.mesej, count(*) OVER ()::int AS bilangan FROM telematik.amaran x
                               WHERE x.no_pendaftaran = k.no_pendaftaran AND x.masa >= @MulaHari
                               ORDER BY x.masa DESC LIMIT 1) a ON true
            ORDER BY COALESCE(a.bilangan, 0) DESC, k.no_pendaftaran
            LIMIT 5000
            """, new { Skop = skop, Kini = kini.UtcDateTime, Hari = hari, HariAmaran = hariAmaran, MinitAktif = minitAktif, MulaHari = mulaHari.UtcDateTime },
            cancellationToken: ct))).ToList();

        var gpsAktif = semua.Count(k => k.StatusGps == "AKTIF");
        var tobtabSah = semua.Count(k => k.StatusTobtab == "SAH");
        var kelasSemua = await conn.QueryAsync<(string Kod, string Nama)>(new CommandDefinition(
            "SELECT kod, nama FROM teras.kategori_permit WHERE kumpulan = 'PELANCONGAN' ORDER BY kod", cancellationToken: ct));
        var ikutKelas = kelasSemua.Select(x => new KelasBilangan(x.Kod, x.Nama, semua.Count(k => k.Kelas == x.Kod))).ToList();
        var ringkasan = new RingkasanPelancongan(semua.Count, ikutKelas,
            gpsAktif, Peratus(gpsAktif, semua.Count), tobtabSah, Peratus(tobtabSah, semua.Count),
            semua.Sum(k => k.AmaranHariIni), semua.Count(k => k.AmaranHariIni > 0));

        var c = RujukanEndpoints.Kosong(carian)?.ToUpperInvariant();
        var tapis = semua.Where(k =>
            (RujukanEndpoints.Kosong(kelas) is not { } kl || k.Kelas.Equals(kl, StringComparison.OrdinalIgnoreCase))
            && (RujukanEndpoints.Kosong(tobtab) is not { } tb || (tb.Equals("TIDAK_SAH", StringComparison.OrdinalIgnoreCase) ? k.StatusTobtab != "SAH" : k.StatusTobtab.Equals(tb, StringComparison.OrdinalIgnoreCase)))
            && (RujukanEndpoints.Kosong(gps) is not { } gp || k.StatusGps.Equals(gp, StringComparison.OrdinalIgnoreCase))
            && (amaran != true || k.AmaranHariIni > 0)
            && (c is null || k.NoPendaftaran.Contains(c, StringComparison.Ordinal) || k.SyarikatId.Contains(c, StringComparison.Ordinal)
                || (k.NamaSyarikat?.Contains(c, StringComparison.OrdinalIgnoreCase) ?? false) || (k.NamaPemandu?.Contains(c, StringComparison.OrdinalIgnoreCase) ?? false)))
            .ToList();
        return TypedResults.Ok(new { ringkasan, kenderaan = tapis });

        static double? Peratus(int n, int d) => d == 0 ? null : Math.Round(100.0 * n / d, 1);
    }

    // ------------------------------------------------------------------ TOBTAB

    private static async Task<IResult> SenaraiTobtab(string? syarikat, ClaimsPrincipal user, NpgsqlDataSource db, TimeProvider masa, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, syarikat, out var skop)) return TypedResults.Forbid();
        await using var conn = await db.OpenConnectionAsync(ct);
        var hari = PenilaiOperasi.TarikhTempatan(masa.GetUtcNow());
        return TypedResults.Ok(await conn.QueryAsync<LesenTobtab>(new CommandDefinition($"""
            WITH kiraan AS (
                SELECT k.syarikat_id, count(*)::int AS n FROM teras.kenderaan k WHERE k.aktif AND {SyaratPelancongan} GROUP BY k.syarikat_id
            )
            SELECT s.id AS SyarikatId, s.nama AS NamaSyarikat, COALESCE(kiraan.n, 0) AS BilanganKenderaan, t.no_lesen AS NoLesen,
                   CASE WHEN t.syarikat_id IS NULL THEN 'BELUM_DIDAFTAR' WHEN t.status = 'SAH' AND t.tarikh_luput < @hari THEN 'TAMAT' ELSE t.status END AS Status,
                   t.nama_pemegang AS NamaPemegang, t.tarikh_luput AS TarikhLuput, t.disemak_pada AS DisemakPada, t.dikemas_kini_oleh AS DikemasKiniOleh
            FROM teras.syarikat s
            LEFT JOIN kiraan ON kiraan.syarikat_id = s.id
            LEFT JOIN pelancongan.lesen_tobtab t ON t.syarikat_id = s.id
            WHERE (kiraan.n > 0 OR t.syarikat_id IS NOT NULL OR @Skop::text IS NOT NULL) AND (@Skop::text IS NULL OR s.id = @Skop)
            ORDER BY s.id
            """, new { Skop = skop, hari }, cancellationToken: ct)));
    }

    /// <summary>Records the company's TOBTAB licence number and checks it with MOTAC straight away.</summary>
    private static async Task<IResult> SimpanTobtab(string syarikat, LesenTobtabMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db,
        PenyemakTobtab penyemak, JejakAudit audit, CancellationToken ct)
    {
        syarikat = RujukanEndpoints.NormalkanIdSyarikat(syarikat);
        var no = (masuk.NoLesen ?? "").Trim().ToUpperInvariant();
        if (!System.Text.RegularExpressions.Regex.IsMatch(no, "^[A-Z0-9/ .-]{3,32}$"))
            return BasEndpoints.Ralat("noLesen", "No. lesen TOBTAB mesti 3 hingga 32 aksara (huruf, nombor, / . -).");
        await using (var conn = await db.OpenConnectionAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            if (!await conn.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS (SELECT 1 FROM teras.syarikat WHERE id = @syarikat)", new { syarikat }, tx, cancellationToken: ct)))
                return TypedResults.NotFound();
            var sebelum = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
                "SELECT no_lesen FROM pelancongan.lesen_tobtab WHERE syarikat_id = @syarikat", new { syarikat }, tx, cancellationToken: ct));
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO pelancongan.lesen_tobtab (syarikat_id, no_lesen, dikemas_kini_oleh) VALUES (@syarikat, @no, @oleh)
                ON CONFLICT (syarikat_id) DO UPDATE SET no_lesen = EXCLUDED.no_lesen, dikemas_kini_oleh = EXCLUDED.dikemas_kini_oleh, dikemas_kini_pada = now(),
                    status = CASE WHEN pelancongan.lesen_tobtab.no_lesen = EXCLUDED.no_lesen THEN pelancongan.lesen_tobtab.status ELSE 'BELUM_DISEMAK' END,
                    disemak_pada = CASE WHEN pelancongan.lesen_tobtab.no_lesen = EXCLUDED.no_lesen THEN pelancongan.lesen_tobtab.disemak_pada END
                """, new { syarikat, no, oleh = JejakAudit.Pelaku(user) }, tx, cancellationToken: ct));
            await audit.RekodAsync(TindakanAuditPel.LesenTobtabDisimpan, syarikat, new { sebelum, selepas = no }, ct, conn, tx);
            await tx.CommitAsync(ct);
        }
        var (_, gagal) = await penyemak.SemakAsync(syarikat, null, ct);
        return TypedResults.Ok(new { motacTersedia = gagal.Count == 0 });
    }

    private static async Task<IResult> SemakTobtab(string? syarikat, PenyemakTobtab penyemak, JejakAudit audit, CancellationToken ct)
    {
        var s = RujukanEndpoints.Kosong(syarikat) is { } x ? RujukanEndpoints.NormalkanIdSyarikat(x) : null;
        var (n, gagal) = await penyemak.SemakAsync(s, null, ct);
        await audit.RekodAsync(TindakanAuditPel.SemakanTobtab, s, new { disemak = n, gagal }, ct);
        return TypedResults.Ok(new { disemak = n, gagal });
    }

    // ------------------------------------------------------------------ notices

    private static async Task<IResult> SenaraiNotifikasi(string? syarikat, bool? semua, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, syarikat, out var skop)) return TypedResults.Forbid();
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<Notifikasi>(new CommandDefinition("""
            SELECT n.id AS Id, n.no_pendaftaran AS NoPendaftaran, n.syarikat_id AS SyarikatId, s.nama AS NamaSyarikat, n.sasaran AS Sasaran,
                   n.mesej AS Mesej, n.amaran_id AS AmaranId, n.rujukan_luar AS RujukanLuar, n.dihantar_oleh AS DihantarOleh,
                   n.dihantar_pada AS DihantarPada, n.diakui_oleh AS DiakuiOleh, n.diakui_pada AS DiakuiPada
            FROM pelancongan.notifikasi n JOIN teras.syarikat s ON s.id = n.syarikat_id
            WHERE (@Skop::text IS NULL OR n.syarikat_id = @Skop)
              AND (@Semua OR (n.sasaran = 'PENGENDALI' AND n.diakui_pada IS NULL) OR n.dihantar_pada > now() - INTERVAL '7 days')
            ORDER BY n.dihantar_pada DESC LIMIT 500
            """, new { Skop = skop, Semua = semua == true }, cancellationToken: ct)));
    }

    private static async Task<IResult> HantarNotifikasi(NotifikasiMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, IMotac motac,
        PencatatIntegrasi pencatat, JejakAudit audit, CancellationToken ct)
    {
        var mesej = masuk.Mesej?.Trim() ?? "";
        if (mesej.Length is < 5 or > 1000) return BasEndpoints.Ralat("mesej", "Mesej mesti 5 hingga 1000 aksara.");
        if (masuk.Sasaran is not ("PENGENDALI" or "MOTAC")) return BasEndpoints.Ralat("sasaran", "Sasaran mesti PENGENDALI atau MOTAC.");
        var no = RujukanEndpoints.NormalkanNoPendaftaran(masuk.NoPendaftaran);
        await using var conn = await db.OpenConnectionAsync(ct);
        var k = await conn.QuerySingleOrDefaultAsync<(string Syarikat, string Nama, string? Lesen)>(new CommandDefinition($"""
            SELECT k.syarikat_id, s.nama, t.no_lesen FROM teras.kenderaan k JOIN teras.syarikat s ON s.id = k.syarikat_id
            LEFT JOIN pelancongan.lesen_tobtab t ON t.syarikat_id = k.syarikat_id
            WHERE k.no_pendaftaran = @no AND {SyaratPelancongan}
            """, new { no }, cancellationToken: ct));
        if (k.Syarikat is null) return BasEndpoints.Ralat("noPendaftaran", "Kenderaan pelancongan tidak dijumpai.");
        if (masuk.AmaranId is { } aid && !await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT EXISTS (SELECT 1 FROM telematik.amaran WHERE id = @aid AND no_pendaftaran = @no)", new { aid, no }, cancellationToken: ct)))
            return BasEndpoints.Ralat("amaranId", "Amaran tidak dijumpai bagi kenderaan ini.");

        string? rujukan = null;
        if (masuk.Sasaran == "MOTAC")
        {
            if (k.Lesen is null) return BasEndpoints.Ralat("sasaran", "Syarikat ini belum mempunyai no. lesen TOBTAB; notifikasi kepada MOTAC memerlukannya.");
            try
            {
                rujukan = await pencatat.PanggilAsync(motac.Kod, "hantar-notifikasi", null,
                    c => motac.HantarNotifikasiAsync(new NotifikasiMotac(k.Lesen, no, k.Nama, mesej), c), ct);
            }
            catch (AgensiTidakTersediaException e)
            {
                return TypedResults.Problem(title: "MOTAC tidak tersedia", detail: e.Message, statusCode: StatusCodes.Status502BadGateway);
            }
        }
        await using var tx = await conn.BeginTransactionAsync(ct);
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO pelancongan.notifikasi (no_pendaftaran, syarikat_id, sasaran, mesej, amaran_id, rujukan_luar, dihantar_oleh)
            VALUES (@no, @Syarikat, @Sasaran, @mesej, @AmaranId, @rujukan, @oleh) RETURNING id
            """, new { no, k.Syarikat, masuk.Sasaran, mesej, masuk.AmaranId, rujukan, oleh = JejakAudit.Pelaku(user) }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAuditPel.NotifikasiDihantar, no, new { id, masuk.Sasaran, mesej, rujukan }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/pelancongan/notifikasi/{id}", new { id, rujukanLuar = rujukan });
    }

    private static async Task<IResult> AkuiNotifikasi(long id, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var n = await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE pelancongan.notifikasi SET diakui_oleh = @oleh, diakui_pada = now()
            WHERE id = @id AND syarikat_id = @syarikat AND sasaran = 'PENGENDALI' AND diakui_pada IS NULL
            """, new { id, syarikat = user.SyarikatId(), oleh = JejakAudit.Pelaku(user) }, tx, cancellationToken: ct));
        if (n == 0) return TypedResults.NotFound();
        await audit.RekodAsync(TindakanAuditPel.NotifikasiDiakui, id.ToString(System.Globalization.CultureInfo.InvariantCulture), null, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }
}

public static class KunciParameterPel
{
    public const string SemakTobtabJam = "pel.semak_tobtab_jam";
}

public static class TindakanAuditPel
{
    public const string LesenTobtabDisimpan = "LESEN_TOBTAB_DISIMPAN";
    public const string SemakanTobtab = "SEMAKAN_TOBTAB";
    public const string NotifikasiDihantar = "NOTIFIKASI_PELANCONGAN_DIHANTAR";
    public const string NotifikasiDiakui = "NOTIFIKASI_PELANCONGAN_DIAKUI";
}
