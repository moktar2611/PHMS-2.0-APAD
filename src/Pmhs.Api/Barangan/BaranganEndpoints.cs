using System.Security.Claims;
using System.Security.Cryptography;
using Dapper;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Bas;
using Pmhs.Api.Integrasi;
using Pmhs.Api.PapanPemuka;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Barangan;

public sealed record PenghantaranMasuk(
    string NoPendaftaran, string JenisMuatan, int BeratMuatanKg, string AsalNama, double? AsalLatitud, double? AsalLongitud,
    string DestinasiNama, double DestinasiLatitud, double DestinasiLongitud, DateTimeOffset? RancangBertolak = null,
    DateTimeOffset? EtaRancang = null, string? KeteranganMuatan = null, string? NoUn = null, Guid? PemanduId = null);

public sealed record Penghantaran
{
    public long Id { get; init; }
    public string NoRujukan { get; init; } = "";
    public string SyarikatId { get; init; } = "";
    public string NoPendaftaran { get; init; } = "";
    public Guid? PemanduId { get; init; }
    public string? NamaPemandu { get; init; }
    public string JenisMuatan { get; init; } = "";
    public string? KeteranganMuatan { get; init; }
    public string? NoUn { get; init; }
    public int BeratMuatanKg { get; init; }
    public bool LebihMuatan { get; init; }
    public int? BtmKg { get; init; }
    public int? BdmKg { get; init; }
    public string AsalNama { get; init; } = "";
    public double? AsalLatitud { get; init; }
    public double? AsalLongitud { get; init; }
    public string DestinasiNama { get; init; } = "";
    public double DestinasiLatitud { get; init; }
    public double DestinasiLongitud { get; init; }
    public DateTimeOffset? RancangBertolak { get; init; }
    public DateTimeOffset? EtaRancang { get; init; }
    public string Status { get; init; } = "";
    public DateTimeOffset? SebenarBertolak { get; init; }
    public DateTimeOffset? SebenarTiba { get; init; }
    public DateTimeOffset? EtaSemasa { get; init; }
    public double? JarakBakiKm { get; init; }
    public DateTimeOffset? EtaDikiraPada { get; init; }
    public string? SebabBatal { get; init; }
    public DateTimeOffset DiciptaPada { get; init; }
}

public sealed record KenderaanBarangan
{
    public string NoPendaftaran { get; init; } = "";
    public string SyarikatId { get; init; } = "";
    public string? NamaSyarikat { get; init; }
    public string ModKod { get; init; } = "";
    public string? KategoriPermit { get; init; }
    public string? NoPermit { get; init; }
    public DateOnly? PermitLuput { get; init; }
    public int? KapasitiPenumpang { get; init; }
    public int? BtmKg { get; init; }
    public int? BdmKg { get; init; }
    public DateOnly? PuspakomLuput { get; init; }
    public string? PuspakomKeputusan { get; init; }
    public DateTimeOffset? PuspakomDisemakPada { get; init; }
    public string StatusPermit { get; init; } = "";
    public string StatusPuspakom { get; init; } = "";
    public string? PenghantaranSemasa { get; init; }
}

public sealed record StatusPuspakom(DateOnly? TarikhLuput, string Keputusan);

/// <summary>PUSPAKOM: latest periodic inspection of a commercial vehicle.</summary>
public interface IPuspakom : ISambunganAgensi
{
    Task<StatusPuspakom?> SemakPemeriksaanAsync(string noPendaftaran, CancellationToken ct);
}

/// <summary>
/// STUB until APAD obtains PUSPAKOM access. Deterministic from the plate's last digit: 0 = no record, 1 = expired,
/// 2 = failed, otherwise passed and valid for 30 × digit days.
/// </summary>
public sealed class StubPuspakom(TetapanIntegrasi t) : StubAgensi(t), IPuspakom
{
    public override string Kod => "PUSPAKOM";
    public override string Nama => "PUSPAKOM (pemeriksaan berkala)";

