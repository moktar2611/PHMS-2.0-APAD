using System.Security.Claims;
using Dapper;
using Npgsql;
using Pmhs.Api.AplikasiPemandu;
using Pmhs.Api.Auth;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.PetiNotifikasi;

/// <summary>One notification as the signed-in user sees it. <see cref="Pautan"/> is the portal link for the user's role.</summary>
public sealed record ItemNotifikasi(long Id, string Jenis, string NamaJenis, string Modul, string Tahap, string Tajuk, string Isi,
    string? Pautan, DateTimeOffset DiciptaPada, bool Dibaca);

public sealed record SenaraiNotifikasi(int BelumDibaca, long TerkiniId, int SelangSaat, IReadOnlyList<ItemNotifikasi> Item);

// Property-style (not positional) because Dapper cannot pass text[] columns to a constructor.
public sealed record JenisNotifikasi
{
    public string Kod { get; init; } = "";
    public string Modul { get; init; } = "";
    public string Nama { get; init; } = "";
    public string Keterangan { get; init; } = "";
    public bool Aktif { get; init; }
    public bool Emel { get; init; }
    public string[] Peranan { get; init; } = [];
    public string[] PerananDibenarkan { get; init; } = [];
    public string Tahap { get; init; } = "";
    public string? TahapMinimum { get; init; }
    public string TajukTemplat { get; init; } = "";
    public string IsiTemplat { get; init; } = "";
    public string PembolehUbah { get; init; } = "";
    public string? PautanPegawai { get; init; }
    public string? PautanPengendali { get; init; }
    public DateTimeOffset DikemasKiniPada { get; init; }
    public string DikemasKiniOleh { get; init; } = "";
}

/// <summary>Emel: also send by e-mail (null keeps the current setting, for older clients).</summary>
public sealed record JenisNotifikasiMasuk(bool Aktif, string[] Peranan, string Tahap, string? TahapMinimum, string TajukTemplat, string IsiTemplat, bool? Emel = null);

/// <summary>One notification type in "Tetapan notifikasi saya". BolehSenyap is false for KRITIKAL types while notifikasi.kritikal_wajib = 1.</summary>
public sealed record KeutamaanNotifikasi(string Jenis, string Modul, string Nama, string Keterangan, string Tahap, bool EmelDihantar,
    bool DalamAplikasi, bool Emel, bool BolehSenyap);

public sealed record KeutamaanMasuk(string Jenis, bool DalamAplikasi, bool Emel);

public sealed record PengumumanDalamanMasuk(string Tajuk, string Isi, string[] Peranan, string? SyarikatId, string Tahap = "MAKLUMAN");

public sealed record NotifikasiDihantar
{
    public long Id { get; init; }
    public string Jenis { get; init; } = "";
    public string NamaJenis { get; init; } = "";
    public string Tahap { get; init; } = "";
    public string Tajuk { get; init; } = "";
    public string[] Peranan { get; init; } = [];
    public string? SyarikatId { get; init; }
    public DateTimeOffset DiciptaPada { get; init; }
    public string DiciptaOleh { get; init; } = "";
    public long Dibaca { get; init; }
}

/// <summary>
/// In-app notifications. Events are created by database triggers (see V0011__notifikasi.sql) and by
/// <see cref="PenyemakLuput"/>; this file serves the inbox, read state and the admin routing rules.
/// </summary>
public static class NotifikasiEndpoints
{
    public const string KunciSelang = "notifikasi.selang_tinjau_saat";
    public const string KunciSimpanHari = "notifikasi.simpan_hari";

    internal static readonly string[] SemuaTahap = ["MAKLUMAN", "RENDAH", "SEDERHANA", "TINGGI", "KRITIKAL"];

    /// <summary>Human roles that have an inbox. Machine accounts (telematics, agencies, platforms) do not.</summary>
    internal static readonly string[] PerananPeti =
        [Peranan.PentadbirSistem, Peranan.PegawaiBppp, Peranan.PegawaiBat, Peranan.PegawaiUppl, Peranan.PengendaliSyarikat, Peranan.Pemandu];

