using System.Text.RegularExpressions;
using Dapper;
using Npgsql;
using Pmhs.Api.Auth;

namespace Pmhs.Api.Pentadbiran;

public sealed record Syarikat(string Id, string Nama, string? NoLesen, bool Aktif, int BilanganKenderaan,
    DateTimeOffset DiciptaPada, DateTimeOffset DikemasKiniPada);

public sealed record SyarikatMasuk(string Id, string Nama, string? NoLesen, bool Aktif = true);

public sealed record ModKenderaan(string Kod, string Nama, int HadLajuLalaiKmj, bool Aktif = true, int Susunan = 100);

public sealed record ModKenderaanMasuk(string Kod, string Nama, int HadLajuLalaiKmj, bool Aktif = true, int Susunan = 100);

public sealed record Kenderaan(string NoPendaftaran, string SyarikatId, string? NamaSyarikat, string ModKod,
    int? HadLajuKmj, int HadLajuBerkesanKmj, bool Aktif, DateTimeOffset DiciptaPada, DateTimeOffset DikemasKiniPada,
    string? KategoriPermit = null, string? NoPermit = null, DateOnly? PermitLuput = null, int? KapasitiPenumpang = null,
    int? BtmKg = null, int? BdmKg = null, DateOnly? PuspakomLuput = null, string? PuspakomKeputusan = null,
    string? JenisTenaga = null, int? TahunDibuat = null);

/// <summary>Since Mod Bas/Barangan (V0005) a vehicle also carries its permit, passenger capacity, BTM/BDM and PUSPAKOM status.</summary>
/// <summary>Since Pelepasan Karbon (V0016) also its energy type (null = the mode's baseline energy) and year of manufacture.</summary>
public sealed record KenderaanMasuk(string NoPendaftaran, string SyarikatId, string ModKod, int? HadLajuKmj, bool Aktif = true,
    string? KategoriPermit = null, string? NoPermit = null, DateOnly? PermitLuput = null, int? KapasitiPenumpang = null,
    int? BtmKg = null, int? BdmKg = null, DateOnly? PuspakomLuput = null, string? PuspakomKeputusan = null,
    string? JenisTenaga = null, int? TahunDibuat = null);

public sealed record KategoriPermit(string Kod, string Nama, string Kumpulan, string ModKod, string? Keterangan, string? SumberUrl);

/// <summary>Kumpulan decides which module treats the category: BAS (Mod Bas), BARANGAN (Mod Barangan), PELANCONGAN (Mod Pelancongan), TEKSI (Mod Teksi & Kereta Sewa), EHAILING (Mod E-Hailing).</summary>
public sealed record KategoriPermitMasuk(string Kod, string Nama, string Kumpulan, string ModKod, string? Keterangan = null, string? SumberUrl = null);

/// <summary>Value in display units: for a decimal setting send 1.25, not the stored 125.</summary>
public sealed record ParameterMasuk(decimal Nilai);

/// <summary>Master data managed in the Modul Pentadbiran: operators, vehicles, parameters, audit trail.</summary>
public static partial class RujukanEndpoints
{
    public static RouteGroupBuilder MapRujukan(this RouteGroupBuilder admin)
    {
        admin.MapGet("/syarikat", SenaraiSyarikat);
        admin.MapPost("/syarikat", CiptaSyarikat);
        admin.MapPut("/syarikat/{id}", KemasKiniSyarikat);

        admin.MapGet("/mod-kenderaan", SenaraiMod);
        admin.MapPost("/mod-kenderaan", CiptaMod);
        admin.MapPut("/mod-kenderaan/{kod}", KemasKiniMod);
        admin.MapGet("/kategori-permit", SenaraiKategoriPermit);
        admin.MapPost("/kategori-permit", CiptaKategori);
        admin.MapPut("/kategori-permit/{kod}", KemasKiniKategori);
        admin.MapDelete("/kategori-permit/{kod}", PadamKategori);
        admin.MapGet("/kenderaan", SenaraiKenderaan);
        admin.MapPost("/kenderaan", CiptaKenderaan);
        admin.MapPut("/kenderaan/{noPendaftaran}", KemasKiniKenderaan);

        admin.MapGet("/parameter", SenaraiParameter);
        admin.MapPut("/parameter/{kunci}", KemasKiniParameter);

        admin.MapGet("/audit", SenaraiAudit);
        return admin;
    }