    public Task<StatusPuspakom?> SemakPemeriksaanAsync(string noPendaftaran, CancellationToken ct)
    {
        GagalJikaDiminta();
        var akhir = noPendaftaran.LastOrDefault(char.IsDigit);
        var d = akhir == default ? 5 : akhir - '0';
        StatusPuspakom? s = d switch
        {
            0 => null,
            1 => new StatusPuspakom(Hari(-20), "LULUS"),
            2 => new StatusPuspakom(Hari(-3), "GAGAL"),
            _ => new StatusPuspakom(Hari(30 * d), "LULUS"),
        };
        return Task.FromResult(s);
    }
}

/// <summary>
/// Mod Kenderaan Barangan (SF-BRG): deliveries with declared load (checked against BTM/BDM), live ETA from telematics,
/// and the document compliance list (permit LA/LC, PUSPAKOM) for every commercial vehicle.
/// </summary>
public static class BaranganEndpoints
{
    public static readonly string[] JenisMuatan = ["AM", "BERBAHAYA", "MUDAH_ROSAK", "PUKAL", "KONTENA", "KENDERAAN", "LAIN"];

    public static IEndpointRouteBuilder MapBarangan(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/barangan").WithTags("Mod Barangan");
        var baca = g.MapGroup("").RequireAuthorization(Polisi.PemantauanTelematik);
        baca.MapGet("/penghantaran", Senarai);
        baca.MapGet("/penghantaran/{id:long}", Butiran);
        baca.MapGet("/pematuhan-kenderaan", PematuhanKenderaan);

        var urus = g.MapGroup("").RequireAuthorization(Polisi.UrusOperasi);
        urus.MapPost("/penghantaran", Cipta);
        urus.MapPost("/penghantaran/{id:long}/mula", Mula);
        urus.MapPost("/penghantaran/{id:long}/tiba", Tiba);
        urus.MapPost("/penghantaran/{id:long}/batal", Batal);

        g.MapPost("/kenderaan/{no}/semak-puspakom", SemakPuspakom).RequireAuthorization(Polisi.UrusHentian);
        return app;
    }

    private static string? SyarikatPenyunting(ClaimsPrincipal user) =>
        user.IsInRole(Peranan.PentadbirSistem) || user.IsInRole(Peranan.PegawaiBppp) ? null : user.SyarikatId();

    private const string Pilih = """
        SELECT p.id AS Id, p.no_rujukan AS NoRujukan, p.syarikat_id AS SyarikatId, p.no_pendaftaran AS NoPendaftaran,
               p.pemandu_id AS PemanduId, d.nama AS NamaPemandu, p.jenis_muatan AS JenisMuatan, p.keterangan_muatan AS KeteranganMuatan,
               p.no_un AS NoUn, p.berat_muatan_kg AS BeratMuatanKg, p.lebih_muatan AS LebihMuatan, k.btm_kg AS BtmKg, k.bdm_kg AS BdmKg,
               p.asal_nama AS AsalNama, ST_Y(p.asal_lokasi::geometry) AS AsalLatitud, ST_X(p.asal_lokasi::geometry) AS AsalLongitud,
               p.destinasi_nama AS DestinasiNama, ST_Y(p.destinasi_lokasi::geometry) AS DestinasiLatitud,
               ST_X(p.destinasi_lokasi::geometry) AS DestinasiLongitud, p.rancang_bertolak AS RancangBertolak, p.eta_rancang AS EtaRancang,
               p.status AS Status, p.sebenar_bertolak AS SebenarBertolak, p.sebenar_tiba AS SebenarTiba, p.eta_semasa AS EtaSemasa,
               p.jarak_baki_km::float8 AS JarakBakiKm, p.eta_dikira_pada AS EtaDikiraPada, p.sebab_batal AS SebabBatal, p.dicipta_pada AS DiciptaPada
        FROM barangan.penghantaran p
        JOIN teras.kenderaan k ON k.no_pendaftaran = p.no_pendaftaran
        LEFT JOIN pemandu.pemandu d ON d.id = p.pemandu_id

        """;

