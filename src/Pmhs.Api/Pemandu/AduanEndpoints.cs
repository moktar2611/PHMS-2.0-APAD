using System.Security.Claims;
using Dapper;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Pemandu;

/// <summary>Public complaints handled by APAD officers. Status flow: BARU -> DALAM_SIASATAN -> SELESAI | DITOLAK.</summary>
public static class AduanEndpoints
{
    public static readonly string[] Kategori = ["PEMANDUAN_BAHAYA", "KELAKUAN", "KENDERAAN_TIDAK_SELAMAT", "TAMBANG", "LEWAT_TIDAK_HADIR", "LAIN"];
    public static readonly string[] Status = ["BARU", "DALAM_SIASATAN", "SELESAI", "DITOLAK"];

    internal const string PilihRingkas = """
        SELECT a.id AS Id, a.no_rujukan AS NoRujukan, a.kategori AS Kategori, a.status AS Status, a.berasas AS Berasas,
               a.pemandu_id AS PemanduId, d.nama AS NamaPemandu, a.syarikat_id AS SyarikatId, a.no_pendaftaran AS NoPendaftaran,
               a.dicipta_pada AS DiciptaPada, a.dikemas_kini_pada AS DikemasKiniPada
        FROM pemandu.aduan a LEFT JOIN pemandu.pemandu d ON d.id = a.pemandu_id
        """;

    public static IEndpointRouteBuilder MapAduan(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/aduan").WithTags("Aduan awam").RequireAuthorization(Polisi.UrusAduan);
        g.MapGet("/", Senarai);
        g.MapGet("/{id:long}", Butiran);
        g.MapPut("/{id:long}", KemasKini);
        return app;
    }

    private static async Task<IResult> Senarai(string? status, string? syarikat, string? carian, int? halaman, NpgsqlDataSource db, CancellationToken ct)
    {
        const int saiz = 50;
        var h = Math.Clamp(halaman ?? 1, 1, 100_000);
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = (await conn.QueryAsync<AduanRingkas>(new CommandDefinition(PilihRingkas + """
             WHERE (@status::text IS NULL OR a.status = @status)
               AND (@syarikat::text IS NULL OR a.syarikat_id = @syarikat)
               AND (@carian::text IS NULL OR a.no_rujukan = upper(@carian) OR a.no_pendaftaran = upper(@carian) OR lower(d.nama) LIKE '%' || lower(@carian) || '%')
             ORDER BY (a.status IN ('BARU', 'DALAM_SIASATAN')) DESC, a.dicipta_pada DESC
             LIMIT @had OFFSET @mula
            """, new
        {
            status = string.IsNullOrWhiteSpace(status) ? null : status,
            syarikat = string.IsNullOrWhiteSpace(syarikat) ? null : syarikat.Trim().ToUpperInvariant(),
            carian = string.IsNullOrWhiteSpace(carian) ? null : carian.Trim(),
            had = saiz + 1,
            mula = (h - 1) * saiz,
        }, cancellationToken: ct))).ToList();
        return TypedResults.Ok(new HalamanAduan(h, rows.Count > saiz, rows.Take(saiz).ToList()));
    }

    private const string PilihPenuh = """
        SELECT a.id AS Id, a.no_rujukan AS NoRujukan, a.kategori AS Kategori, a.keterangan AS Keterangan, a.status AS Status, a.berasas AS Berasas,
               a.pemandu_id AS PemanduId, d.nama AS NamaPemandu, a.syarikat_id AS SyarikatId, s.nama AS NamaSyarikat, a.no_pendaftaran AS NoPendaftaran,
               a.masa_kejadian AS MasaKejadian, a.lokasi_kejadian AS LokasiKejadian, a.nama_pengadu AS NamaPengadu, a.telefon_pengadu AS TelefonPengadu,
               a.emel_pengadu AS EmelPengadu, a.catatan_pegawai AS CatatanPegawai, a.ditugaskan_kepada AS DitugaskanKepada,
               a.dicipta_pada AS DiciptaPada, a.dikemas_kini_pada AS DikemasKiniPada, a.dikemas_kini_oleh AS DikemasKiniOleh
        FROM pemandu.aduan a
        LEFT JOIN pemandu.pemandu d ON d.id = a.pemandu_id
        LEFT JOIN teras.syarikat s ON s.id = a.syarikat_id
        WHERE a.id = @id
        """;

    private static async Task<IResult> Butiran(long id, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var a = await conn.QuerySingleOrDefaultAsync<AduanPenuh>(new CommandDefinition(PilihPenuh, new { id }, cancellationToken: ct));
        if (a is null) return TypedResults.NotFound();
        await audit.RekodCapaianAsync(TindakanAudit.AduanDilihat, id.ToString(), null, ct);
        return TypedResults.Ok(a);
    }

    /// <summary>Allowed moves. A closed complaint can be reopened to DALAM_SIASATAN (e.g. new evidence).</summary>
    public static bool PeralihanSah(string dari, string ke) => (dari, ke) switch
    {
        ("BARU", "DALAM_SIASATAN" or "SELESAI" or "DITOLAK") => true,
        ("DALAM_SIASATAN", "SELESAI" or "DITOLAK") => true,
        ("SELESAI" or "DITOLAK", "DALAM_SIASATAN") => true,
        _ => dari == ke,
    };

    private static async Task<IResult> KemasKini(long id, KemasKiniAduanMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var ralat = new Dictionary<string, string[]>();
        if (!Status.Contains(masuk.Status)) ralat["status"] = ["Status tidak sah."];
        var tutup = masuk.Status is "SELESAI" or "DITOLAK";
        if (tutup && masuk.Berasas is null) ralat["berasas"] = ["Nyatakan sama ada aduan berasas sebelum menutupnya."];
        if (masuk.Status == "DITOLAK" && masuk.Berasas == true) ralat["berasas"] = ["Aduan yang ditolak tidak boleh ditanda berasas."];
        if (tutup && string.IsNullOrWhiteSpace(masuk.CatatanPegawai)) ralat["catatanPegawai"] = ["Catatan kepada pengadu diperlukan semasa menutup aduan."];
        if (masuk.CatatanPegawai?.Length > 2000) ralat["catatanPegawai"] = ["Catatan terlalu panjang."];
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var dari = await conn.ExecuteScalarAsync<string?>(new CommandDefinition("SELECT status FROM pemandu.aduan WHERE id = @id FOR UPDATE",
            new { id }, tx, cancellationToken: ct));
        if (dari is null) return TypedResults.NotFound();
        if (!PeralihanSah(dari, masuk.Status))
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["status"] = [$"Status tidak boleh ditukar dari {dari} ke {masuk.Status}."] });

        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE pemandu.aduan SET status = @Status, berasas = @berasas, catatan_pegawai = @catatan, ditugaskan_kepada = @tugas,
                   dikemas_kini_pada = now(), dikemas_kini_oleh = @oleh
            WHERE id = @id
            """, new
        {
            id,
            masuk.Status,
            berasas = tutup ? masuk.Berasas : null,
            catatan = string.IsNullOrWhiteSpace(masuk.CatatanPegawai) ? null : masuk.CatatanPegawai.Trim(),
            tugas = string.IsNullOrWhiteSpace(masuk.DitugaskanKepada) ? null : masuk.DitugaskanKepada.Trim(),
            oleh = JejakAudit.Pelaku(user),
        }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAuditPdp.AduanDikemasKini, id.ToString(), new { dari, ke = masuk.Status, masuk.Berasas }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Ok();
    }
}
