using System.Security.Claims;
using Dapper;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Pemandu;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Sistem;

/// <summary>One hit. Rujukan is the record's key (plate, company id, driver id, complaint id, stop code).</summary>
public sealed record HasilCarian(string Rujukan, string Tajuk, string? Keterangan, string? SyarikatId);

/// <summary>Kod: KENDERAAN, SYARIKAT, PEMANDU, ADUAN or HENTIAN. Lebih: there were more hits than shown.</summary>
public sealed record KumpulanCarian(string Kod, IReadOnlyList<HasilCarian> Hasil, bool Lebih);

public sealed record JawapanCarian(string Q, int AksaraMinimum, IReadOnlyList<KumpulanCarian> Kumpulan);

/// <summary>
/// Global search for staff (the box in the portal's top bar). One query looks in vehicles, companies, drivers,
/// complaints and bus stops at once. Every group follows the same access rules as its own page: an operator only finds
/// its own company's records, drivers only for roles that may open driver profiles (or the operator's own drivers),
/// complaints only for complaint handlers (or the operator's own). A search that looks in drivers or complaints reads
/// personal data, so it is written to the access log (audit.log_capaian) like the driver search.
/// </summary>
public static class CarianEndpoints
{
    public const string KunciAksaraMinimum = "carian.aksara_minimum";
    public const string KunciHadKumpulan = "carian.had_kumpulan";
    public const string TindakanCarian = "CARIAN_SISTEM";

    private static readonly string[] PerananPemandu = [Peranan.PentadbirSistem, Peranan.PegawaiBppp, Peranan.PegawaiBat, Peranan.PegawaiUppl];
    private static readonly string[] PerananAduan = [Peranan.PentadbirSistem, Peranan.PegawaiBppp, Peranan.PegawaiUppl];

    public static IEndpointRouteBuilder MapCarian(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/carian", Cari).RequireAuthorization(Polisi.PemantauanTelematik).WithTags("Carian");
        return app;
    }