    // ---------- Syarikat ----------

    public static string NormalkanIdSyarikat(string? id) => (id ?? "").Trim().ToUpperInvariant();

    /// <summary>"wxy 1234" and "WXY-1234" are stored as "WXY1234".</summary>
    public static string NormalkanNoPendaftaran(string? no) => BukanAlnum().Replace((no ?? "").ToUpperInvariant(), "");

    internal static Dictionary<string, string[]> SahkanSyarikat(SyarikatMasuk s)
    {
        var ralat = new Dictionary<string, string[]>();
        if (!IdSyarikatSah().IsMatch(NormalkanIdSyarikat(s.Id)))
            ralat["id"] = ["ID syarikat mesti 2 hingga 32 aksara: huruf, nombor atau tanda sempang."];
        var nama = s.Nama?.Trim() ?? "";
        if (nama.Length is < 2 or > 200) ralat["nama"] = ["Nama syarikat mesti 2 hingga 200 aksara."];
        if (s.NoLesen?.Trim().Length > 64) ralat["noLesen"] = ["No. lesen tidak boleh melebihi 64 aksara."];
        return ralat;
    }

    private const string PilihSyarikat = """
        SELECT s.id AS Id, s.nama AS Nama, s.no_lesen AS NoLesen, s.aktif AS Aktif,
               (SELECT count(*)::int FROM teras.kenderaan k WHERE k.syarikat_id = s.id) AS BilanganKenderaan,
               s.dicipta_pada AS DiciptaPada, s.dikemas_kini_pada AS DikemasKiniPada
        FROM teras.syarikat s
        """;

