using System.Security.Claims;
using System.Text.Json;
using Dapper;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Bas;
using Pmhs.Api.PapanPemuka;
using Pmhs.Api.Pemandu;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.Teksi;
using Pmhs.Api.Telematik;

namespace Pmhs.Api.Ehailing;

// ------------------------------------------------------------------ platform API v1 contracts

/// <summary>A driver and the car they drive on the platform, with the car's eVP (proposal SF-EH "profil operator/pemandu &amp; eVP").</summary>
public sealed record PemanduPlatformMasuk(string NoKp, string Nama, string NoPendaftaran, string NoEvp, DateOnly EvpLuput,
    string? StatusEvp = null, string? Status = null, string? NoTelefon = null);

/// <summary>A point of the trip route. Altitude in metres.</summary>
public sealed record TitikLaluanMasuk(DateTimeOffset Masa, double Latitud, double Longitud, double? AltitudM = null);

/// <summary>
/// A completed hire (proposal s.9.2: distance, trip, route, latitude/longitude/altitude, direction, departure and arrival).
/// Start and end points default to the first and last route point.
/// </summary>
public sealed record PerjalananPlatformMasuk(string Rujukan, string NoKpPemandu, string NoPendaftaran, DateTimeOffset Bertolak, DateTimeOffset Tiba,
    decimal JarakKm, int? TambangSen, IReadOnlyList<TitikLaluanMasuk>? Laluan = null, double? LatitudMula = null, double? LongitudMula = null,
    double? LatitudTamat = null, double? LongitudTamat = null, int? BilanganPenumpang = null, string? KaedahBayaran = null);

/// <summary>A live position from the driver app while the driver is online.</summary>
public sealed record KedudukanPlatformMasuk(DateTimeOffset Masa, string NoPendaftaran, double Latitud, double Longitud,
    float? KelajuanKmj = null, float? ArahDarjah = null, string? NoKpPemandu = null);

public sealed record HasilPemandu(int Diterima, int PemanduBaharu, int Ditolak, IReadOnlyList<RalatItem> Ralat);

// ------------------------------------------------------------------ APAD screens

public sealed record PemanduEhailing
{
    public Guid PemanduId { get; init; }
    public string Nama { get; init; } = "";
    public string NoKpTopeng { get; init; } = "";
    public string SyarikatId { get; init; } = "";
    public string? NamaPlatform { get; init; }
    public string NoPendaftaran { get; init; } = "";
    public string Status { get; init; } = "";
    public string? NoEvp { get; init; }
    public DateOnly? EvpLuput { get; init; }
    public string StatusEvp { get; init; } = "";       // SAH, HAMPIR_TAMAT, TAMAT, DIGANTUNG, DIBATALKAN, TIADA
    public string? StatusPsv { get; init; }
    public DateOnly? PsvLuput { get; init; }
    public string[] PlatformLain { get; init; } = [];
    public int Perjalanan30Hari { get; init; }
    public decimal Km30Hari { get; init; }
    public int Berbendera30Hari { get; init; }
    public DateTimeOffset? PerjalananTerakhir { get; init; }
}

public sealed record RingkasanEhailing(int Pendaftaran, int Pemandu, int Kenderaan, int EvpSah, double? PeratusEvpSah, int PsvSah, double? PeratusPsvSah,
    int PemanduBerbilangPlatform, int PerjalananHariIni);

public sealed record PlatformEhailing
{
    public string SyarikatId { get; init; } = "";
    public string? NamaSyarikat { get; init; }
    public string NamaPlatform { get; init; } = "";
    public string KlienId { get; init; } = "";
    public string? NoLesenEho { get; init; }
    public DateOnly? LesenLuput { get; init; }
    public bool Aktif { get; init; }
    public DateTimeOffset? TerakhirTerima { get; init; }
    public int Pendaftaran { get; init; }
    public int Kumpulan24Jam { get; init; }
    public int Diterima24Jam { get; init; }
    public int Ditolak24Jam { get; init; }
    public string? RalatTerakhir { get; init; }
    public DateTimeOffset? RalatTerakhirPada { get; init; }
}

public sealed record PlatformMasuk(string SyarikatId, string NamaPlatform, string KlienId, string? NoLesenEho, DateOnly? LesenLuput, bool Aktif = true);

