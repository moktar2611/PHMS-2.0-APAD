using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Dapper;
using Npgsql;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Pemandu;

/// <summary>
/// Modul Awam (proposal s.8.3): anonymous QR driver check, complaints, complaint status, operator ratings and
/// announcements. No IC numbers, phone numbers or summons details leave through here. POSTs are rate limited
/// (policy "awam") and, while captcha.aktif = 1, need a solved proof-of-work challenge from GET /api/awam/cabaran
/// (<see cref="Sistem.PengesahBukti"/>).
/// </summary>
public static partial class AwamEndpoints
{
    public const string PolisiHadKadar = "awam";

    public static IEndpointRouteBuilder MapAwam(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/awam").WithTags("Modul Awam").AllowAnonymous();
        g.MapGet("/pemandu/{kodQr}", SemakPemandu).RequireRateLimiting(PolisiHadKadar);
        g.MapPost("/aduan", HantarAduan).RequireRateLimiting(PolisiHadKadar);
        g.MapGet("/aduan/{noRujukan}", StatusAduan).RequireRateLimiting(PolisiHadKadar);
        g.MapPost("/penilaian", HantarPenilaian).RequireRateLimiting(PolisiHadKadar);
        g.MapGet("/pengumuman", Pengumuman);
        g.MapGet("/cabaran", CabaranAsync);
        return app;
    }

    /// <summary>A proof-of-work challenge for the next complaint or rating (aktif = false: forms need none).</summary>
    private static async Task<IResult> CabaranAsync(NpgsqlDataSource db, Sistem.PengesahBukti pengesah, HttpContext http, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var (aktif, maks, minit) = await Sistem.PengesahBukti.TetapanAsync(conn, ct);
        http.Response.Headers.CacheControl = "no-store";
        if (!aktif) return TypedResults.Ok(new { aktif = false });
        var c = pengesah.Cipta(maks, minit, DateTimeOffset.UtcNow);
        return TypedResults.Ok(new { aktif = true, c.Algorithm, c.Challenge, c.Maxnumber, c.Salt, c.Signature });
    }

    /// <summary>Null when the request may go on; otherwise the 400 to return.</summary>
    private static async Task<IResult?> SemakBuktiAsync(NpgsqlConnection conn, Sistem.PengesahBukti pengesah, string? bukti, ILogger log, CancellationToken ct)
    {
        if (!(await Sistem.PengesahBukti.TetapanAsync(conn, ct)).Aktif) return null;
        var sebab = await pengesah.GunakanAsync(conn, bukti, ct);
        if (sebab is null) return null;
        log.LogInformation("Borang awam ditolak: bukti anti-robot {Sebab}", sebab);
        return Sistem.PengesahBukti.Ditolak();
    }

    [GeneratedRegex("^[A-Za-z0-9_-]{16,64}$")]
    private static partial Regex KodQrSah();

    [GeneratedRegex(@"^[^@\s]{1,64}@[^@\s]{1,190}\.[^@\s]{2,}$")]
    private static partial Regex EmelSah();

    [GeneratedRegex(@"^\+?[0-9 -]{9,15}$")]
    private static partial Regex TelefonSah();

    private sealed record BarisAwam(Guid Id, string Nama, string Status, string? SyarikatId, string? NamaSyarikat, DateTimeOffset? AgensiDisemakPada);

    /// <summary>
    /// What a passenger sees after scanning the card. Uses stored agency data only (no live agency call per scan).
    /// GUESS: which fields are public; APAD to confirm.
    /// </summary>
    private static async Task<IResult> SemakPemandu(string kodQr, NpgsqlDataSource db, RepositoriPemandu repo, CancellationToken ct)
    {
        if (!KodQrSah().IsMatch(kodQr)) return TypedResults.NotFound();
        await using var conn = await db.OpenConnectionAsync(ct);
        var b = await conn.QuerySingleOrDefaultAsync<BarisAwam>(new CommandDefinition("""
            SELECT d.id AS Id, d.nama AS Nama, d.status AS Status, d.syarikat_id AS SyarikatId, s.nama AS NamaSyarikat, d.agensi_disemak_pada AS AgensiDisemakPada
            FROM pemandu.pemandu d LEFT JOIN teras.syarikat s ON s.id = d.syarikat_id WHERE d.kod_qr = @kodQr
            """, new { kodQr }, cancellationToken: ct));
        if (b is null) return TypedResults.NotFound();
        var p = await RepositoriPemandu.ParameterAsync(conn, ct);
        var lesen = await RepositoriPemandu.LesenAsync(conn, b.Id, ct);
        var prestasi = await repo.PrestasiAsync(conn, b.Id, p, ct);
        var penilaian = b.SyarikatId is null ? null : await PenilaianSyarikatAsync(conn, b.SyarikatId, ct);
        return TypedResults.Ok(new PemanduAwam(b.Nama, b.Status, b.NamaSyarikat, b.SyarikatId,
            RepositoriPemandu.TerbaikJenis(lesen, "PSV"), RepositoriPemandu.TerbaikJenis(lesen, "GDL"),
            prestasi.Skor, prestasi.KategoriRisiko, prestasi.TetingkapHari, prestasi.AduanBerasas, prestasi.Hentaman, penilaian, b.AgensiDisemakPada));
    }