    private static async Task<IResult> Senarai(string? syarikat, string? status, bool? semua, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, syarikat, out var skop)) return TypedResults.Forbid();
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<Penghantaran>(new CommandDefinition(Pilih + """
            WHERE (@Skop::text IS NULL OR p.syarikat_id = @Skop)
              AND (@Status::text IS NULL OR p.status = @Status)
              AND (@Semua OR p.status IN ('DIRANCANG', 'DALAM_PERJALANAN') OR p.dikemas_kini_pada > now() - INTERVAL '3 days')
            ORDER BY (p.status = 'DALAM_PERJALANAN') DESC, p.dicipta_pada DESC LIMIT 2000
            """, new { Skop = skop, Status = RujukanEndpoints.Kosong(status)?.ToUpperInvariant(), Semua = semua ?? false }, cancellationToken: ct)));
    }

    private static async Task<Penghantaran?> SatuAsync(NpgsqlConnection conn, long id, ClaimsPrincipal user, CancellationToken ct)
    {
        var p = await conn.QuerySingleOrDefaultAsync<Penghantaran>(new CommandDefinition(Pilih + "WHERE p.id = @id", new { id }, cancellationToken: ct));
        if (p is null || !PapanPemukaEndpoints.SkopSyarikat(user, null, out var skop) || (skop is not null && skop != p.SyarikatId)) return null;
        return p;
    }

    private static async Task<IResult> Butiran(long id, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await SatuAsync(conn, id, user, ct) is { } p ? TypedResults.Ok(p) : TypedResults.NotFound();
    }

    internal static Dictionary<string, string[]> Sahkan(PenghantaranMasuk m)
    {
        var ralat = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(m.NoPendaftaran)) ralat["noPendaftaran"] = ["Pilih kenderaan."];
        if (!JenisMuatan.Contains(m.JenisMuatan)) ralat["jenisMuatan"] = ["Jenis muatan tidak dikenali."];
        if (m.BeratMuatanKg is < 1 or > 100_000) ralat["beratMuatanKg"] = ["Berat muatan mesti antara 1 dan 100,000 kg."];
        if ((m.AsalNama?.Trim().Length ?? 0) is < 2 or > 200) ralat["asalNama"] = ["Nyatakan tempat asal (2 hingga 200 aksara)."];
        if ((m.DestinasiNama?.Trim().Length ?? 0) is < 2 or > 200) ralat["destinasiNama"] = ["Nyatakan destinasi (2 hingga 200 aksara)."];
        if ((m.AsalLatitud is null) != (m.AsalLongitud is null) || m.AsalLatitud is < -90 or > 90 || m.AsalLongitud is < -180 or > 180)
            ralat["asalLatitud"] = ["Koordinat asal tidak lengkap atau tidak sah."];
        if (m.DestinasiLatitud is < -90 or > 90 || m.DestinasiLongitud is < -180 or > 180 || (m.DestinasiLatitud == 0 && m.DestinasiLongitud == 0))
            ralat["destinasiLatitud"] = ["Koordinat destinasi wajib dan mesti sah."];
        if (m.JenisMuatan == "BERBAHAYA" && !System.Text.RegularExpressions.Regex.IsMatch(m.NoUn?.Trim().ToUpperInvariant() ?? "", "^UN[0-9]{4}$"))
            ralat["noUn"] = ["Muatan berbahaya memerlukan nombor UN (cth. UN1203)."];
        if (m.JenisMuatan != "BERBAHAYA" && !string.IsNullOrWhiteSpace(m.NoUn)) ralat["noUn"] = ["Nombor UN hanya bagi muatan berbahaya."];
        if (m.EtaRancang is { } e && m.RancangBertolak is { } r && e <= r) ralat["etaRancang"] = ["ETA mesti selepas masa bertolak."];
        if (m.KeteranganMuatan?.Length > 500) ralat["keteranganMuatan"] = ["Keterangan muatan maksimum 500 aksara."];
        return ralat;
    }

    private static async Task<IResult> Cipta(PenghantaranMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var ralat = Sahkan(masuk);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        var no = RujukanEndpoints.NormalkanNoPendaftaran(masuk.NoPendaftaran);
        await using var conn = await db.OpenConnectionAsync(ct);
        var k = await conn.QuerySingleOrDefaultAsync<(string SyarikatId, string ModKod, int? Btm, int? Bdm)?>(new CommandDefinition(
            "SELECT syarikat_id, mod_kod, btm_kg, bdm_kg FROM teras.kenderaan WHERE no_pendaftaran = @no AND aktif", new { no }, cancellationToken: ct));
        if (k is null || (SyarikatPenyunting(user) is { } s && s != k.Value.SyarikatId))
            return BasEndpoints.Ralat("noPendaftaran", "Kenderaan tidak didaftarkan atau bukan milik syarikat anda.");
        if (k.Value.ModKod != "BARANGAN") return BasEndpoints.Ralat("noPendaftaran", "Kenderaan ini bukan kenderaan barangan.");
        if (masuk.PemanduId is { } pid)
        {
            var milik = await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
                "SELECT syarikat_id FROM pemandu.pemandu WHERE id = @pid AND status = 'AKTIF'", new { pid }, cancellationToken: ct));
            if (milik != k.Value.SyarikatId) return BasEndpoints.Ralat("pemanduId", "Pemandu tidak aktif atau bukan pemandu syarikat ini.");
        }
        var lebih = PenilaiPenghantaran.LebihMuatan(masuk.BeratMuatanKg, k.Value.Btm, k.Value.Bdm) ?? false;

        await using var tx = await conn.BeginTransactionAsync(ct);
        var rujukan = $"BRG-{DateTime.UtcNow.AddHours(8):yyMMdd}-{Convert.ToHexString(RandomNumberGenerator.GetBytes(3))}";
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO barangan.penghantaran (no_rujukan, syarikat_id, no_pendaftaran, pemandu_id, jenis_muatan, keterangan_muatan, no_un,
                berat_muatan_kg, lebih_muatan, asal_nama, asal_lokasi, destinasi_nama, destinasi_lokasi, rancang_bertolak, eta_rancang, dicipta_oleh)
            VALUES (@Rujukan, @Syarikat, @No, @PemanduId, @JenisMuatan, @Keterangan, @NoUn, @BeratMuatanKg, @Lebih, @AsalNama,
                CASE WHEN @AsalLatitud::float8 IS NULL THEN NULL ELSE ST_SetSRID(ST_MakePoint(@AsalLongitud, @AsalLatitud), 4326)::geography END,
                @DestinasiNama, ST_SetSRID(ST_MakePoint(@DestinasiLongitud, @DestinasiLatitud), 4326)::geography,
                @RancangBertolak, @EtaRancang, @Oleh)
            RETURNING id
            """, new
        {
            Rujukan = rujukan,
            Syarikat = k.Value.SyarikatId,
            No = no,
            masuk.PemanduId,
            masuk.JenisMuatan,
            Keterangan = RujukanEndpoints.Kosong(masuk.KeteranganMuatan),
            NoUn = RujukanEndpoints.Kosong(masuk.NoUn)?.ToUpperInvariant(),
            masuk.BeratMuatanKg,
            Lebih = lebih,
            AsalNama = masuk.AsalNama.Trim(),
            masuk.AsalLatitud,
            masuk.AsalLongitud,
            DestinasiNama = masuk.DestinasiNama.Trim(),
            masuk.DestinasiLatitud,
            masuk.DestinasiLongitud,
            RancangBertolak = masuk.RancangBertolak?.UtcDateTime,
            EtaRancang = masuk.EtaRancang?.UtcDateTime,
            Oleh = JejakAudit.Pelaku(user),
        }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAuditBas.PenghantaranDicipta, rujukan, new { id, no, masuk.JenisMuatan, masuk.BeratMuatanKg, lebihMuatan = lebih }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/barangan/penghantaran/{id}", new { id, noRujukan = rujukan, lebihMuatan = lebih });
    }

    /// <summary>Manual status changes for when telematics is late or missing. The evaluator does the same automatically.</summary>
    private static async Task<IResult> Mula(long id, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct) =>
        await TukarStatus(id, user, db, audit, "DIRANCANG", "DALAM_PERJALANAN", "sebenar_bertolak = now()", null, ct);

    private static async Task<IResult> Tiba(long id, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct) =>
        await TukarStatus(id, user, db, audit, "DALAM_PERJALANAN", "TIBA", "sebenar_tiba = now(), eta_semasa = now(), jarak_baki_km = 0", null, ct);

    private static async Task<IResult> Batal(long id, BatalMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var sebab = masuk.Sebab?.Trim() ?? "";
        if (sebab.Length is < 5 or > 500) return BasEndpoints.Ralat("sebab", "Nyatakan sebab pembatalan (5 hingga 500 aksara).");
        return await TukarStatus(id, user, db, audit, "DIRANCANG", "DIBATALKAN", "sebab_batal = @Sebab", sebab, ct);
    }

    private static async Task<IResult> TukarStatus(long id, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, string dari, string ke,
        string set, string? sebab, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var p = await SatuAsync(conn, id, user, ct);
        if (p is null || (SyarikatPenyunting(user) is { } s && s != p.SyarikatId)) return TypedResults.NotFound();
        if (p.Status != dari) return BasEndpoints.Ralat("status", $"Tindakan ini hanya bagi penghantaran berstatus {dari}.");
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await conn.ExecuteAsync(new CommandDefinition($"""
                UPDATE barangan.penghantaran SET status = @Ke, {set}, dikemas_kini_pada = now() WHERE id = @Id AND status = @Dari
                """, new { Id = id, Ke = ke, Dari = dari, Sebab = sebab }, tx, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return BasEndpoints.Ralat("status", "Kenderaan ini sedang membuat penghantaran lain. Tandakan penghantaran itu tiba dahulu.");
        }
        await audit.RekodAsync(TindakanAuditBas.PenghantaranDikemasKini, p.NoRujukan, new { dari, ke, sebab }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    /// <summary>
    /// Document compliance for commercial vehicles (permit and PUSPAKOM), with TAMAT / HAMPIR_TAMAT / SAH / TIADA_REKOD.
    /// ?kumpulan=BARANGAN or BAS narrows by permit group; default is every vehicle in the bus and goods modes.
    /// </summary>
    private static async Task<IResult> PematuhanKenderaan(string? syarikat, string? kumpulan, ClaimsPrincipal user, NpgsqlDataSource db, TimeProvider masa, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, syarikat, out var skop)) return TypedResults.Forbid();
        await using var conn = await db.OpenConnectionAsync(ct);
        var p = await ParameterSistem.BacaAsync(conn, ct);
        var hari = p.GetValueOrDefault(KunciParameterBas.HariAmaranTamat, 30);
        var kini = PenilaiOperasi.TarikhTempatan(masa.GetUtcNow());
        var rows = await conn.QueryAsync<KenderaanBarangan>(new CommandDefinition("""
            SELECT k.no_pendaftaran AS NoPendaftaran, k.syarikat_id AS SyarikatId, s.nama AS NamaSyarikat, k.mod_kod AS ModKod,
                   k.kategori_permit AS KategoriPermit, k.no_permit AS NoPermit, k.permit_luput AS PermitLuput,
                   k.kapasiti_penumpang::int AS KapasitiPenumpang, k.btm_kg AS BtmKg, k.bdm_kg AS BdmKg,
                   k.puspakom_luput AS PuspakomLuput, k.puspakom_keputusan AS PuspakomKeputusan, k.puspakom_disemak_pada AS PuspakomDisemakPada,
                   CASE WHEN k.permit_luput IS NULL THEN 'TIADA_REKOD' WHEN k.permit_luput < @Kini THEN 'TAMAT'
                        WHEN k.permit_luput < @Kini + @Hari THEN 'HAMPIR_TAMAT' ELSE 'SAH' END AS StatusPermit,
                   CASE WHEN k.puspakom_keputusan = 'GAGAL' THEN 'GAGAL' WHEN k.puspakom_luput IS NULL THEN 'TIADA_REKOD'
                        WHEN k.puspakom_luput < @Kini THEN 'TAMAT' WHEN k.puspakom_luput < @Kini + @Hari THEN 'HAMPIR_TAMAT' ELSE 'SAH' END AS StatusPuspakom,
                   (SELECT no_rujukan FROM barangan.penghantaran x WHERE x.no_pendaftaran = k.no_pendaftaran AND x.status = 'DALAM_PERJALANAN') AS PenghantaranSemasa
            FROM teras.kenderaan k
            JOIN teras.syarikat s ON s.id = k.syarikat_id
            LEFT JOIN teras.kategori_permit kp ON kp.kod = k.kategori_permit
            WHERE k.aktif AND (@Skop::text IS NULL OR k.syarikat_id = @Skop)
              AND (k.mod_kod LIKE 'BAS%' OR k.mod_kod = 'BARANGAN')
              AND (@Kumpulan::text IS NULL OR COALESCE(kp.kumpulan, CASE WHEN k.mod_kod = 'BARANGAN' THEN 'BARANGAN' ELSE 'BAS' END) = @Kumpulan)
            ORDER BY (k.permit_luput < @Kini OR k.puspakom_luput < @Kini OR k.puspakom_keputusan = 'GAGAL') DESC NULLS LAST, k.no_pendaftaran
            LIMIT 5000
            """, new { Kini = kini, Hari = hari, Skop = skop, Kumpulan = RujukanEndpoints.Kosong(kumpulan)?.ToUpperInvariant() }, cancellationToken: ct));
        return TypedResults.Ok(rows);
    }

    private static async Task<IResult> SemakPuspakom(string no, IPuspakom puspakom, PencatatIntegrasi pencatat, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        no = RujukanEndpoints.NormalkanNoPendaftaran(no);
        await using var conn = await db.OpenConnectionAsync(ct);
        if (!await conn.ExecuteScalarAsync<bool>(new CommandDefinition("SELECT EXISTS (SELECT 1 FROM teras.kenderaan WHERE no_pendaftaran = @no)", new { no }, cancellationToken: ct)))
            return TypedResults.NotFound();
        StatusPuspakom? s;
        try
        {
            s = await pencatat.PanggilAsync(puspakom.Kod, "semak-pemeriksaan", null, c => puspakom.SemakPemeriksaanAsync(no, c), ct);
        }
        catch (AgensiTidakTersediaException e)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status502BadGateway, title: "PUSPAKOM tidak dapat dihubungi", detail: e.Message);
        }
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE teras.kenderaan SET puspakom_luput = @Luput, puspakom_keputusan = @Keputusan, puspakom_disemak_pada = now(), dikemas_kini_pada = now()
            WHERE no_pendaftaran = @no
            """, new { no, Luput = s?.TarikhLuput, Keputusan = s?.Keputusan }, cancellationToken: ct));
        await audit.RekodAsync(TindakanAuditBas.PuspakomDisemak, no, s, ct);
        return TypedResults.Ok(new { noPendaftaran = no, tarikhLuput = s?.TarikhLuput, keputusan = s?.Keputusan ?? "TIADA_REKOD" });
    }
}