    private static async Task<IResult> Cari(string? q, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var semua = user.BolehLihatSemuaSyarikat();
        var sy = semua ? null : user.SyarikatId();
        if (!semua && sy is null) return TypedResults.Forbid();

        await using var conn = await db.OpenConnectionAsync(ct);
        var t = await ParameterSistem.BacaTetapanAsync(conn, ct);
        var min = t.Integer(KunciAksaraMinimum, 2);
        var had = t.Integer(KunciHadKumpulan, 8);
        var teks = (q ?? "").Trim();
        if (teks.Length > 100) teks = teks[..100];
        if (teks.Length < min) return TypedResults.Ok(new JawapanCarian(teks, min, []));

        // LIKE wildcards in the user's text are matched literally.
        var suka = "%" + teks.ToLowerInvariant().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%";
        // Plates are letters and digits only ("WXY 1234" finds WXY1234); company ids and stop codes may also hold - and _.
        var kod = new string(teks.ToUpperInvariant().Where(char.IsAsciiLetterOrDigit).ToArray());
        var id = new string(teks.ToUpperInvariant().Where(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_').ToArray());
        var kp = RepositoriPemandu.NormalkanKp(teks);
        var prm = new { suka, kod, id, kp, sy, had = had + 1, teks };

        var kumpulan = new List<KumpulanCarian>();
        async Task Tambah(string k, string sql)
        {
            var baris = (await conn.QueryAsync<HasilCarian>(new CommandDefinition(sql, prm, cancellationToken: ct))).ToList();
            if (baris.Count > 0) kumpulan.Add(new KumpulanCarian(k, baris.Take(had).ToList(), baris.Count > had));
        }

        await Tambah("KENDERAAN", """
            SELECT k.no_pendaftaran AS Rujukan, k.no_pendaftaran AS Tajuk,
                   m.nama || CASE WHEN k.aktif THEN '' ELSE ' · tidak aktif' END AS Keterangan, k.syarikat_id AS SyarikatId
            FROM teras.kenderaan k JOIN teras.mod_kenderaan m ON m.kod = k.mod_kod
            WHERE @kod <> '' AND strpos(k.no_pendaftaran, @kod) > 0 AND (@sy::text IS NULL OR k.syarikat_id = @sy)
            ORDER BY (k.no_pendaftaran = @kod) DESC, strpos(k.no_pendaftaran, @kod), k.no_pendaftaran
            LIMIT @had
            """);
        await Tambah("SYARIKAT", """
            SELECT s.id AS Rujukan, s.nama AS Tajuk,
                   concat_ws(' · ', s.id, s.no_lesen, CASE WHEN s.aktif THEN NULL ELSE 'tidak aktif' END) AS Keterangan, s.id AS SyarikatId
            FROM teras.syarikat s
            WHERE (lower(s.nama) LIKE @suka ESCAPE '\' OR (@id <> '' AND (strpos(s.id, @id) > 0 OR strpos(upper(coalesce(s.no_lesen, '')), @id) > 0)))
              AND (@sy::text IS NULL OR s.id = @sy)
            ORDER BY (s.id = @id) DESC, s.nama
            LIMIT @had
            """);

        var cariPemandu = semua ? PerananPemandu.Any(user.IsInRole) : true;
        if (cariPemandu)
        {
            // By IC only on an exact 12-digit number (hashed index); otherwise by name. The IC itself is never returned.
            await Tambah("PEMANDU", """
                SELECT d.id::text AS Rujukan, d.nama AS Tajuk,
                       concat_ws(' · ', s.nama, CASE d.status WHEN 'AKTIF' THEN NULL ELSE lower(d.status) END) AS Keterangan, d.syarikat_id AS SyarikatId
                FROM pemandu.pemandu d LEFT JOIN teras.syarikat s ON s.id = d.syarikat_id
                WHERE (CASE WHEN @kp::text IS NOT NULL THEN d.no_kp_indeks = pemandu.kp_indeks(@kp) ELSE lower(d.nama) LIKE @suka ESCAPE '\' END)
                  AND (@sy::text IS NULL OR d.syarikat_id = @sy)
                ORDER BY d.nama, d.id
                LIMIT @had
                """);
        }

        var cariAduan = semua ? PerananAduan.Any(user.IsInRole) : true;
        if (cariAduan)
        {
            await Tambah("ADUAN", """
                SELECT a.id::text AS Rujukan, a.no_rujukan AS Tajuk,
                       concat_ws(' · ', replace(lower(a.kategori), '_', ' '), replace(lower(a.status), '_', ' '), a.no_pendaftaran) AS Keterangan,
                       a.syarikat_id AS SyarikatId
                FROM pemandu.aduan a
                WHERE (strpos(upper(a.no_rujukan), upper(@teks)) > 0 OR (length(@kod) >= 4 AND a.no_pendaftaran = @kod))
                  AND (@sy::text IS NULL OR a.syarikat_id = @sy)
                ORDER BY a.dicipta_pada DESC
                LIMIT @had
                """);
        }

        await Tambah("HENTIAN", """
            SELECT h.kod AS Rujukan, h.nama AS Tajuk, initcap(lower(h.jenis)) AS Keterangan, NULL AS SyarikatId
            FROM bas.hentian h
            WHERE h.aktif AND ((@id <> '' AND strpos(h.kod, @id) > 0) OR lower(h.nama) LIKE @suka ESCAPE '\')
            ORDER BY (h.kod = @id) DESC, h.nama
            LIMIT @had
            """);

        if (cariPemandu || cariAduan)
        {
            await audit.RekodCapaianAsync(TindakanCarian, null, new
            {
                carian = kp ?? teks,
                pemandu = kumpulan.FirstOrDefault(k => k.Kod == "PEMANDU")?.Hasil.Count ?? 0,
                aduan = kumpulan.FirstOrDefault(k => k.Kod == "ADUAN")?.Hasil.Count ?? 0,
            }, ct);
        }
        return TypedResults.Ok(new JawapanCarian(teks, min, kumpulan));
    }
}
