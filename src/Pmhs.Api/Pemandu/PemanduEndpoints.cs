using System.Security.Claims;
using Dapper;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Pentadbiran;
using QRCoder;

namespace Pmhs.Api.Pemandu;

/// <summary>Driver repository for APAD (full profiles), plus assignments and QR cards shared with operators.</summary>
public static class PemanduEndpoints
{
    public static readonly string[] StatusPemandu = ["AKTIF", "DIGANTUNG", "TIDAK_AKTIF"];

    public static IEndpointRouteBuilder MapPemandu(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/pemandu").WithTags("Pangkalan Data Pemandu");
        g.MapGet("/", Senarai).RequireAuthorization(Polisi.LihatPemandu);
        g.MapGet("/{id:guid}", Profil).RequireAuthorization(Polisi.LihatPemandu);
        g.MapPost("/", Cipta).RequireAuthorization(Polisi.UrusPemandu);
        g.MapPut("/{id:guid}", KemasKini).RequireAuthorization(Polisi.UrusPemandu);
        g.MapPost("/{id:guid}/segerak", Segerak).RequireAuthorization(Polisi.LihatPemandu);
        g.MapPost("/{id:guid}/kod-qr", KodQrBaharu).RequireAuthorization(Polisi.UrusPemandu);
        g.MapPost("/{id:guid}/rekod", TambahDisiplin).RequireAuthorization(Polisi.UrusPemandu);
        // Any signed-in user; the handler allows APAD roles and the driver's own operator only.
        g.MapGet("/{id:guid}/kad-qr.svg", KadQr).RequireAuthorization();

        var t = app.MapGroup("/api/penugasan").WithTags("Pangkalan Data Pemandu").RequireAuthorization(Polisi.UrusPenugasan);
        t.MapPost("/", Tugaskan);
        t.MapPost("/{id:long}/tamat", TamatTugas);
        return app;
    }