    public static IEndpointRouteBuilder MapNotifikasi(this IEndpointRouteBuilder app, RouteGroupBuilder admin)
    {
        var g = app.MapGroup("/api/notifikasi").RequireAuthorization(p => p.RequireRole(PerananPeti)).WithTags("Notifikasi");
        g.MapGet("", Senarai);
        g.MapPost("/{id:long}/dibaca", TandaDibaca);
        g.MapPost("/dibaca-semua", TandaSemuaDibaca);
        g.MapGet("/keutamaan", Keutamaan);
        g.MapPut("/keutamaan", SimpanKeutamaan);

        admin.MapGet("/notifikasi/jenis", SenaraiJenis);
        admin.MapPut("/notifikasi/jenis/{kod}", KemasKiniJenis);
        admin.MapPost("/notifikasi/pengumuman", HantarPengumuman);
        admin.MapGet("/notifikasi/terkini", Terkini);
        return app;
    }

    /// <summary>Who is asking, resolved once per request: roles that see all companies, operator company, linked driver.</summary>
    internal sealed record Penerima(string Pengguna, string[] PerananSemua, string? SyarikatOperator, Guid? PemanduId, string? SyarikatPemandu)
    {
        public bool Pegawai => PerananSemua.Length > 0;
    }

    internal static async Task<Penerima> PenerimaAsync(NpgsqlConnection conn, ClaimsPrincipal user, CancellationToken ct)
    {
        var sub = user.FindFirstValue("sub") ?? user.Identity?.Name ?? "";
        var semua = Peranan.CapaianSemuaSyarikat.Where(user.IsInRole).ToArray();
        var op = user.IsInRole(Peranan.PengendaliSyarikat) ? user.SyarikatId() : null;
        Guid? pemandu = null;
        string? sykPemandu = null;
        if (user.IsInRole(Peranan.Pemandu) && await AplikasiPemanduEndpoints.PemanduAsync(conn, user, ct) is { } d)
        {
            pemandu = d.Id;
            sykPemandu = d.SyarikatId;
        }
        return new Penerima(sub, semua, op, pemandu, sykPemandu);
    }

    /// <summary>
    /// Visibility rule, shared by every query. A row is visible when one of the user's roles is a recipient and:
    /// an all-company role (any company); an operator (own company, or a broadcast with no company); a driver (about
    /// them, or a broadcast with no driver for all drivers or their company). Old rows past retention are hidden.
    /// </summary>
    private const string BolehLihat = """
        n.dicipta_pada > now() - make_interval(days => @simpanHari)
        AND (
            n.peranan && @perananSemua::text[]
            OR (@sykOp::text IS NOT NULL AND 'pengendali-syarikat' = ANY (n.peranan) AND (n.syarikat_id IS NULL OR n.syarikat_id = @sykOp))
            OR (@pemanduId::uuid IS NOT NULL AND 'pemandu' = ANY (n.peranan)
                AND (n.pemandu_id = @pemanduId OR (n.pemandu_id IS NULL AND (n.syarikat_id IS NULL OR n.syarikat_id = @sykPemandu))))
        )
        AND NOT notifikasi.disenyapkan(@pengguna, n.jenis, n.tahap, 'APLIKASI')
        """;

    private static object Param(Penerima p, int simpanHari, object? tambahan = null)
    {
        var d = new DynamicParameters(tambahan);
        d.Add("pengguna", p.Pengguna);
        d.Add("perananSemua", p.PerananSemua);
        d.Add("sykOp", p.SyarikatOperator);
        d.Add("pemanduId", p.PemanduId);
        d.Add("sykPemandu", p.SyarikatPemandu);
        d.Add("simpanHari", simpanHari);
        d.Add("pegawai", p.Pegawai);
        return d;
    }