/// <summary>
/// Mod E-Hailing (SF-EH). Two halves:
/// <list type="bullet">
/// <item>Platform API v1 (<c>/api/ehailing/v1</c>): each e-hailing operator's platform pushes driver profiles with eVP,
/// completed trips with their route, and live positions, using its own Keycloak client (role sistem-ehailing). The
/// client is tied to one operator company (ehailing.platform.klien_id), so a platform only ever writes for itself.
/// Live positions go through the Telematik Berpusat pipeline, so overspeed, harsh driving, fatigue and zone alerts
/// work as for any other vehicle. No real platform is connected yet; scripts/simulasi_ehailing.py stands in.</item>
/// <item>APAD screens: drivers and eVP, platform integration status, and a GeoJSON export of trip routes for the
/// Journey Planner (Phase 2 Q3).</item>
/// </list>
/// </summary>
public static class EhailingEndpoints
{
    public const string NamaDokumen = "ehailing-v1";
    private const string KunciPlatform = "pmhs.platform";
    private static readonly HashSet<string> StatusPendaftaran = new(StringComparer.Ordinal) { "AKTIF", "DIGANTUNG", "TAMAT" };
    private static readonly HashSet<string> StatusEvp = new(StringComparer.Ordinal) { "SAH", "DIGANTUNG", "DIBATALKAN" };

    private sealed record Platform(string SyarikatId, string KlienId);

    public static IEndpointRouteBuilder MapEhailing(this IEndpointRouteBuilder app)
    {
        var v1 = app.MapGroup("/api/ehailing/v1")
            .WithTags("API platform e-hailing v1")
            .WithGroupName(NamaDokumen)
            .RequireAuthorization(Polisi.HantarEhailing)
            .AddEndpointFilter(KenalPastiPlatform);
        v1.MapPost("/pemandu", TerimaPemandu).WithName("HantarPemandu")
            .WithSummary("Profil pemandu, kenderaan dan eVP (1 hingga 500 rekod)").Produces<HasilPemandu>();
        v1.MapPost("/perjalanan", TerimaPerjalanan).WithName("HantarPerjalanan")
            .WithSummary("Perjalanan selesai dengan laluan (1 hingga 500 rekod, 5000 titik setiap laluan)").Produces<HasilTerima>();
        v1.MapPost("/kedudukan", TerimaKedudukan).WithName("HantarKedudukan")
            .WithSummary("Kedudukan masa nyata kenderaan yang sedang dalam talian (1 hingga 1000 titik)").Produces<HasilTerima>();

        var g = app.MapGroup("/api/ehailing").WithTags("Mod E-Hailing");
        var baca = g.MapGroup("").RequireAuthorization(Polisi.PemantauanTelematik);
        baca.MapGet("/pemandu", SenaraiPemandu);
        baca.MapGet("/laluan.geojson", EksportLaluan);
        g.MapGet("/platform", SenaraiPlatform).RequireAuthorization(Polisi.UrusTeksi);
        g.MapPut("/platform", SimpanPlatform).RequireAuthorization(Polisi.Pentadbiran);
        return app;
    }