    private static string? Kosong(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    // ---------- List and profile ----------

    private static async Task<IResult> Senarai(string? carian, string? syarikat, string? status, int? halaman, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        const int saiz = 50;
        var h = Math.Clamp(halaman ?? 1, 1, 100_000);
        var kp = RepositoriPemandu.NormalkanKp(carian);
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = (await conn.QueryAsync<PemanduSenarai>(new CommandDefinition("""
            SELECT d.id AS Id, pemandu.kp_buka(d.no_kp_sulit) AS NoKp, d.nama AS Nama, d.syarikat_id AS SyarikatId, s.nama AS NamaSyarikat, d.status AS Status,
                   psv.status AS StatusPsv, psv.tarikh_luput AS PsvLuput, t.no_pendaftaran AS KenderaanSemasa, d.agensi_disemak_pada AS AgensiDisemakPada
            FROM pemandu.pemandu d
            LEFT JOIN teras.syarikat s ON s.id = d.syarikat_id
            LEFT JOIN LATERAL (SELECT status, tarikh_luput FROM pemandu.lesen l WHERE l.pemandu_id = d.id AND l.jenis = 'PSV'
                               ORDER BY (l.status = 'SAH') DESC, l.tarikh_luput DESC NULLS LAST LIMIT 1) psv ON true
            LEFT JOIN pemandu.penugasan t ON t.pemandu_id = d.id AND t.tamat IS NULL
            WHERE (@kp::text IS NULL OR d.no_kp_indeks = pemandu.kp_indeks(@kp))
              AND (@kp::text IS NOT NULL OR @carian::text IS NULL OR lower(d.nama) LIKE '%' || lower(@carian) || '%')
              AND (@syarikat::text IS NULL OR d.syarikat_id = @syarikat)
              AND (@status::text IS NULL OR d.status = @status)
            ORDER BY d.nama, d.id
            LIMIT @had OFFSET @mula
            """, new { kp, carian = Kosong(carian), syarikat = Kosong(syarikat)?.ToUpperInvariant(), status = Kosong(status), had = saiz + 1, mula = (h - 1) * saiz },
            cancellationToken: ct))).ToList();
        // A search by name or IC is a look-up of personal data; plain browsing of the list is not logged.
        if (Kosong(carian) is not null)
        {
            await audit.RekodCapaianAsync(TindakanAudit.CarianPemandu, null,
                new { carian = kp ?? carian!.Trim(), syarikat, status, hasil = Math.Min(rows.Count, saiz) }, ct);
        }
        return TypedResults.Ok(new HalamanPemandu(h, rows.Count > saiz, rows.Take(saiz).ToList()));
    }

    private sealed record BarisProfil(Guid Id, string NoKp, string Nama, string? NoTelefon, string? SyarikatId, string? NamaSyarikat, string Status,
        string KodQr, DateTimeOffset? AgensiDisemakPada, DateTimeOffset DiciptaPada, string DiciptaOleh);

    internal static async Task<ProfilPemandu?> BinaProfilAsync(NpgsqlConnection conn, RepositoriPemandu repo, Guid id, IReadOnlyList<string> gagal, CancellationToken ct)
    {
        var b = await conn.QuerySingleOrDefaultAsync<BarisProfil>(new CommandDefinition("""
            SELECT d.id AS Id, pemandu.kp_buka(d.no_kp_sulit) AS NoKp, d.nama AS Nama, d.no_telefon AS NoTelefon, d.syarikat_id AS SyarikatId, s.nama AS NamaSyarikat,
                   d.status AS Status, d.kod_qr AS KodQr, d.agensi_disemak_pada AS AgensiDisemakPada, d.dicipta_pada AS DiciptaPada, d.dicipta_oleh AS DiciptaOleh
            FROM pemandu.pemandu d LEFT JOIN teras.syarikat s ON s.id = d.syarikat_id WHERE d.id = @id
            """, new { id }, cancellationToken: ct));
        if (b is null) return null;
        var p = await RepositoriPemandu.ParameterAsync(conn, ct);
        var lesen = await RepositoriPemandu.LesenAsync(conn, id, ct);
        var rekod = (await conn.QueryAsync<RekodPemandu>(new CommandDefinition("""
            SELECT id AS Id, jenis AS Jenis, sumber AS Sumber, tarikh AS Tarikh, rujukan AS Rujukan, keputusan AS Keputusan, keterangan AS Keterangan,
                   dicipta_pada AS DiciptaPada, dicipta_oleh AS DiciptaOleh
            FROM pemandu.rekod WHERE pemandu_id = @id ORDER BY tarikh DESC, id DESC
            """, new { id }, cancellationToken: ct))).ToList();
        var tugas = await PenugasanAsync(conn, "t.pemandu_id = @id", new { id }, ct);
        var aduan = (await conn.QueryAsync<AduanRingkas>(new CommandDefinition(AduanEndpoints.PilihRingkas + " WHERE a.pemandu_id = @id ORDER BY a.dicipta_pada DESC LIMIT 100",
            new { id }, cancellationToken: ct))).ToList();
        var ringkasan = (await repo.RingkasanAsync(conn, id, p, gagal, ct))!;
        return new ProfilPemandu(b.Id, b.NoKp, b.Nama, b.NoTelefon, b.SyarikatId, b.NamaSyarikat, b.Status, b.KodQr, b.AgensiDisemakPada,
            b.DiciptaPada, b.DiciptaOleh, lesen, rekod, tugas, aduan, ringkasan);
    }

    internal static async Task<List<Penugasan>> PenugasanAsync(NpgsqlConnection conn, string syarat, object param, CancellationToken ct) =>
        (await conn.QueryAsync<Penugasan>(new CommandDefinition($"""
            SELECT t.id AS Id, t.pemandu_id AS PemanduId, d.nama AS NamaPemandu, t.no_pendaftaran AS NoPendaftaran, t.syarikat_id AS SyarikatId,
                   t.mula AS Mula, t.tamat AS Tamat, t.dicipta_oleh AS DiciptaOleh
            FROM pemandu.penugasan t JOIN pemandu.pemandu d ON d.id = t.pemandu_id
            WHERE {syarat}
            ORDER BY t.mula DESC LIMIT 200
            """, param, cancellationToken: ct))).ToList();

    private static async Task<IResult> Profil(Guid id, NpgsqlDataSource db, RepositoriPemandu repo, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var profil = await BinaProfilAsync(conn, repo, id, [], ct);
        if (profil is null) return TypedResults.NotFound();
        await audit.RekodCapaianAsync(TindakanAudit.PemanduDilihat, id.ToString(), new { nama = profil.Nama }, ct);
        return TypedResults.Ok(profil);
    }

    // ---------- Create / update ----------

    internal static Dictionary<string, string[]> Sahkan(string? noKp, string? nama, string? telefon)
    {
        var ralat = new Dictionary<string, string[]>();
        if (RepositoriPemandu.NormalkanKp(noKp) is null) ralat["noKp"] = ["No. kad pengenalan mesti 12 digit (cth. 900101-14-5678)."];
        if ((nama?.Trim().Length ?? 0) is < 2 or > 150) ralat["nama"] = ["Nama mesti 2 hingga 150 aksara."];
        if (Kosong(telefon) is { } t && !System.Text.RegularExpressions.Regex.IsMatch(t, @"^\+?[0-9 -]{9,15}$"))
            ralat["noTelefon"] = ["No. telefon tidak sah."];
        return ralat;
    }

    private static async Task<IResult> Cipta(PemanduMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, RepositoriPemandu repo, JejakAudit audit, CancellationToken ct)
    {
        var ralat = Sahkan(masuk.NoKp, masuk.Nama, masuk.NoTelefon);
        if (!StatusPemandu.Contains(masuk.Status)) ralat["status"] = ["Status tidak sah."];
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        var kp = RepositoriPemandu.NormalkanKp(masuk.NoKp)!;
        var syarikat = Kosong(masuk.SyarikatId)?.ToUpperInvariant();

        var hasil = await CiptaRekodAsync(db, audit, kp, masuk.Nama.Trim(), Kosong(masuk.NoTelefon), syarikat, masuk.Status, JejakAudit.Pelaku(user), ct);
        if (hasil.Ralat is not null) return TypedResults.ValidationProblem(hasil.Ralat);
        var segerak = await repo.SegarkanAgensiAsync(hasil.Id, kp, ct);
        return TypedResults.Created($"/api/pemandu/{hasil.Id}", new { id = hasil.Id, segerak.AgensiGagal });
    }

    internal static async Task<(Guid Id, Dictionary<string, string[]>? Ralat)> CiptaRekodAsync(NpgsqlDataSource db, JejakAudit audit,
        string kp, string nama, string? telefon, string? syarikat, string status, string oleh, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        Guid id;
        try
        {
            id = await conn.ExecuteScalarAsync<Guid>(new CommandDefinition("""
                INSERT INTO pemandu.pemandu (no_kp, nama, no_telefon, syarikat_id, status, kod_qr, dicipta_oleh)
                VALUES (@kp, @nama, @telefon, @syarikat, @status, @kod, @oleh) RETURNING id
                """, new { kp, nama, telefon, syarikat, status, kod = RepositoriPemandu.KodQrBaharu(), oleh }, tx, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return (Guid.Empty, new() { ["noKp"] = ["Pemandu dengan no. kad pengenalan ini sudah wujud."] });
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            return (Guid.Empty, new() { ["syarikatId"] = [$"Syarikat {syarikat} tidak wujud."] });
        }
        await audit.RekodAsync(TindakanAuditPdp.PemanduDicipta, id.ToString(), new { nama, noKp = RepositoriPemandu.TopengKp(kp), syarikat, status }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return (id, null);
    }

    private static async Task<IResult> KemasKini(Guid id, PemanduMasuk masuk, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var ralat = Sahkan("000000000000", masuk.Nama, masuk.NoTelefon); // IC cannot change: it identifies the driver to the agencies
        if (!StatusPemandu.Contains(masuk.Status)) ralat["status"] = ["Status tidak sah."];
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        var syarikat = Kosong(masuk.SyarikatId)?.ToUpperInvariant();

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var sebelum = await conn.QuerySingleOrDefaultAsync<(string Nama, string? NoTelefon, string? SyarikatId, string Status)?>(new CommandDefinition(
            "SELECT nama, no_telefon, syarikat_id, status FROM pemandu.pemandu WHERE id = @id FOR UPDATE", new { id }, tx, cancellationToken: ct));
        if (sebelum is null) return TypedResults.NotFound();
        try
        {
            await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE pemandu.pemandu SET nama = @nama, no_telefon = @telefon, syarikat_id = @syarikat, status = @Status, dikemas_kini_pada = now()
                WHERE id = @id
                """, new { id, nama = masuk.Nama.Trim(), telefon = Kosong(masuk.NoTelefon), syarikat, masuk.Status }, tx, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["syarikatId"] = [$"Syarikat {syarikat} tidak wujud."] });
        }
        // Leaving a company or being suspended ends the current vehicle assignment.
        if (syarikat != sebelum.Value.SyarikatId || masuk.Status != "AKTIF")
        {
            await conn.ExecuteAsync(new CommandDefinition("UPDATE pemandu.penugasan SET tamat = now() WHERE pemandu_id = @id AND tamat IS NULL",
                new { id }, tx, cancellationToken: ct));
        }
        await audit.RekodAsync(TindakanAuditPdp.PemanduDikemasKini, id.ToString(),
            new { sebelum = new { sebelum.Value.Nama, sebelum.Value.SyarikatId, sebelum.Value.Status }, selepas = new { nama = masuk.Nama.Trim(), syarikat, masuk.Status } },
            ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Ok();
    }

    private static async Task<IResult> Segerak(Guid id, NpgsqlDataSource db, RepositoriPemandu repo, JejakAudit audit, CancellationToken ct)
    {
        string? kp;
        await using (var conn = await db.OpenConnectionAsync(ct))
        {
            kp = await conn.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT pemandu.kp_buka(no_kp_sulit) FROM pemandu.pemandu WHERE id = @id", new { id }, cancellationToken: ct));
        }
        if (kp is null) return TypedResults.NotFound();
        var hasil = await repo.SegarkanAgensiAsync(id, kp, ct);
        await audit.RekodAsync(TindakanAuditPdp.PemanduDisegerak, id.ToString(), hasil, ct);
        return TypedResults.Ok(hasil);
    }

    private static async Task<IResult> KodQrBaharu(Guid id, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var n = await conn.ExecuteAsync(new CommandDefinition("UPDATE pemandu.pemandu SET kod_qr = @kod, dikemas_kini_pada = now() WHERE id = @id",
            new { id, kod = RepositoriPemandu.KodQrBaharu() }, tx, cancellationToken: ct));
        if (n == 0) return TypedResults.NotFound();
        await audit.RekodAsync(TindakanAuditPdp.KodQrDikeluarkanSemula, id.ToString(), null, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Ok();
    }

    private static async Task<IResult> TambahDisiplin(Guid id, RekodDisiplinMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var ralat = new Dictionary<string, string[]>();
        if ((masuk.Keputusan?.Trim().Length ?? 0) is < 2 or > 200) ralat["keputusan"] = ["Keputusan/tindakan mesti 2 hingga 200 aksara."];
        if (masuk.Tarikh > RepositoriPemandu.HariIniMyt()) ralat["tarikh"] = ["Tarikh tidak boleh pada masa hadapan."];
        if (masuk.Keterangan?.Length > 2000) ralat["keterangan"] = ["Keterangan terlalu panjang."];
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        long rekodId;
        try
        {
            rekodId = await conn.ExecuteScalarAsync<long>(new CommandDefinition("""
                INSERT INTO pemandu.rekod (pemandu_id, jenis, sumber, tarikh, rujukan, keputusan, keterangan, dicipta_oleh)
                VALUES (@id, 'DISIPLIN', 'APAD', @Tarikh, @rujukan, @keputusan, @keterangan, @oleh) RETURNING id
                """, new { id, masuk.Tarikh, rujukan = Kosong(masuk.Rujukan), keputusan = masuk.Keputusan!.Trim(), keterangan = Kosong(masuk.Keterangan), oleh = JejakAudit.Pelaku(user) },
                tx, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            return TypedResults.NotFound();
        }
        await audit.RekodAsync(TindakanAuditPdp.RekodDisiplinDitambah, id.ToString(), new { rekodId, masuk.Tarikh, masuk.Keputusan }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/pemandu/{id}", new { id = rekodId });
    }

    // ---------- QR card ----------

    /// <summary>SVG QR code for the driver's card. Operators only for their own drivers.</summary>
    private static async Task<IResult> KadQr(Guid id, ClaimsPrincipal user, NpgsqlDataSource db, IConfiguration config, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var d = await conn.QuerySingleOrDefaultAsync<(string KodQr, string? SyarikatId)?>(new CommandDefinition(
            "SELECT kod_qr, syarikat_id FROM pemandu.pemandu WHERE id = @id", new { id }, cancellationToken: ct));
        if (d is null || !BolehUrusPemandu(user, d.Value.SyarikatId)) return TypedResults.NotFound();
        var svg = SvgQr(UrlSemakan(config, d.Value.KodQr));
        return TypedResults.Text(svg, "image/svg+xml");
    }

    public static string UrlSemakan(IConfiguration config, string kodQr) =>
        $"{(config["PortalAwam:UrlAsas"] ?? "http://localhost:5200").TrimEnd('/')}/semak/{kodQr}";

    public static string SvgQr(string teks)
    {
        using var gen = new QRCodeGenerator();
        using var data = gen.CreateQrCode(teks, QRCodeGenerator.ECCLevel.M);
        return new SvgQRCode(data).GetGraphic(8);
    }

    /// <summary>Administrators manage every driver; an operator only drivers currently employed by its company. Officers read only.</summary>
    public static bool BolehUrusPemandu(ClaimsPrincipal user, string? syarikatPemandu) =>
        user.IsInRole(Peranan.PentadbirSistem)
        || user.BolehLihatSemuaSyarikat()
        || (user.IsInRole(Peranan.PengendaliSyarikat) && syarikatPemandu is not null && syarikatPemandu == user.SyarikatId());

    // ---------- Assignments ----------

    private static async Task<IResult> Tugaskan(PenugasanMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var no = RujukanEndpoints.NormalkanNoPendaftaran(masuk.NoPendaftaran);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var d = await conn.QuerySingleOrDefaultAsync<(string? SyarikatId, string Status)?>(new CommandDefinition(
            "SELECT syarikat_id, status FROM pemandu.pemandu WHERE id = @id FOR UPDATE", new { id = masuk.PemanduId }, tx, cancellationToken: ct));
        if (d is null || !BolehTugas(user, d.Value.SyarikatId)) return TypedResults.NotFound();
        var k = await conn.QuerySingleOrDefaultAsync<(string SyarikatId, bool Aktif)?>(new CommandDefinition(
            "SELECT syarikat_id, aktif FROM teras.kenderaan WHERE no_pendaftaran = @no FOR UPDATE", new { no }, tx, cancellationToken: ct));

        var ralat = new Dictionary<string, string[]>();
        if (d.Value.Status != "AKTIF") ralat["pemanduId"] = ["Pemandu tidak aktif atau digantung."];
        if (d.Value.SyarikatId is null) ralat["pemanduId"] = ["Pemandu belum didaftarkan di bawah mana-mana syarikat."];
        if (k is null) ralat["noPendaftaran"] = [$"Kenderaan {no} tidak didaftarkan."];
        else if (k.Value.SyarikatId != d.Value.SyarikatId) ralat["noPendaftaran"] = [$"Kenderaan {no} bukan milik syarikat pemandu."];
        else if (!k.Value.Aktif) ralat["noPendaftaran"] = [$"Kenderaan {no} tidak aktif."];
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);

        // A new assignment closes the driver's and the vehicle's open ones (shift change).
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE pemandu.penugasan SET tamat = now() WHERE tamat IS NULL AND (pemandu_id = @id OR no_pendaftaran = @no)",
            new { id = masuk.PemanduId, no }, tx, cancellationToken: ct));
        var tid = await conn.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO pemandu.penugasan (pemandu_id, no_pendaftaran, syarikat_id, dicipta_oleh)
            VALUES (@id, @no, @syarikat, @oleh) RETURNING id
            """, new { id = masuk.PemanduId, no, syarikat = d.Value.SyarikatId, oleh = JejakAudit.Pelaku(user) }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAuditPdp.PemanduDitugaskan, masuk.PemanduId.ToString(), new { penugasanId = tid, no }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/penugasan/{tid}", new { id = tid });
    }

    private static async Task<IResult> TamatTugas(long id, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var t = await conn.QuerySingleOrDefaultAsync<(Guid PemanduId, string SyarikatId)?>(new CommandDefinition(
            "SELECT pemandu_id, syarikat_id FROM pemandu.penugasan WHERE id = @id AND tamat IS NULL FOR UPDATE", new { id }, tx, cancellationToken: ct));
        if (t is null || !BolehTugas(user, t.Value.SyarikatId)) return TypedResults.NotFound();
        await conn.ExecuteAsync(new CommandDefinition("UPDATE pemandu.penugasan SET tamat = now() WHERE id = @id", new { id }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAuditPdp.PenugasanTamat, t.Value.PemanduId.ToString(), new { penugasanId = id }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Ok();
    }

    private static bool BolehTugas(ClaimsPrincipal user, string? syarikat) =>
        user.IsInRole(Peranan.PentadbirSistem) || (syarikat is not null && syarikat == user.SyarikatId() && user.IsInRole(Peranan.PengendaliSyarikat));
}

/// <summary>Audit action codes added by SF-PDP.</summary>
public static class TindakanAuditPdp
{
    public const string PemanduDicipta = "PEMANDU_DICIPTA";
    public const string PemanduDikemasKini = "PEMANDU_DIKEMAS_KINI";
    public const string PemanduDisegerak = "PEMANDU_DISEGERAK_AGENSI";
    public const string PemanduDidaftarPengendali = "PEMANDU_DIDAFTAR_PENGENDALI";
    public const string PemanduDilepaskan = "PEMANDU_DILEPASKAN";
    public const string KodQrDikeluarkanSemula = "KOD_QR_DIKELUARKAN_SEMULA";
    public const string RekodDisiplinDitambah = "REKOD_DISIPLIN_DITAMBAH";
    public const string PemanduDitugaskan = "PEMANDU_DITUGASKAN";
    public const string PenugasanTamat = "PENUGASAN_TAMAT";
    public const string CarianPemandu = "CARIAN_PEMANDU";
    public const string BilDijana = "BIL_DIJANA";
    public const string BilDibayar = "BIL_DIBAYAR";
    public const string BilDibatalkan = "BIL_DIBATALKAN";
    public const string AduanDikemasKini = "ADUAN_DIKEMAS_KINI";
    public const string PengumumanDicipta = "PENGUMUMAN_DICIPTA";
    public const string PengumumanDikemasKini = "PENGUMUMAN_DIKEMAS_KINI";
    public const string UjiCapaianIntegrasi = "UJI_CAPAIAN_INTEGRASI";
}