    private static async Task<IResult> Senarai(int? had, long? sebelum, long? selepas, bool? belumDibaca, ClaimsPrincipal user,
        NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var t = await ParameterSistem.BacaTetapanAsync(conn, ct);
        var simpan = t.Integer(KunciSimpanHari, 90);
        var p = await PenerimaAsync(conn, user, ct);
        var prm = Param(p, simpan, new { had = Math.Clamp(had ?? 20, 1, 100), sebelum, selepas, belum = belumDibaca == true });

        var item = (await conn.QueryAsync<ItemNotifikasi>(new CommandDefinition($"""
            SELECT n.id AS Id, n.jenis AS Jenis, j.nama AS NamaJenis, j.modul AS Modul, n.tahap AS Tahap, n.tajuk AS Tajuk, n.isi AS Isi,
                   CASE WHEN @pegawai THEN coalesce(n.pautan_pegawai, n.pautan_pengendali)
                        WHEN @sykOp::text IS NOT NULL THEN n.pautan_pengendali END AS Pautan,
                   n.dicipta_pada AS DiciptaPada, b.pengguna IS NOT NULL AS Dibaca
            FROM notifikasi.notifikasi n
            JOIN notifikasi.jenis j ON j.kod = n.jenis
            LEFT JOIN notifikasi.bacaan b ON b.notifikasi_id = n.id AND b.pengguna = @pengguna
            WHERE {BolehLihat}
              AND (@sebelum::bigint IS NULL OR n.id < @sebelum)
              AND (@selepas::bigint IS NULL OR n.id > @selepas)
              AND (NOT @belum OR b.pengguna IS NULL)
            ORDER BY n.id DESC
            LIMIT @had
            """, prm, cancellationToken: ct))).ToList();

        var (kiraan, terkini) = await conn.QuerySingleAsync<(int, long)>(new CommandDefinition($"""
            SELECT count(*) FILTER (WHERE b.pengguna IS NULL)::int, coalesce(max(n.id), 0)
            FROM notifikasi.notifikasi n
            LEFT JOIN notifikasi.bacaan b ON b.notifikasi_id = n.id AND b.pengguna = @pengguna
            WHERE {BolehLihat}
            """, prm, cancellationToken: ct));

        return TypedResults.Ok(new SenaraiNotifikasi(kiraan, terkini, t.Integer(KunciSelang, 15), item));
    }

    private static async Task<IResult> TandaDibaca(long id, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var simpan = (await ParameterSistem.BacaTetapanAsync(conn, ct)).Integer(KunciSimpanHari, 90);
        var p = await PenerimaAsync(conn, user, ct);
        var ada = await conn.ExecuteScalarAsync<bool>(new CommandDefinition($"""
            WITH sasaran AS (SELECT n.id FROM notifikasi.notifikasi n WHERE n.id = @id AND {BolehLihat}),
                 tanda AS (INSERT INTO notifikasi.bacaan (notifikasi_id, pengguna) SELECT id, @pengguna FROM sasaran ON CONFLICT DO NOTHING)
            SELECT EXISTS (SELECT 1 FROM sasaran)
            """, Param(p, simpan, new { id }), cancellationToken: ct));
        return ada ? TypedResults.NoContent() : TypedResults.NotFound();
    }

    private static async Task<IResult> TandaSemuaDibaca(ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var simpan = (await ParameterSistem.BacaTetapanAsync(conn, ct)).Integer(KunciSimpanHari, 90);
        var p = await PenerimaAsync(conn, user, ct);
        var bil = await conn.ExecuteAsync(new CommandDefinition($"""
            INSERT INTO notifikasi.bacaan (notifikasi_id, pengguna)
            SELECT n.id, @pengguna FROM notifikasi.notifikasi n WHERE {BolehLihat}
            ON CONFLICT DO NOTHING
            """, Param(p, simpan), cancellationToken: ct));
        return TypedResults.Ok(new { ditanda = bil });
    }

    // ------------------------------------------------------------------------------------------------
    // Personal settings: a recipient may turn a type off for the bell/app and for e-mail.
    // ------------------------------------------------------------------------------------------------
    public const string KunciKritikalWajib = "notifikasi.kritikal_wajib";

    private static string[] PerananSaya(ClaimsPrincipal user) => PerananPeti.Where(user.IsInRole).ToArray();