    /// <summary>Resolves the calling Keycloak client to its registered, active platform; 403 otherwise.</summary>
    private static async ValueTask<object?> KenalPastiPlatform(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        var http = ctx.HttpContext;
        var klien = http.User.FindFirstValue("azp") ?? http.User.FindFirstValue("client_id");
        if (klien is null) return TypedResults.Forbid();
        var db = http.RequestServices.GetRequiredService<NpgsqlDataSource>();
        await using (var conn = await db.OpenConnectionAsync(http.RequestAborted))
        {
            var syarikat = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
                "SELECT syarikat_id FROM ehailing.platform WHERE klien_id = @klien AND aktif", new { klien }, cancellationToken: http.RequestAborted));
            if (syarikat is null)
                return TypedResults.Problem(title: "Platform tidak berdaftar", detail: $"Klien {klien} tidak didaftarkan sebagai platform e-hailing yang aktif.",
                    statusCode: StatusCodes.Status403Forbidden);
            http.Items[KunciPlatform] = new Platform(syarikat, klien);
        }
        return await next(ctx);
    }

    private static Platform PlatformSemasa(HttpContext http) => (Platform)http.Items[KunciPlatform]!;

    private static async Task CatatAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string syarikat, string jenis, int diterima, IReadOnlyList<RalatItem> ralat, CancellationToken ct)
    {
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO ehailing.log_terima (syarikat_id, jenis, diterima, ditolak, ralat) VALUES (@syarikat, @jenis, @diterima, @ditolak, @ralat::jsonb);
            UPDATE ehailing.platform SET terakhir_terima = now() WHERE syarikat_id = @syarikat;
            """, new
        {
            syarikat,
            jenis,
            diterima,
            ditolak = ralat.Count,
            ralat = ralat.Count == 0 ? null : JsonSerializer.Serialize(ralat.Take(20), JsonSerializerOptions.Web),
        }, tx, cancellationToken: ct));
    }

    // ------------------------------------------------------------------ v1: drivers, vehicles, eVP

    private static async Task<IResult> TerimaPemandu(List<PemanduPlatformMasuk> masuk, HttpContext http, NpgsqlDataSource db, RepositoriPemandu repo, CancellationToken ct)
    {
        if (masuk is not { Count: > 0 and <= 500 }) return BasEndpoints.Ralat("pemandu", "Hantar 1 hingga 500 rekod.");
        var pl = PlatformSemasa(http);
        var ralat = new List<RalatItem>();
        var baharu = new List<(Guid Id, string Kp)>();
        var diterima = 0;
        await using var conn = await db.OpenConnectionAsync(ct);
        var kongsi = (await ParameterSistem.BacaAsync(conn, ct)).GetValueOrDefault(KunciParameterTek.KenderaanKongsi, 1) == 1;
        await using var tx = await conn.BeginTransactionAsync(ct);
        foreach (var (m, i) in masuk.Select((m, i) => (m, i)))
        {
            var kp = RepositoriPemandu.NormalkanKp(m.NoKp);
            var nama = m.Nama?.Trim() ?? "";
            var no = RujukanEndpoints.NormalkanNoPendaftaran(m.NoPendaftaran);
            var evp = (m.NoEvp ?? "").Trim().ToUpperInvariant().Replace(" ", "", StringComparison.Ordinal);
            var status = (RujukanEndpoints.Kosong(m.Status) ?? "AKTIF").ToUpperInvariant();
            var statusEvp = (RujukanEndpoints.Kosong(m.StatusEvp) ?? "SAH").ToUpperInvariant();
            var r = new List<string>();
            if (kp is null) r.Add("NoKp mesti 12 digit.");
            if (nama.Length is < 2 or > 150) r.Add("Nama mesti 2 hingga 150 aksara.");
            if (!System.Text.RegularExpressions.Regex.IsMatch(no, "^[A-Z0-9]{2,15}$")) r.Add("NoPendaftaran tidak sah.");
            if (!System.Text.RegularExpressions.Regex.IsMatch(evp, "^[A-Z0-9/-]{3,40}$")) r.Add("NoEvp tidak sah.");
            if (!StatusPendaftaran.Contains(status)) r.Add("Status mesti AKTIF, DIGANTUNG atau TAMAT.");
            if (!StatusEvp.Contains(statusEvp)) r.Add("StatusEvp mesti SAH, DIGANTUNG atau DIBATALKAN.");
            if (r.Count > 0) { ralat.Add(new RalatItem(i, m.NoPendaftaran, r)); continue; }

            await tx.SaveAsync("pemandu", ct);
            try
            {
                // The vehicle: created for this platform if PMHS does not know it. A car already in PMHS (another
                // platform, or a taxi that also takes e-hailing jobs) keeps its owner company; the link below records
                // that this platform uses it too.
                await conn.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO teras.kenderaan (no_pendaftaran, syarikat_id, mod_kod, kategori_permit) VALUES (@no, @SyarikatId, 'E_HAILING', (SELECT min(kod) FROM teras.kategori_permit WHERE kumpulan = 'EHAILING'))
                    ON CONFLICT (no_pendaftaran) DO NOTHING
                    """, new { no, pl.SyarikatId }, tx, cancellationToken: ct));
                if (!kongsi && await conn.ExecuteScalarAsync<bool>(new CommandDefinition("""
                        SELECT EXISTS (SELECT 1 FROM teras.kenderaan k WHERE k.no_pendaftaran = @no AND k.syarikat_id <> @SyarikatId
                                       AND NOT EXISTS (SELECT 1 FROM ehailing.pendaftaran r WHERE r.no_pendaftaran = k.no_pendaftaran
                                                       AND r.syarikat_id = @SyarikatId))
                        """, new { no, pl.SyarikatId }, tx, cancellationToken: ct)))
                {
                    // Parameter eh.kenderaan_syarikat_lain = 0: a platform may not take on a vehicle owned by another company.
                    await tx.RollbackAsync("pemandu", ct);
                    ralat.Add(new RalatItem(i, m.NoPendaftaran, ["Kenderaan ini didaftarkan di bawah syarikat lain."]));
                    continue;
                }

                var pemandu = await conn.QuerySingleOrDefaultAsync<(Guid Id, string? Telefon)>(new CommandDefinition(
                    "SELECT id, no_telefon FROM pemandu.pemandu WHERE no_kp_indeks = pemandu.kp_indeks(@kp)", new { kp }, tx, cancellationToken: ct));
                var id = pemandu.Id;
                if (id == Guid.Empty)
                {
                    id = await conn.ExecuteScalarAsync<Guid>(new CommandDefinition("""
                        INSERT INTO pemandu.pemandu (no_kp, nama, no_telefon, syarikat_id, kod_qr, dicipta_oleh)
                        VALUES (@kp, @nama, @telefon, @SyarikatId, @kod, @oleh) RETURNING id
                        """, new
                    {
                        kp,
                        nama,
                        telefon = RujukanEndpoints.Kosong(m.NoTelefon),
                        pl.SyarikatId,
                        kod = RepositoriPemandu.KodQrBaharu(),
                        oleh = $"platform:{pl.KlienId}"
                    }, tx, cancellationToken: ct));
                    baharu.Add((id, kp!));
                }
                else if (pemandu.Telefon is null && RujukanEndpoints.Kosong(m.NoTelefon) is { } tel)
                {
                    // APAD's own data wins; a platform only fills a phone number that is missing.
                    await conn.ExecuteAsync(new CommandDefinition("UPDATE pemandu.pemandu SET no_telefon = @tel WHERE id = @id", new { tel, id }, tx, cancellationToken: ct));
                }

                var evpLain = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
                    "SELECT no_pendaftaran FROM ehailing.evp WHERE no_evp = @evp AND no_pendaftaran <> @no", new { evp, no }, tx, cancellationToken: ct));
                if (evpLain is not null)
                {
                    await tx.RollbackAsync("pemandu", ct);
                    ralat.Add(new RalatItem(i, m.NoPendaftaran, [$"eVP {evp} sudah direkodkan bagi kenderaan lain."]));
                    continue;
                }
                await conn.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO ehailing.evp (no_pendaftaran, no_evp, syarikat_id, tarikh_luput, status) VALUES (@no, @evp, @SyarikatId, @EvpLuput, @statusEvp)
                    ON CONFLICT (no_pendaftaran) DO UPDATE SET no_evp = EXCLUDED.no_evp, syarikat_id = EXCLUDED.syarikat_id,
                        tarikh_luput = EXCLUDED.tarikh_luput, status = EXCLUDED.status, dikemas_kini_pada = now();
                    INSERT INTO ehailing.pendaftaran (syarikat_id, pemandu_id, no_pendaftaran, status) VALUES (@SyarikatId, @id, @no, @status)
                    ON CONFLICT (syarikat_id, pemandu_id, no_pendaftaran) DO UPDATE SET status = EXCLUDED.status, dikemas_kini_pada = now();
                    """, new { no, evp, pl.SyarikatId, m.EvpLuput, statusEvp, id, status }, tx, cancellationToken: ct));

                // Driver <-> vehicle assignment, so telematics alerts during e-hailing driving count against the driver
                // (SF-PDP score). Opened only when both are free; an operator's own assignment is never overridden.
                if (status == "AKTIF")
                {
                    await conn.ExecuteAsync(new CommandDefinition("""
                        INSERT INTO pemandu.penugasan (pemandu_id, no_pendaftaran, syarikat_id, dicipta_oleh)
                        SELECT @id, @no, @SyarikatId, @oleh
                        WHERE NOT EXISTS (SELECT 1 FROM pemandu.penugasan WHERE tamat IS NULL AND (pemandu_id = @id OR no_pendaftaran = @no))
                        """, new { id, no, pl.SyarikatId, oleh = $"platform:{pl.KlienId}" }, tx, cancellationToken: ct));
                }
                else
                {
                    await conn.ExecuteAsync(new CommandDefinition("""
                        UPDATE pemandu.penugasan SET tamat = greatest(now(), mula + INTERVAL '1 second')
                        WHERE tamat IS NULL AND pemandu_id = @id AND no_pendaftaran = @no AND syarikat_id = @SyarikatId
                        """, new { id, no, pl.SyarikatId }, tx, cancellationToken: ct));
                }
                await tx.ReleaseAsync("pemandu", ct);
                diterima++;
            }
            catch (PostgresException e)
            {
                await tx.RollbackAsync("pemandu", ct);
                ralat.Add(new RalatItem(i, m.NoPendaftaran, [$"Tidak dapat disimpan: {e.MessageText}"]));
            }
        }
        await CatatAsync(conn, tx, pl.SyarikatId, "PEMANDU", diterima, ralat, ct);
        await tx.CommitAsync(ct);

        // New drivers get their PSV / summons / screening status from the agencies straight away (stubs today). Capped
        // per batch so a large first upload stays quick; the rest refresh when someone opens them (SF-PDP rule).
        int maksAgensi;
        await using (var c = await db.OpenConnectionAsync(ct))
            maksAgensi = (await ParameterSistem.BacaAsync(c, ct)).GetValueOrDefault(KunciParameterTek.MaksSemakanAgensi, 50);
        foreach (var (id, kp) in baharu.Take(Math.Max(0, maksAgensi)))
        {
            await repo.SegarkanAgensiAsync(id, kp, ct);
        }
        return TypedResults.Ok(new HasilPemandu(diterima, baharu.Count, ralat.Count, ralat));
    }

    // ------------------------------------------------------------------ v1: trips

    private static async Task<IResult> TerimaPerjalanan(List<PerjalananPlatformMasuk> masuk, HttpContext http, NpgsqlDataSource db, TimeProvider masa, CancellationToken ct)
    {
        if (masuk is not { Count: > 0 and <= PemprosesPerjalanan.MaksItem })
            return BasEndpoints.Ralat("perjalanan", $"Hantar 1 hingga {PemprosesPerjalanan.MaksItem} perjalanan.");
        var pl = PlatformSemasa(http);
        var kini = masa.GetUtcNow();
        var senarai = new List<(int, PerjalananMasuk)>();
        var ralat = new List<RalatItem>();
        var (kaedahSah, semak) = await PemprosesPerjalanan.SemakanMasukAsync(db, ct);
        foreach (var (m, i) in masuk.Select((m, i) => (m, i)))
        {
            var laluan = m.Laluan?.Select(t => new TitikLaluan(t.Masa, t.Latitud, t.Longitud, t.AltitudM)).OrderBy(t => t.Masa).ToList();
            var awal = laluan is { Count: > 0 } ? laluan[0] : null;
            var akhir = laluan is { Count: > 0 } ? laluan[^1] : null;
            if ((m.LatitudMula ?? awal?.Latitud) is not { } latM || (m.LongitudMula ?? awal?.Longitud) is not { } lonM
                || (m.LatitudTamat ?? akhir?.Latitud) is not { } latT || (m.LongitudTamat ?? akhir?.Longitud) is not { } lonT)
            {
                ralat.Add(new RalatItem(i, m.Rujukan, ["Hantar laluan, atau koordinat mula dan tamat."]));
                continue;
            }
            var p = PemprosesPerjalanan.Normalkan(new PerjalananMasuk(m.Rujukan, m.NoPendaftaran, m.Bertolak, m.Tiba, latM, lonM, latT, lonT, m.JarakKm,
                m.TambangSen, null, m.KaedahBayaran, m.NoKpPemandu, m.BilanganPenumpang, laluan));
            var r = PemprosesPerjalanan.Sahkan(p, kini, kaedahSah, semak);
            if (r.Count > 0) ralat.Add(new RalatItem(i, m.Rujukan, r)); else senarai.Add((i, p));
        }
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var berdaftar = await KenderaanPlatformAsync(conn, tx, pl.SyarikatId, senarai.Select(s => s.Item2.NoPendaftaran), ct);
        var h = await PemprosesPerjalanan.SimpanAsync(conn, tx, "EH", pl.KlienId, senarai,
            (no, _, _) => berdaftar.Contains(no) ? null : "Kenderaan tidak didaftarkan dengan platform ini. Hantar profil pemandu dahulu.", kini, ct);
        var semua = new List<RalatItem>([.. ralat, .. h.Ralat]);
        await CatatAsync(conn, tx, pl.SyarikatId, "PERJALANAN", h.Diterima + h.Diabaikan, semua, ct);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(h with { Ditolak = semua.Count, Ralat = semua });
    }

    /// <summary>Vehicles the platform may report: registered with it, or owned by it.</summary>
    private static async Task<HashSet<string>> KenderaanPlatformAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string syarikat, IEnumerable<string> nombor, CancellationToken ct) =>
        (await conn.QueryAsync<string>(new CommandDefinition("""
            SELECT k.no_pendaftaran FROM teras.kenderaan k
            WHERE k.no_pendaftaran = ANY (@nombor)
              AND (k.syarikat_id = @syarikat OR EXISTS (SELECT 1 FROM ehailing.pendaftaran r WHERE r.no_pendaftaran = k.no_pendaftaran AND r.syarikat_id = @syarikat))
            """, new { nombor = nombor.Distinct().ToArray(), syarikat }, tx, cancellationToken: ct))).ToHashSet(StringComparer.Ordinal);

    // ------------------------------------------------------------------ v1: live positions

    private static async Task<IResult> TerimaKedudukan(List<KedudukanPlatformMasuk> masuk, HttpContext http, NpgsqlDataSource db, TimeProvider masa, CancellationToken ct)
    {
        if (masuk is not { Count: > 0 and <= 1000 }) return BasEndpoints.Ralat("kedudukan", "Hantar 1 hingga 1000 kedudukan.");
        var pl = PlatformSemasa(http);
        var kini = masa.GetUtcNow();
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var nombor = masuk.Select(m => RujukanEndpoints.NormalkanNoPendaftaran(m.NoPendaftaran)).ToList();
        var berdaftar = await KenderaanPlatformAsync(conn, tx, pl.SyarikatId, nombor, ct);
        // Positions are stored under the vehicle's owner company, like every telematics fix, so the alert lands with the
        // company that holds the vehicle in PMHS.
        var pemilik = (await conn.QueryAsync<(string No, string Syarikat)>(new CommandDefinition(
                "SELECT no_pendaftaran, syarikat_id FROM teras.kenderaan WHERE no_pendaftaran = ANY (@b)", new { b = berdaftar.ToArray() }, tx, cancellationToken: ct)))
            .ToDictionary(x => x.No, x => x.Syarikat, StringComparer.Ordinal);
        var sah = new List<KedudukanMasuk>();
        var ralat = new List<RalatItem>();
        foreach (var (m, i) in masuk.Select((m, i) => (m, i)))
        {
            var no = nombor[i];
            if (!pemilik.TryGetValue(no, out var syarikat))
            {
                ralat.Add(new RalatItem(i, m.NoPendaftaran, ["Kenderaan tidak didaftarkan dengan platform ini."]));
                continue;
            }
            // The driver IC is not stored with the fix (personal data); the driver comes from the assignment instead.
            var k = PemprosesTelematik.Normalkan(new KedudukanMasuk(m.Masa, no, syarikat, m.Latitud, m.Longitud, m.KelajuanKmj, m.ArahDarjah));
            var r = PemprosesTelematik.Sahkan(k, kini);
            if (r.Count > 0) ralat.Add(new RalatItem(i, m.NoPendaftaran, r)); else sah.Add(k);
        }
        var h = await PemprosesTelematik.ProsesKedudukanAsync(conn, tx, pl.KlienId, sah, ct);
        await CatatAsync(conn, tx, pl.SyarikatId, "KEDUDUKAN", h.Diterima, ralat, ct);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(new HasilTerima(h.Diterima, 0, ralat.Count, h.Amaran, ralat));
    }

    // ------------------------------------------------------------------ APAD: drivers and eVP

    private static async Task<IResult> SenaraiPemandu(string? syarikat, string? evp, string? psv, string? carian, ClaimsPrincipal user, NpgsqlDataSource db,
        TimeProvider masa, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, syarikat, out var skop)) return TypedResults.Forbid();
        await using var conn = await db.OpenConnectionAsync(ct);
        var p = await ParameterSistem.BacaAsync(conn, ct);
        var kini = masa.GetUtcNow();
        var hari = PenilaiOperasi.TarikhTempatan(kini);
        var mulaHari = new DateTimeOffset(hari.ToDateTime(TimeOnly.MinValue), PenilaiOperasi.OffsetMalaysia);
        var semua = (await conn.QueryAsync<PemanduEhailing>(new CommandDefinition("""
            SELECT r.pemandu_id AS PemanduId, pm.nama AS Nama, pemandu.kp_buka(pm.no_kp_sulit) AS NoKpTopeng, r.syarikat_id AS SyarikatId,
                   COALESCE(pl.nama_platform, s.nama) AS NamaPlatform, r.no_pendaftaran AS NoPendaftaran, r.status AS Status,
                   e.no_evp AS NoEvp, e.tarikh_luput AS EvpLuput,
                   CASE WHEN e.no_pendaftaran IS NULL THEN 'TIADA' WHEN e.status <> 'SAH' THEN e.status WHEN e.tarikh_luput < @Hari THEN 'TAMAT'
                        WHEN e.tarikh_luput < @Hari + @HariAmaran THEN 'HAMPIR_TAMAT' ELSE 'SAH' END AS StatusEvp,
                   psv.status AS StatusPsv, psv.tarikh_luput AS PsvLuput,
                   ARRAY(SELECT COALESCE(p2.nama_platform, r2.syarikat_id) FROM ehailing.pendaftaran r2 LEFT JOIN ehailing.platform p2 ON p2.syarikat_id = r2.syarikat_id
                         WHERE r2.pemandu_id = r.pemandu_id AND r2.syarikat_id <> r.syarikat_id AND r2.status = 'AKTIF' ORDER BY 1) AS PlatformLain,
                   COALESCE(t.n, 0) AS Perjalanan30Hari, COALESCE(t.km, 0) AS Km30Hari, COALESCE(t.bendera, 0) AS Berbendera30Hari, t.terakhir AS PerjalananTerakhir
            FROM ehailing.pendaftaran r
            JOIN pemandu.pemandu pm ON pm.id = r.pemandu_id
            JOIN teras.syarikat s ON s.id = r.syarikat_id
            LEFT JOIN ehailing.platform pl ON pl.syarikat_id = r.syarikat_id
            LEFT JOIN ehailing.evp e ON e.no_pendaftaran = r.no_pendaftaran
            LEFT JOIN LATERAL (SELECT l.status, l.tarikh_luput FROM pemandu.lesen l WHERE l.pemandu_id = r.pemandu_id AND l.jenis = 'PSV'
                               ORDER BY l.tarikh_luput DESC NULLS LAST LIMIT 1) psv ON true
            LEFT JOIN LATERAL (SELECT count(*)::int AS n, sum(x.jarak_dilapor_km) AS km, max(x.mula) AS terakhir,
                                      count(*) FILTER (WHERE x.tambang_berlebihan OR x.jarak_tidak_sepadan OR x.pemandu_tidak_sah OR x.evp_tidak_sah)::int AS bendera
                               FROM teksi.perjalanan x WHERE x.modul = 'EH' AND x.pemandu_id = r.pemandu_id AND x.no_pendaftaran = r.no_pendaftaran
                                 AND x.sumber = pl.klien_id AND x.mula > @Kini - INTERVAL '30 days') t ON true
            WHERE @Skop::text IS NULL OR r.syarikat_id = @Skop
            ORDER BY (e.no_pendaftaran IS NULL OR e.status <> 'SAH' OR e.tarikh_luput < @Hari) DESC, pm.nama
            LIMIT 5000
            """, new { Skop = skop, Hari = hari, HariAmaran = p.GetValueOrDefault(KunciParameterTek.HariAmaranEvp, 30), Kini = kini.UtcDateTime },
            cancellationToken: ct))).Select(x => x with { NoKpTopeng = RepositoriPemandu.TopengKp(x.NoKpTopeng) }).ToList();

        var perjalananHariIni = await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
            SELECT count(*)::int FROM teksi.perjalanan p WHERE p.modul = 'EH' AND p.mula >= @MulaHari
              AND (@Skop::text IS NULL OR p.sumber IN (SELECT klien_id FROM ehailing.platform WHERE syarikat_id = @Skop))
            """, new { MulaHari = mulaHari.UtcDateTime, Skop = skop }, cancellationToken: ct));
        var aktif = semua.Where(x => x.Status == "AKTIF").ToList();
        var evpSah = aktif.Count(x => x.StatusEvp is "SAH" or "HAMPIR_TAMAT");
        var psvSah = aktif.Count(x => x.StatusPsv == "SAH");
        var ringkasan = new RingkasanEhailing(semua.Count, semua.Select(x => x.PemanduId).Distinct().Count(), semua.Select(x => x.NoPendaftaran).Distinct().Count(),
            evpSah, aktif.Count == 0 ? null : Math.Round(100.0 * evpSah / aktif.Count, 1), psvSah, aktif.Count == 0 ? null : Math.Round(100.0 * psvSah / aktif.Count, 1),
            semua.Where(x => x.PlatformLain.Length > 0).Select(x => x.PemanduId).Distinct().Count(), perjalananHariIni);

        var c = RujukanEndpoints.Kosong(carian);
        var tapis = semua.Where(x =>
            (RujukanEndpoints.Kosong(evp)?.ToUpperInvariant() is not { } ev || (ev == "TIDAK_SAH" ? x.StatusEvp is not ("SAH" or "HAMPIR_TAMAT") : x.StatusEvp == ev))
            && (RujukanEndpoints.Kosong(psv)?.ToUpperInvariant() is not { } ps || (ps == "TIDAK_SAH" ? x.StatusPsv != "SAH" : x.StatusPsv == ps))
            && (c is null || x.Nama.Contains(c, StringComparison.OrdinalIgnoreCase) || x.NoPendaftaran.Contains(c.ToUpperInvariant(), StringComparison.Ordinal)
                || (x.NoEvp?.Contains(c, StringComparison.OrdinalIgnoreCase) ?? false)))
            .ToList();
        return TypedResults.Ok(new { ringkasan, pemandu = tapis });
    }

    // ------------------------------------------------------------------ APAD: platforms

    private static async Task<IResult> SenaraiPlatform(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<PlatformEhailing>(new CommandDefinition("""
            SELECT p.syarikat_id AS SyarikatId, s.nama AS NamaSyarikat, p.nama_platform AS NamaPlatform, p.klien_id AS KlienId, p.no_lesen_eho AS NoLesenEho,
                   p.lesen_luput AS LesenLuput, p.aktif AS Aktif, p.terakhir_terima AS TerakhirTerima,
                   (SELECT count(*)::int FROM ehailing.pendaftaran r WHERE r.syarikat_id = p.syarikat_id AND r.status = 'AKTIF') AS Pendaftaran,
                   COALESCE(l.n, 0) AS Kumpulan24Jam, COALESCE(l.diterima, 0) AS Diterima24Jam, COALESCE(l.ditolak, 0) AS Ditolak24Jam,
                   e.ralat::text AS RalatTerakhir, e.masa AS RalatTerakhirPada
            FROM ehailing.platform p JOIN teras.syarikat s ON s.id = p.syarikat_id
            LEFT JOIN LATERAL (SELECT count(*)::int AS n, sum(diterima)::int AS diterima, sum(ditolak)::int AS ditolak FROM ehailing.log_terima
                               WHERE syarikat_id = p.syarikat_id AND masa > now() - INTERVAL '24 hours') l ON true
            LEFT JOIN LATERAL (SELECT ralat, masa FROM ehailing.log_terima WHERE syarikat_id = p.syarikat_id AND ditolak > 0 ORDER BY masa DESC LIMIT 1) e ON true
            ORDER BY p.nama_platform
            """, cancellationToken: ct)));
    }

    /// <summary>
    /// Registers (or updates) an operator's platform and the Keycloak client it pushes with. The client itself is created
    /// in Keycloak by the administrator (service account, role sistem-ehailing), like telematics provider clients.
    /// </summary>
    private static async Task<IResult> SimpanPlatform(PlatformMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var syarikat = RujukanEndpoints.NormalkanIdSyarikat(masuk.SyarikatId);
        var nama = masuk.NamaPlatform?.Trim() ?? "";
        var klien = masuk.KlienId?.Trim() ?? "";
        var ralat = new Dictionary<string, string[]>();
        if (nama.Length is < 2 or > 100) ralat["namaPlatform"] = ["Nama platform 2 hingga 100 aksara."];
        if (!System.Text.RegularExpressions.Regex.IsMatch(klien, "^[A-Za-z0-9_.-]{2,64}$")) ralat["klienId"] = ["ID klien Keycloak tidak sah."];
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO ehailing.platform (syarikat_id, nama_platform, klien_id, no_lesen_eho, lesen_luput, aktif, dicipta_oleh)
                VALUES (@syarikat, @nama, @klien, @NoLesenEho, @LesenLuput, @Aktif, @oleh)
                ON CONFLICT (syarikat_id) DO UPDATE SET nama_platform = EXCLUDED.nama_platform, klien_id = EXCLUDED.klien_id,
                    no_lesen_eho = EXCLUDED.no_lesen_eho, lesen_luput = EXCLUDED.lesen_luput, aktif = EXCLUDED.aktif, dikemas_kini_pada = now()
                """, new { syarikat, nama, klien, NoLesenEho = RujukanEndpoints.Kosong(masuk.NoLesenEho), masuk.LesenLuput, masuk.Aktif, oleh = JejakAudit.Pelaku(user) },
                tx, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            return BasEndpoints.Ralat("syarikatId", $"Syarikat {syarikat} tidak wujud. Daftarkan syarikat pengendali e-hailing dahulu.");
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return BasEndpoints.Ralat("klienId", "ID klien ini sudah digunakan oleh platform lain.");
        }
        await audit.RekodAsync(TindakanAuditTek.PlatformDisimpan, syarikat, new { nama, klien, masuk.NoLesenEho, masuk.LesenLuput, masuk.Aktif }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(new { syarikatId = syarikat });
    }

    // ------------------------------------------------------------------ Journey Planner export

    /// <summary>
    /// E-hailing trip routes as GeoJSON for the Journey Planner (Phase 2 Q3): LineString [lon, lat, alt] per trip, with
    /// departure / arrival, distance and the time of every point (properties.masa, Unix seconds). No driver or fare data.
    /// </summary>
    private static async Task<IResult> EksportLaluan(DateOnly? dari, DateOnly? hingga, string? syarikat, ClaimsPrincipal user, NpgsqlDataSource db,
        TimeProvider masa, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, syarikat, out var skop)) return TypedResults.Forbid();
        var h = hingga ?? PenilaiOperasi.TarikhTempatan(masa.GetUtcNow());
        var d = dari ?? h;
        await using var conn = await db.OpenConnectionAsync(ct);
        var maks = Math.Max(1, (await ParameterSistem.BacaAsync(conn, ct)).GetValueOrDefault(KunciParameterTek.HariMaksEksportLaluan, 7));
        if (d > h || h.DayNumber - d.DayNumber >= maks) return BasEndpoints.Ralat("dari", $"Julat tarikh tidak sah (maksimum {maks} hari).");
        var json = await conn.ExecuteScalarAsync<string>(new CommandDefinition("""
            SELECT json_build_object('type', 'FeatureCollection', 'features', COALESCE(json_agg(json_build_object(
                'type', 'Feature', 'id', p.id,
                'geometry', ST_AsGeoJSON(ST_Force3DZ(p.laluan), 6)::json,
                'properties', json_build_object(
                    'platform', p.sumber, 'bertolak', p.mula, 'tiba', p.tamat, 'jarakKm', p.jarak_dilapor_km, 'jarakGpsKm', p.jarak_gps_km,
                    'negeriMula', p.negeri_mula, 'daerahMula', p.daerah_mula, 'negeriTamat', p.negeri_tamat, 'daerahTamat', p.daerah_tamat,
                    'masa', (SELECT json_agg(ST_M(dp.geom)::bigint ORDER BY dp.path) FROM ST_DumpPoints(p.laluan) dp))) ORDER BY p.mula), '[]'::json))::text
            FROM teksi.perjalanan p
            WHERE p.modul = 'EH' AND p.laluan IS NOT NULL AND p.mula >= @Dari AND p.mula < @Hingga
              AND (@Skop::text IS NULL OR p.sumber IN (SELECT klien_id FROM ehailing.platform WHERE syarikat_id = @Skop))
            """, new
        {
            Dari = new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue), PenilaiOperasi.OffsetMalaysia).UtcDateTime,
            Hingga = new DateTimeOffset(h.AddDays(1).ToDateTime(TimeOnly.MinValue), PenilaiOperasi.OffsetMalaysia).UtcDateTime,
            Skop = skop,
        }, cancellationToken: ct));
        return TypedResults.Text(json!, "application/geo+json");
    }
}