    internal static async Task<PenilaianRingkas?> PenilaianSyarikatAsync(NpgsqlConnection conn, string syarikatId, CancellationToken ct)
    {
        var r = await conn.QuerySingleAsync<(double? Purata, int Bilangan)>(new CommandDefinition("""
            SELECT avg(bintang)::float8, count(*)::int FROM pemandu.penilaian_syarikat
            WHERE syarikat_id = @syarikatId AND dicipta_pada > now() - interval '365 days'
            """, new { syarikatId }, cancellationToken: ct));
        return r.Bilangan == 0 ? null : new PenilaianRingkas(Math.Round(r.Purata ?? 0, 1), r.Bilangan);
    }

    private const string AbjadRujukan = "23456789ABCDEFGHJKMNPQRSTUVWXYZ"; // no 0/O, 1/I/L

    /// <summary>"ADU-261219-7K3QX2": date plus 6 random characters, so reference numbers cannot be enumerated.</summary>
    public static string NoRujukanBaharu() =>
        $"ADU-{DateTime.UtcNow.AddHours(8):yyMMdd}-{new string(Enumerable.Range(0, 6).Select(_ => AbjadRujukan[RandomNumberGenerator.GetInt32(AbjadRujukan.Length)]).ToArray())}";

    private static string? Kosong(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private static async Task<IResult> HantarAduan(AduanAwamMasuk a, NpgsqlDataSource db, Sistem.PengesahBukti pengesah,
        ILogger<PengesahBuktiLog> log, CancellationToken ct)
    {
        var ralat = new Dictionary<string, string[]>();
        if (!AduanEndpoints.Kategori.Contains(a.Kategori)) ralat["kategori"] = ["Pilih kategori aduan."];
        if ((a.Keterangan?.Trim().Length ?? 0) is < 10 or > 2000) ralat["keterangan"] = ["Keterangan mesti 10 hingga 2000 aksara."];
        if (Kosong(a.EmelPengadu) is { } e && !EmelSah().IsMatch(e)) ralat["emelPengadu"] = ["Alamat e-mel tidak sah."];
        if (Kosong(a.TelefonPengadu) is { } t && !TelefonSah().IsMatch(t)) ralat["telefonPengadu"] = ["No. telefon tidak sah."];
        if (a.MasaKejadian is { } m && (m > DateTimeOffset.UtcNow.AddMinutes(5) || m < DateTimeOffset.UtcNow.AddYears(-1)))
            ralat["masaKejadian"] = ["Masa kejadian mesti dalam tempoh setahun yang lalu."];
        if (Kosong(a.NamaPengadu)?.Length > 150 || Kosong(a.LokasiKejadian)?.Length > 300) ralat["namaPengadu"] = ["Nama atau lokasi terlalu panjang."];
        var kod = Kosong(a.KodQr);
        var no = Kosong(a.NoPendaftaran) is { } n ? RujukanEndpoints.NormalkanNoPendaftaran(n) : null;
        if (kod is null && no is null) ralat["noPendaftaran"] = ["Imbas kod QR pemandu atau masukkan no. pendaftaran kenderaan."];
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);

        await using var conn = await db.OpenConnectionAsync(ct);
        if (await SemakBuktiAsync(conn, pengesah, a.Bukti, log, ct) is { } tolak) return tolak;
        Guid? pemanduId = null;
        string? syarikat = null;
        if (kod is not null)
        {
            var d = await conn.QuerySingleOrDefaultAsync<(Guid Id, string? SyarikatId)?>(new CommandDefinition(
                "SELECT id, syarikat_id FROM pemandu.pemandu WHERE kod_qr = @kod", new { kod }, cancellationToken: ct));
            if (d is null) return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["kodQr"] = ["Kod QR pemandu tidak sah atau telah dibatalkan."] });
            (pemanduId, syarikat) = (d.Value.Id, d.Value.SyarikatId);
        }
        if (no is not null)
        {
            // The vehicle's company, and its driver at the time if the complainant did not scan a card.
            var k = await conn.QuerySingleOrDefaultAsync<(string SyarikatId, Guid? PemanduId)?>(new CommandDefinition("""
                SELECT k.syarikat_id,
                       (SELECT t.pemandu_id FROM pemandu.penugasan t WHERE t.no_pendaftaran = k.no_pendaftaran
                        AND t.mula <= @masa AND (t.tamat IS NULL OR t.tamat > @masa) ORDER BY t.mula DESC LIMIT 1)
                FROM teras.kenderaan k WHERE k.no_pendaftaran = @no
                """, new { no, masa = a.MasaKejadian ?? DateTimeOffset.UtcNow }, cancellationToken: ct));
            syarikat ??= k?.SyarikatId;
            pemanduId ??= k?.PemanduId;
        }

        for (var cubaan = 0; ; cubaan++)
        {
            var rujukan = NoRujukanBaharu();
            try
            {
                await conn.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO pemandu.aduan (no_rujukan, pemandu_id, syarikat_id, no_pendaftaran, kategori, keterangan, masa_kejadian, lokasi_kejadian,
                                               nama_pengadu, telefon_pengadu, emel_pengadu)
                    VALUES (@rujukan, @pemanduId, @syarikat, @no, @Kategori, @keterangan, @MasaKejadian, @lokasi, @nama, @telefon, @emel)
                    """, new
                {
                    rujukan,
                    pemanduId,
                    syarikat,
                    no,
                    a.Kategori,
                    keterangan = a.Keterangan!.Trim(),
                    a.MasaKejadian,
                    lokasi = Kosong(a.LokasiKejadian),
                    nama = Kosong(a.NamaPengadu),
                    telefon = Kosong(a.TelefonPengadu),
                    emel = Kosong(a.EmelPengadu),
                }, cancellationToken: ct));
                return TypedResults.Created($"/api/awam/aduan/{rujukan}", new AduanDiterima(rujukan));
            }
            catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UniqueViolation && cubaan < 3)
            {
                // reference collision: try another
            }
        }
    }

    private static async Task<IResult> StatusAduan(string noRujukan, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var s = await conn.QuerySingleOrDefaultAsync<StatusAduanAwam>(new CommandDefinition("""
            SELECT no_rujukan AS NoRujukan, kategori AS Kategori, status AS Status, dicipta_pada AS DiciptaPada, dikemas_kini_pada AS DikemasKiniPada,
                   catatan_pegawai AS CatatanPegawai
            FROM pemandu.aduan WHERE no_rujukan = upper(@noRujukan)
            """, new { noRujukan = noRujukan.Trim() }, cancellationToken: ct));
        return s is null ? TypedResults.NotFound() : TypedResults.Ok(s);
    }

    private static async Task<IResult> HantarPenilaian(PenilaianMasuk p, NpgsqlDataSource db, Sistem.PengesahBukti pengesah,
        ILogger<PengesahBuktiLog> log, CancellationToken ct)
    {
        var ralat = new Dictionary<string, string[]>();
        if (p.Bintang is < 1 or > 5) ralat["bintang"] = ["Penilaian mesti 1 hingga 5 bintang."];
        if (p.Ulasan?.Length > 500) ralat["ulasan"] = ["Ulasan tidak boleh melebihi 500 aksara."];
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);

        await using var conn = await db.OpenConnectionAsync(ct);
        if (await SemakBuktiAsync(conn, pengesah, p.Bukti, log, ct) is { } tolak) return tolak;
        Guid? pemanduId = null;
        var syarikat = Kosong(p.SyarikatId)?.ToUpperInvariant();
        if (Kosong(p.KodQr) is { } kod)
        {
            var d = await conn.QuerySingleOrDefaultAsync<(Guid Id, string? SyarikatId)?>(new CommandDefinition(
                "SELECT id, syarikat_id FROM pemandu.pemandu WHERE kod_qr = @kod", new { kod }, cancellationToken: ct));
            (pemanduId, syarikat) = (d?.Id, d?.SyarikatId);
        }
        var aktif = syarikat is not null && await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM teras.syarikat WHERE id = @syarikat AND aktif)", new { syarikat }, cancellationToken: ct));
        if (!aktif) return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["syarikatId"] = ["Syarikat pengendali tidak dijumpai."] });

        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO pemandu.penilaian_syarikat (syarikat_id, pemandu_id, bintang, ulasan) VALUES (@syarikat, @pemanduId, @Bintang, @ulasan)
            """, new { syarikat, pemanduId, p.Bintang, ulasan = Kosong(p.Ulasan) }, cancellationToken: ct));
        return TypedResults.Created($"/api/awam/penilaian", new { syarikat });
    }

    private static async Task<IResult> Pengumuman(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await BilEndpoints.PengumumanAktifAsync(conn, ct));
    }
}

/// <summary>Log category for rejected public-form proofs.</summary>
public sealed class PengesahBuktiLog;