    private static async Task<IResult> Keutamaan(ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await KeutamaanAsync(conn, user, ct));
    }

    private static async Task<List<KeutamaanNotifikasi>> KeutamaanAsync(NpgsqlConnection conn, ClaimsPrincipal user, CancellationToken ct)
    {
        var wajib = (await ParameterSistem.BacaTetapanAsync(conn, ct)).Integer(KunciKritikalWajib, 1) == 1;
        var sub = user.FindFirstValue("sub") ?? user.Identity?.Name ?? "";
        // Only types this user can actually receive: switched on and routed to one of the user's roles.
        return (await conn.QueryAsync<KeutamaanNotifikasi>(new CommandDefinition("""
            SELECT j.kod AS Jenis, j.modul AS Modul, j.nama AS Nama, j.keterangan AS Keterangan, j.tahap AS Tahap, j.emel AS EmelDihantar,
                   coalesce(k.dalam_aplikasi, true) AS DalamAplikasi, coalesce(k.emel, true) AS Emel,
                   NOT (@wajib AND j.tahap = 'KRITIKAL') AS BolehSenyap
            FROM notifikasi.jenis j
            LEFT JOIN notifikasi.keutamaan k ON k.jenis = j.kod AND k.pengguna = @sub
            WHERE j.aktif AND j.peranan && @peranan::text[]
            ORDER BY j.modul, j.susunan, j.nama
            """, new { sub, peranan = PerananSaya(user), wajib }, cancellationToken: ct))).ToList();
    }

    private static async Task<IResult> SimpanKeutamaan(KeutamaanMasuk[]? masuk, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        if (masuk is null || masuk.Length > 500) return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["keutamaan"] = ["Senarai tidak sah."] });
        var sub = user.FindFirstValue("sub") ?? user.Identity?.Name ?? "";
        if (sub.Length == 0) return TypedResults.Forbid();
        await using var conn = await db.OpenConnectionAsync(ct);
        var boleh = (await KeutamaanAsync(conn, user, ct)).ToDictionary(k => k.Jenis, StringComparer.Ordinal);
        var tidakSah = masuk.Where(m => m is null || m.Jenis is null || !boleh.ContainsKey(m.Jenis)).Select(m => m?.Jenis ?? "").Distinct().ToArray();
        if (tidakSah.Length > 0)
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["jenis"] = [$"Jenis notifikasi tidak dikenali atau bukan untuk anda: {string.Join(", ", tidakSah)}"] });

        await using var tx = await conn.BeginTransactionAsync(ct);
        foreach (var m in masuk.DistinctBy(m => m.Jenis))
        {
            // A type that cannot be turned off is always stored as "on"; rows that equal the default are removed.
            var (apl, emel) = boleh[m.Jenis].BolehSenyap ? (m.DalamAplikasi, m.Emel) : (true, true);
            if (apl && emel)
            {
                await conn.ExecuteAsync(new CommandDefinition("DELETE FROM notifikasi.keutamaan WHERE pengguna = @sub AND jenis = @jenis",
                    new { sub, jenis = m.Jenis }, tx, cancellationToken: ct));
                continue;
            }
            await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO notifikasi.keutamaan (pengguna, jenis, dalam_aplikasi, emel) VALUES (@sub, @jenis, @apl, @emel)
                ON CONFLICT (pengguna, jenis) DO UPDATE SET dalam_aplikasi = EXCLUDED.dalam_aplikasi, emel = EXCLUDED.emel, dikemas_kini_pada = now()
                """, new { sub, jenis = m.Jenis, apl, emel }, tx, cancellationToken: ct));
        }
        await tx.CommitAsync(ct);
        return TypedResults.Ok(await KeutamaanAsync(conn, user, ct));
    }

    // ------------------------------------------------------------------------------------------------
    // Administration: routing rules per event and internal announcements.
    // ------------------------------------------------------------------------------------------------
    private const string PilihJenis = """
        SELECT kod AS Kod, modul AS Modul, nama AS Nama, keterangan AS Keterangan, aktif AS Aktif, emel AS Emel, peranan AS Peranan,
               peranan_dibenarkan AS PerananDibenarkan, tahap AS Tahap, tahap_minimum AS TahapMinimum, tajuk_templat AS TajukTemplat,
               isi_templat AS IsiTemplat, pemboleh_ubah AS PembolehUbah, pautan_pegawai AS PautanPegawai, pautan_pengendali AS PautanPengendali,
               dikemas_kini_pada AS DikemasKiniPada, dikemas_kini_oleh AS DikemasKiniOleh
        FROM notifikasi.jenis
        """;

    private static async Task<IResult> SenaraiJenis(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<JenisNotifikasi>(new CommandDefinition(PilihJenis + " ORDER BY susunan, kod", cancellationToken: ct)));
    }

    private static async Task<IResult> KemasKiniJenis(string kod, JenisNotifikasiMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db,
        JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var asal = await conn.QuerySingleOrDefaultAsync<JenisNotifikasi>(new CommandDefinition(PilihJenis + " WHERE kod = @kod FOR UPDATE",
            new { kod }, tx, cancellationToken: ct));
        if (asal is null) return TypedResults.NotFound();

        var peranan = (masuk.Peranan ?? []).Distinct(StringComparer.Ordinal).ToArray();
        var ralat = new Dictionary<string, string[]>();
        var luar = peranan.Where(r => !asal.PerananDibenarkan.Contains(r, StringComparer.Ordinal)).ToList();
        if (luar.Count > 0) ralat["peranan"] = [$"Peranan tidak sesuai untuk notifikasi ini: {string.Join(", ", luar)}."];
        if (!SemuaTahap.Contains(masuk.Tahap)) ralat["tahap"] = ["Tahap tidak sah."];
        if (masuk.TahapMinimum is not null && (masuk.TahapMinimum == "MAKLUMAN" || !SemuaTahap.Contains(masuk.TahapMinimum)))
            ralat["tahapMinimum"] = ["Tahap minimum tidak sah."];
        if (masuk.TahapMinimum is not null && asal.TahapMinimum is null)
            ralat["tahapMinimum"] = ["Notifikasi ini tidak menggunakan tahap minimum."];
        if ((masuk.TajukTemplat?.Trim().Length ?? 0) is < 3 or > 200) ralat["tajukTemplat"] = ["Tajuk mesti 3 hingga 200 aksara."];
        if ((masuk.IsiTemplat?.Trim().Length ?? 0) is < 3 or > 1000) ralat["isiTemplat"] = ["Isi mesti 3 hingga 1000 aksara."];
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);

        var oleh = JejakAudit.Pelaku(user);
        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE notifikasi.jenis SET aktif = @Aktif, emel = COALESCE(@Emel, emel), peranan = @peranan, tahap = @Tahap, tahap_minimum = @TahapMinimum,
                   tajuk_templat = @tajuk, isi_templat = @isi, dikemas_kini_pada = now(), dikemas_kini_oleh = @oleh
            WHERE kod = @kod
            """, new
        {
            kod,
            masuk.Aktif,
            masuk.Emel,
            peranan,
            masuk.Tahap,
            masuk.TahapMinimum,
            tajuk = masuk.TajukTemplat!.Trim(),
            isi = masuk.IsiTemplat!.Trim(),
            oleh,
        }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAudit.JenisNotifikasiDikemasKini, kod, new
        {
            sebelum = new { asal.Aktif, asal.Emel, asal.Peranan, asal.Tahap, asal.TahapMinimum, asal.TajukTemplat, asal.IsiTemplat },
            selepas = new { masuk.Aktif, Emel = masuk.Emel ?? asal.Emel, Peranan = peranan, masuk.Tahap, masuk.TahapMinimum, masuk.TajukTemplat, masuk.IsiTemplat },
        }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> HantarPengumuman(PengumumanDalamanMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db,
        JejakAudit audit, CancellationToken ct)
    {
        var peranan = (masuk.Peranan ?? []).Distinct(StringComparer.Ordinal).ToArray();
        var ralat = new Dictionary<string, string[]>();
        if ((masuk.Tajuk?.Trim().Length ?? 0) is < 3 or > 150) ralat["tajuk"] = ["Tajuk mesti 3 hingga 150 aksara."];
        if ((masuk.Isi?.Trim().Length ?? 0) is < 3 or > 1000) ralat["isi"] = ["Isi mesti 3 hingga 1000 aksara."];
        if (peranan.Length == 0) ralat["peranan"] = ["Pilih sekurang-kurangnya satu peranan penerima."];
        if (peranan.Any(r => !PerananPeti.Contains(r))) ralat["peranan"] = ["Peranan tidak sah."];
        if (!SemuaTahap.Contains(masuk.Tahap)) ralat["tahap"] = ["Tahap tidak sah."];
        var syarikat = string.IsNullOrWhiteSpace(masuk.SyarikatId) ? null : masuk.SyarikatId.Trim();

        await using var conn = await db.OpenConnectionAsync(ct);
        if (syarikat is not null && !await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT EXISTS (SELECT 1 FROM teras.syarikat WHERE id = @syarikat)", new { syarikat }, cancellationToken: ct)))
            ralat["syarikatId"] = ["Syarikat tidak dijumpai."];
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);

        var oleh = JejakAudit.Pelaku(user);
        await using var tx = await conn.BeginTransactionAsync(ct);
        // Recipients are chosen per announcement, so the row is written directly rather than through the event's role list.
        // The event type's on/off switch and wording still apply.
        var id = await conn.ExecuteScalarAsync<long?>(new CommandDefinition("""
            INSERT INTO notifikasi.notifikasi (jenis, tahap, tajuk, isi, peranan, syarikat_id, sumber, dicipta_oleh)
            SELECT j.kod, @tahap, left(notifikasi.isi_templat(j.tajuk_templat, @nilai::jsonb), 200),
                   left(notifikasi.isi_templat(j.isi_templat, @nilai::jsonb), 2000), @peranan, @syarikat, 'pengumuman', @oleh
            FROM notifikasi.jenis j WHERE j.kod = 'PENGUMUMAN_DALAMAN' AND j.aktif
            RETURNING id
            """, new
        {
            tahap = masuk.Tahap,
            nilai = System.Text.Json.JsonSerializer.Serialize(new { tajuk = masuk.Tajuk!.Trim(), isi = masuk.Isi!.Trim() }),
            peranan,
            syarikat,
            oleh,
        }, tx, cancellationToken: ct));
        if (id is null)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["jenis"] = ["Pengumuman dalaman dimatikan dalam peraturan notifikasi."],
            });
        }
        await conn.ExecuteAsync(new CommandDefinition("SELECT pg_notify('pmhs_notifikasi', @id::text)", new { id }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAudit.PengumumanDalamanDihantar, id.ToString(),
            new { masuk.Tajuk, Peranan = peranan, SyarikatId = syarikat, masuk.Tahap }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/notifikasi/{id}", new { id });
    }

    /// <summary>Latest notifications of every kind with how many users have read each, for the admin overview.</summary>
    private static async Task<IResult> Terkini(string? jenis, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<NotifikasiDihantar>(new CommandDefinition("""
            SELECT n.id AS Id, n.jenis AS Jenis, j.nama AS NamaJenis, n.tahap AS Tahap, n.tajuk AS Tajuk, n.peranan AS Peranan,
                   n.syarikat_id AS SyarikatId, n.dicipta_pada AS DiciptaPada, n.dicipta_oleh AS DiciptaOleh,
                   (SELECT count(*) FROM notifikasi.bacaan b WHERE b.notifikasi_id = n.id) AS Dibaca
            FROM notifikasi.notifikasi n JOIN notifikasi.jenis j ON j.kod = n.jenis
            WHERE @jenis::text IS NULL OR n.jenis = @jenis
            ORDER BY n.id DESC LIMIT 50
            """, new { jenis }, cancellationToken: ct)));
    }
}