    private static async Task<IResult> SenaraiSyarikat(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<Syarikat>(new CommandDefinition(PilihSyarikat + " ORDER BY s.id", cancellationToken: ct)));
    }

    private static async Task<IResult> CiptaSyarikat(SyarikatMasuk masuk, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var ralat = SahkanSyarikat(masuk);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        var s = masuk with { Id = NormalkanIdSyarikat(masuk.Id), Nama = masuk.Nama.Trim(), NoLesen = Kosong(masuk.NoLesen) };

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "INSERT INTO teras.syarikat (id, nama, no_lesen, aktif) VALUES (@Id, @Nama, @NoLesen, @Aktif)", s, tx, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["id"] = [$"Syarikat {s.Id} sudah wujud."] });
        }
        await audit.RekodAsync(TindakanAudit.SyarikatDicipta, s.Id, s, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/pentadbiran/syarikat/{s.Id}", s);
    }

    private static async Task<IResult> KemasKiniSyarikat(string id, SyarikatMasuk masuk, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        id = NormalkanIdSyarikat(id);
        var ralat = SahkanSyarikat(masuk with { Id = id });
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        var s = new SyarikatMasuk(id, masuk.Nama.Trim(), Kosong(masuk.NoLesen), masuk.Aktif);

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var sebelum = await conn.QuerySingleOrDefaultAsync<SyarikatMasuk>(new CommandDefinition(
            "SELECT id AS Id, nama AS Nama, no_lesen AS NoLesen, aktif AS Aktif FROM teras.syarikat WHERE id = @id FOR UPDATE",
            new { id }, tx, cancellationToken: ct));
        if (sebelum is null) return TypedResults.NotFound();

        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE teras.syarikat SET nama = @Nama, no_lesen = @NoLesen, aktif = @Aktif, dikemas_kini_pada = now()
            WHERE id = @Id
            """, s, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAudit.SyarikatDikemasKini, id, new { sebelum, selepas = s }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(s);
    }

    // ---------- Kenderaan ----------

    private static async Task<IResult> SenaraiMod(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<ModKenderaan>(new CommandDefinition("""
            SELECT kod AS Kod, nama AS Nama, had_laju_lalai_kmj::int AS HadLajuLalaiKmj, aktif AS Aktif, susunan::int AS Susunan
            FROM teras.mod_kenderaan ORDER BY susunan, nama
            """, cancellationToken: ct)));
    }

    internal static Dictionary<string, string[]> SahkanMod(ModKenderaanMasuk m)
    {
        var ralat = new Dictionary<string, string[]>();
        if (!KodModSah().IsMatch((m.Kod ?? "").Trim().ToUpperInvariant()))
            ralat["kod"] = ["Kod mod mesti 2 hingga 32 aksara: huruf besar, nombor atau garis bawah."];
        if ((m.Nama?.Trim().Length ?? 0) is < 2 or > 100) ralat["nama"] = ["Nama mod mesti 2 hingga 100 aksara."];
        if (m.HadLajuLalaiKmj is < 20 or > 200) ralat["hadLajuLalaiKmj"] = ["Had laju lalai mesti antara 20 dan 200 km/j."];
        if (m.Susunan is < 0 or > 9999) ralat["susunan"] = ["Susunan mesti antara 0 dan 9999."];
        return ralat;
    }

    private static Task<IResult> CiptaMod(ModKenderaanMasuk masuk, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct) =>
        SimpanMod(null, masuk, db, audit, ct);

    private static Task<IResult> KemasKiniMod(string kod, ModKenderaanMasuk masuk, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct) =>
        SimpanMod(kod.Trim().ToUpperInvariant(), masuk with { Kod = kod }, db, audit, ct);

    private static async Task<IResult> SimpanMod(string? sedia, ModKenderaanMasuk masuk, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var ralat = SahkanMod(masuk);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        var m = masuk with { Kod = masuk.Kod.Trim().ToUpperInvariant(), Nama = masuk.Nama.Trim() };

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        ModKenderaanMasuk? sebelum = null;
        if (sedia is null)
        {
            try
            {
                await conn.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO teras.mod_kenderaan (kod, nama, had_laju_lalai_kmj, aktif, susunan)
                    VALUES (@Kod, @Nama, @HadLajuLalaiKmj, @Aktif, @Susunan)
                    """, m, tx, cancellationToken: ct));
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["kod"] = [$"Mod {m.Kod} sudah wujud."] });
            }
        }
        else
        {
            sebelum = await conn.QuerySingleOrDefaultAsync<ModKenderaanMasuk>(new CommandDefinition("""
                SELECT kod AS Kod, nama AS Nama, had_laju_lalai_kmj::int AS HadLajuLalaiKmj, aktif AS Aktif, susunan::int AS Susunan
                FROM teras.mod_kenderaan WHERE kod = @sedia FOR UPDATE
                """, new { sedia }, tx, cancellationToken: ct));
            if (sebelum is null) return TypedResults.NotFound();
            await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE teras.mod_kenderaan SET nama = @Nama, had_laju_lalai_kmj = @HadLajuLalaiKmj, aktif = @Aktif, susunan = @Susunan
                WHERE kod = @Kod
                """, m, tx, cancellationToken: ct));
        }

        await audit.RekodAsync(sedia is null ? TindakanAudit.ModKenderaanDicipta : TindakanAudit.ModKenderaanDikemasKini, m.Kod,
            sedia is null ? m : new { sebelum, selepas = m }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return sedia is null ? TypedResults.Created($"/api/pentadbiran/mod-kenderaan/{m.Kod}", m) : TypedResults.Ok(m);
    }

    internal static async Task<IResult> SenaraiKategoriPermit(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<KategoriPermit>(new CommandDefinition(
            "SELECT kod AS Kod, nama AS Nama, kumpulan AS Kumpulan, mod_kod AS ModKod, keterangan AS Keterangan, sumber_url AS SumberUrl FROM teras.kategori_permit ORDER BY kumpulan, kod",
            cancellationToken: ct)));
    }

    // ---------- Kategori permit (master data, editable since V0007; modes are edited above) ----------

    public static readonly string[] KumpulanPermit = ["BAS", "BARANGAN", "PELANCONGAN", "TEKSI", "EHAILING"];

    internal static string NormalkanKod(string? kod) => (kod ?? "").Trim().ToUpperInvariant();

    internal static Dictionary<string, string[]> SahkanKategori(KategoriPermitMasuk k)
    {
        var r = new Dictionary<string, string[]>();
        if (!KodRujukanSah().IsMatch(NormalkanKod(k.Kod))) r["kod"] = ["Kod mesti 2 hingga 32 aksara: huruf besar, nombor atau _."];
        if ((k.Nama?.Trim().Length ?? 0) is < 2 or > 100) r["nama"] = ["Nama mesti 2 hingga 100 aksara."];
        if (!KumpulanPermit.Contains(k.Kumpulan)) r["kumpulan"] = ["Kumpulan mesti BAS, BARANGAN, PELANCONGAN, TEKSI atau EHAILING."];
        if (string.IsNullOrWhiteSpace(k.ModKod)) r["modKod"] = ["Pilih mod kenderaan."];
        if ((k.Keterangan?.Trim().Length ?? 0) > 1000) r["keterangan"] = ["Keterangan tidak boleh melebihi 1000 aksara."];
        if (!string.IsNullOrWhiteSpace(k.SumberUrl) && !k.SumberUrl.Trim().StartsWith("http", StringComparison.OrdinalIgnoreCase))
            r["sumberUrl"] = ["URL sumber mesti bermula dengan http:// atau https://."];
        return r;
    }

    private static async Task<IResult> CiptaKategori(KategoriPermitMasuk masuk, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct) =>
        await SimpanKategori(null, masuk, db, audit, ct);

    private static async Task<IResult> KemasKiniKategori(string kod, KategoriPermitMasuk masuk, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct) =>
        await SimpanKategori(NormalkanKod(kod), masuk with { Kod = kod }, db, audit, ct);

    private static async Task<IResult> SimpanKategori(string? sedia, KategoriPermitMasuk masuk, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var ralat = SahkanKategori(masuk);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        var k = masuk with
        {
            Kod = NormalkanKod(masuk.Kod),
            Nama = masuk.Nama.Trim(),
            ModKod = masuk.ModKod.Trim(),
            Keterangan = string.IsNullOrWhiteSpace(masuk.Keterangan) ? null : masuk.Keterangan.Trim(),
            SumberUrl = string.IsNullOrWhiteSpace(masuk.SumberUrl) ? null : masuk.SumberUrl.Trim()
        };
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        KategoriPermit? sebelum = null;
        try
        {
            if (sedia is null)
                await conn.ExecuteAsync(new CommandDefinition(
                    "INSERT INTO teras.kategori_permit (kod, nama, kumpulan, mod_kod, keterangan, sumber_url) VALUES (@Kod, @Nama, @Kumpulan, @ModKod, @Keterangan, @SumberUrl)", k, tx, cancellationToken: ct));
            else
            {
                sebelum = await conn.QuerySingleOrDefaultAsync<KategoriPermit>(new CommandDefinition(
                    "SELECT kod AS Kod, nama AS Nama, kumpulan AS Kumpulan, mod_kod AS ModKod, keterangan AS Keterangan, sumber_url AS SumberUrl FROM teras.kategori_permit WHERE kod = @Kod FOR UPDATE",
                    k, tx, cancellationToken: ct));
                if (sebelum is null) return TypedResults.NotFound();
                await conn.ExecuteAsync(new CommandDefinition(
                    "UPDATE teras.kategori_permit SET nama = @Nama, kumpulan = @Kumpulan, mod_kod = @ModKod, keterangan = @Keterangan, sumber_url = @SumberUrl WHERE kod = @Kod", k, tx, cancellationToken: ct));
            }
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["kod"] = [$"Kategori {k.Kod} sudah wujud."] });
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["modKod"] = [$"Mod {k.ModKod} tidak wujud."] });
        }
        await audit.RekodAsync(TindakanAudit.KategoriPermitDikemasKini, "kategori:" + k.Kod, new { sebelum, selepas = k }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return sedia is null ? TypedResults.Created($"/api/pentadbiran/kategori-permit/{k.Kod}", k) : TypedResults.Ok(k);
    }

    /// <summary>Only a category no vehicle or route uses can be deleted.</summary>
    private static async Task<IResult> PadamKategori(string kod, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        kod = NormalkanKod(kod);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        int n;
        try
        {
            n = await conn.ExecuteAsync(new CommandDefinition("DELETE FROM teras.kategori_permit WHERE kod = @kod", new { kod }, tx, cancellationToken: ct));
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["kod"] = [$"Kategori {kod} masih digunakan oleh kenderaan atau laluan."] });
        }
        if (n == 0) return TypedResults.NotFound();
        await audit.RekodAsync(TindakanAudit.KategoriPermitDikemasKini, "kategori:" + kod, new { dipadam = true }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    [GeneratedRegex("^[A-Z0-9_]{2,32}$")]
    private static partial Regex KodRujukanSah();

    private static async Task<IResult> SenaraiKenderaan(string? syarikat, string? carian, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<Kenderaan>(new CommandDefinition("""
            SELECT k.no_pendaftaran AS NoPendaftaran, k.syarikat_id AS SyarikatId, s.nama AS NamaSyarikat, k.mod_kod AS ModKod,
                   k.had_laju_kmj::int AS HadLajuKmj, COALESCE(k.had_laju_kmj, m.had_laju_lalai_kmj)::int AS HadLajuBerkesanKmj,
                   k.aktif AS Aktif, k.dicipta_pada AS DiciptaPada, k.dikemas_kini_pada AS DikemasKiniPada,
                   k.kategori_permit AS KategoriPermit, k.no_permit AS NoPermit, k.permit_luput AS PermitLuput,
                   k.kapasiti_penumpang::int AS KapasitiPenumpang, k.btm_kg AS BtmKg, k.bdm_kg AS BdmKg,
                   k.puspakom_luput AS PuspakomLuput, k.puspakom_keputusan AS PuspakomKeputusan,
                   k.jenis_tenaga AS JenisTenaga, k.tahun_dibuat::int AS TahunDibuat
            FROM teras.kenderaan k
            JOIN teras.syarikat s ON s.id = k.syarikat_id
            JOIN teras.mod_kenderaan m ON m.kod = k.mod_kod
            WHERE (@Syarikat::text IS NULL OR k.syarikat_id = @Syarikat)
              AND (@Carian::text IS NULL OR k.no_pendaftaran LIKE '%' || @Carian || '%')
            ORDER BY k.no_pendaftaran
            LIMIT 2000
            """,
            new { Syarikat = Kosong(syarikat)?.ToUpperInvariant(), Carian = Kosong(NormalkanNoPendaftaran(carian)) },
            cancellationToken: ct));
        return TypedResults.Ok(rows);
    }

    internal static Dictionary<string, string[]> SahkanKenderaan(KenderaanMasuk k)
    {
        var ralat = new Dictionary<string, string[]>();
        var no = NormalkanNoPendaftaran(k.NoPendaftaran);
        if (no.Length is < 2 or > 15) ralat["noPendaftaran"] = ["No. pendaftaran mesti 2 hingga 15 huruf atau nombor."];
        if (string.IsNullOrWhiteSpace(k.SyarikatId)) ralat["syarikatId"] = ["Pilih syarikat."];
        if (string.IsNullOrWhiteSpace(k.ModKod)) ralat["modKod"] = ["Pilih mod kenderaan."];
        if (k.HadLajuKmj is < 20 or > 200) ralat["hadLajuKmj"] = ["Had laju mesti antara 20 dan 200 km/j, atau dikosongkan."];
        if (k.NoPermit?.Trim().Length > 64) ralat["noPermit"] = ["No. permit tidak boleh melebihi 64 aksara."];
        if (k.KapasitiPenumpang is < 1 or > 200) ralat["kapasitiPenumpang"] = ["Kapasiti penumpang mesti antara 1 dan 200."];
        if (k.BtmKg is < 300 or > 60000) ralat["btmKg"] = ["BTM mesti antara 300 dan 60,000 kg."];
        if (k.BdmKg is < 500 or > 80000) ralat["bdmKg"] = ["BDM mesti antara 500 dan 80,000 kg."];
        if (k.BtmKg is { } btm && k.BdmKg is { } bdm && bdm <= btm) ralat["bdmKg"] = ["BDM (berat dengan muatan) mesti melebihi BTM (berat tanpa muatan)."];
        if (k.PuspakomKeputusan is not (null or "" or "LULUS" or "GAGAL")) ralat["puspakomKeputusan"] = ["Keputusan PUSPAKOM mesti LULUS atau GAGAL."];
        if (k.TahunDibuat is < 1970 or > 2100) ralat["tahunDibuat"] = ["Tahun dibuat mesti antara 1970 dan 2100, atau dikosongkan."];
        return ralat;
    }

    private static async Task<IResult> CiptaKenderaan(KenderaanMasuk masuk, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct) =>
        await SimpanKenderaan(null, masuk, db, audit, ct);

    private static async Task<IResult> KemasKiniKenderaan(string noPendaftaran, KenderaanMasuk masuk, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct) =>
        await SimpanKenderaan(NormalkanNoPendaftaran(noPendaftaran), masuk with { NoPendaftaran = noPendaftaran }, db, audit, ct);

    private static async Task<IResult> SimpanKenderaan(string? sedia, KenderaanMasuk masuk, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var ralat = SahkanKenderaan(masuk);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        var k = masuk with
        {
            NoPendaftaran = NormalkanNoPendaftaran(masuk.NoPendaftaran),
            SyarikatId = NormalkanIdSyarikat(masuk.SyarikatId),
            ModKod = masuk.ModKod.Trim(),
            KategoriPermit = Kosong(masuk.KategoriPermit)?.ToUpperInvariant(),
            NoPermit = Kosong(masuk.NoPermit)?.ToUpperInvariant(),
            PuspakomKeputusan = Kosong(masuk.PuspakomKeputusan),
            JenisTenaga = Kosong(masuk.JenisTenaga)?.ToUpperInvariant(),
        };

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        object? sebelum = null;
        if (sedia is null && await conn.QuerySingleOrDefaultAsync<bool?>(new CommandDefinition(
                "SELECT aktif FROM teras.mod_kenderaan WHERE kod = @ModKod", new { k.ModKod }, tx, cancellationToken: ct)) == false)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["modKod"] = [$"Mod {k.ModKod} tidak aktif."] });
        }
        try
        {
            if (sedia is null)
            {
                await conn.ExecuteAsync(new CommandDefinition("""
                    INSERT INTO teras.kenderaan (no_pendaftaran, syarikat_id, mod_kod, had_laju_kmj, aktif,
                        kategori_permit, no_permit, permit_luput, kapasiti_penumpang, btm_kg, bdm_kg, puspakom_luput, puspakom_keputusan,
                        jenis_tenaga, tahun_dibuat)
                    VALUES (@NoPendaftaran, @SyarikatId, @ModKod, @HadLajuKmj, @Aktif,
                        @KategoriPermit, @NoPermit, @PermitLuput, @KapasitiPenumpang, @BtmKg, @BdmKg, @PuspakomLuput, @PuspakomKeputusan,
                        @JenisTenaga, @TahunDibuat)
                    """, k, tx, cancellationToken: ct));
            }
            else
            {
                sebelum = await conn.QuerySingleOrDefaultAsync<KenderaanMasuk>(new CommandDefinition("""
                    SELECT no_pendaftaran AS NoPendaftaran, syarikat_id AS SyarikatId, mod_kod AS ModKod,
                           had_laju_kmj::int AS HadLajuKmj, aktif AS Aktif, kategori_permit AS KategoriPermit, no_permit AS NoPermit,
                           permit_luput AS PermitLuput, kapasiti_penumpang::int AS KapasitiPenumpang, btm_kg AS BtmKg, bdm_kg AS BdmKg,
                           puspakom_luput AS PuspakomLuput, puspakom_keputusan AS PuspakomKeputusan,
                           jenis_tenaga AS JenisTenaga, tahun_dibuat::int AS TahunDibuat
                    FROM teras.kenderaan WHERE no_pendaftaran = @sedia FOR UPDATE
                    """, new { sedia }, tx, cancellationToken: ct));
                if (sebelum is null) return TypedResults.NotFound();
                await conn.ExecuteAsync(new CommandDefinition("""
                    UPDATE teras.kenderaan
                    SET syarikat_id = @SyarikatId, mod_kod = @ModKod, had_laju_kmj = @HadLajuKmj, aktif = @Aktif,
                        kategori_permit = @KategoriPermit, no_permit = @NoPermit, permit_luput = @PermitLuput,
                        kapasiti_penumpang = @KapasitiPenumpang, btm_kg = @BtmKg, bdm_kg = @BdmKg,
                        puspakom_luput = @PuspakomLuput, puspakom_keputusan = @PuspakomKeputusan,
                        jenis_tenaga = @JenisTenaga, tahun_dibuat = @TahunDibuat,
                        puspakom_disemak_pada = CASE WHEN puspakom_luput IS DISTINCT FROM @PuspakomLuput
                                                       OR puspakom_keputusan IS DISTINCT FROM @PuspakomKeputusan
                                                     THEN now() ELSE puspakom_disemak_pada END,
                        dikemas_kini_pada = now()
                    WHERE no_pendaftaran = @NoPendaftaran
                    """, k, tx, cancellationToken: ct));
            }
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["noPendaftaran"] = [$"Kenderaan {k.NoPendaftaran} sudah didaftarkan."] });
        }
        catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            var medan = e.ConstraintName switch
            {
                { } c when c.Contains("tenaga", StringComparison.Ordinal) => "jenisTenaga",
                { } c when c.Contains("mod", StringComparison.Ordinal) => "modKod",
                { } c when c.Contains("permit", StringComparison.Ordinal) => "kategoriPermit",
                _ => "syarikatId",
            };
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                [medan] = [medan switch
                {
                    "modKod" => "Mod kenderaan tidak wujud.",
                    "jenisTenaga" => $"Jenis tenaga {k.JenisTenaga} tidak wujud.",
                    "kategoriPermit" => $"Kategori permit {k.KategoriPermit} tidak wujud.",
                    _ => $"Syarikat {k.SyarikatId} tidak wujud.",
                }],
            });
        }

        if (sedia is null)
        {
            await audit.RekodAsync(TindakanAudit.KenderaanDicipta, k.NoPendaftaran, k, ct, conn, tx);
        }
        else
        {
            await audit.RekodAsync(TindakanAudit.KenderaanDikemasKini, k.NoPendaftaran, new { sebelum, selepas = k }, ct, conn, tx);
        }
        await tx.CommitAsync(ct);
        return sedia is null ? TypedResults.Created($"/api/pentadbiran/kenderaan/{k.NoPendaftaran}", k) : TypedResults.Ok(k);
    }

    // ---------- Parameter ----------

    private const string PilihParameter = """
        SELECT p.kunci AS Kunci, p.nilai AS Nilai, p.minimum AS Minimum, p.maksimum AS Maksimum, p.unit AS Unit,
               p.keterangan AS Keterangan, p.dikemas_kini_pada AS DikemasKiniPada, p.dikemas_kini_oleh AS DikemasKiniOleh,
               p.skala::int AS Skala, p.pilihan::text AS Pilihan, p.kumpulan AS Kumpulan, COALESCE(k.nama, p.kumpulan) AS NamaKumpulan
        FROM tadbir.parameter p
        LEFT JOIN tadbir.kumpulan_parameter k ON k.kod = p.kumpulan
        """;

    private sealed record BarisParameter(string Kunci, int Nilai, int Minimum, int Maksimum, string Unit, string Keterangan,
        DateTimeOffset DikemasKiniPada, string DikemasKiniOleh, int Skala, string? Pilihan, string Kumpulan, string NamaKumpulan)
    {
        public Parameter KeParameter() => new(Kunci, Nilai, Minimum, Maksimum, Unit, Keterangan, DikemasKiniPada, DikemasKiniOleh,
            Skala, ParameterSistem.BacaPilihan(Pilihan), Kumpulan, NamaKumpulan);
    }

    private static async Task<IResult> SenaraiParameter(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<BarisParameter>(new CommandDefinition(
            PilihParameter + " ORDER BY COALESCE(k.susunan, 1000), p.kumpulan, p.kunci", cancellationToken: ct));
        return TypedResults.Ok(rows.Select(r => r.KeParameter()));
    }

    internal static string? SahkanNilaiParameter(Parameter p, decimal papar, out int nilai)
    {
        if (!ParameterSistem.KeSimpan(papar, p.Skala, out nilai))
            return p.Skala == 0 ? "Nilai mesti nombor bulat." : $"Nilai boleh mempunyai paling banyak {p.Skala} tempat perpuluhan.";
        if (p.Pilihan is { Count: > 0 })
        {
            var n = nilai.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return p.Pilihan.ContainsKey(n) ? null : $"Pilih salah satu: {string.Join(", ", p.Pilihan.Values)}.";
        }
        if (nilai < p.Minimum || nilai > p.Maksimum)
            return $"Nilai mesti antara {ParameterSistem.Format(p.MinimumPapar, p.Skala)} dan {ParameterSistem.Format(p.MaksimumPapar, p.Skala)} {p.Unit}.";
        return null;
    }

    private static async Task<IResult> KemasKiniParameter(string kunci, ParameterMasuk masuk, HttpContext http,
        NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var baris = await conn.QuerySingleOrDefaultAsync<BarisParameter>(new CommandDefinition(PilihParameter + " WHERE p.kunci = @kunci FOR UPDATE OF p",
            new { kunci }, tx, cancellationToken: ct));
        if (baris is null) return TypedResults.NotFound();
        var p = baris.KeParameter();
        if (SahkanNilaiParameter(p, masuk.Nilai, out var nilai) is { } ralat)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["nilai"] = [ralat] });
        }

        var oleh = JejakAudit.Pelaku(http.User);
        var pada = await conn.ExecuteScalarAsync<DateTimeOffset>(new CommandDefinition("""
            UPDATE tadbir.parameter SET nilai = @Nilai, dikemas_kini_pada = now(), dikemas_kini_oleh = @Oleh WHERE kunci = @Kunci
            RETURNING dikemas_kini_pada
            """, new { Nilai = nilai, Oleh = oleh, Kunci = kunci }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAudit.ParameterDikemasKini, kunci,
            new { sebelum = p.NilaiPapar, selepas = ParameterSistem.KePapar(nilai, p.Skala) }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Ok(p with { Nilai = nilai, DikemasKiniPada = pada, DikemasKiniOleh = oleh });
    }

    // ---------- Audit ----------

    private static async Task<IResult> SenaraiAudit(string? pelaku, string? tindakan, string? sasaran, DateTimeOffset? dari, DateTimeOffset? hingga,
        int? halaman, NpgsqlDataSource db, CancellationToken ct)
    {
        const int saiz = 50;
        var h = Math.Clamp(halaman ?? 1, 1, 100_000);
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<RekodAudit>(new CommandDefinition("""
            SELECT id AS Id, masa AS Masa, pelaku AS Pelaku, tindakan AS Tindakan, sasaran AS Sasaran,
                   butiran::text AS Butiran, alamat_ip AS AlamatIp
            FROM tadbir.log_audit
            WHERE (@Pelaku::text IS NULL OR pelaku = @Pelaku)
              AND (@Tindakan::text IS NULL OR tindakan = @Tindakan)
              AND (@Sasaran::text IS NULL OR sasaran = @Sasaran)
              AND (@Dari::timestamptz IS NULL OR masa >= @Dari)
              AND (@Hingga::timestamptz IS NULL OR masa < @Hingga)
            ORDER BY id DESC
            LIMIT @Had OFFSET @Langkau
            """,
            new { Pelaku = Kosong(pelaku), Tindakan = Kosong(tindakan), Sasaran = Kosong(sasaran), Dari = dari?.ToUniversalTime(), Hingga = hingga?.ToUniversalTime(), Had = saiz + 1, Langkau = (h - 1) * saiz },
            cancellationToken: ct));
        var list = rows.ToList();
        return TypedResults.Ok(new { halaman = h, adaSeterusnya = list.Count > saiz, rekod = list.Take(saiz) });
    }

    internal static string? Kosong(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    [GeneratedRegex("^[A-Z0-9-]{2,32}$")]
    private static partial Regex IdSyarikatSah();

    [GeneratedRegex("^[A-Z0-9_]{2,32}$")]
    private static partial Regex KodModSah();

    [GeneratedRegex("[^A-Z0-9]")]
    private static partial Regex BukanAlnum();
}
