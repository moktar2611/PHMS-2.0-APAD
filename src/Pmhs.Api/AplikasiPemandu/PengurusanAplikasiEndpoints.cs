using System.Security.Claims;
using Dapper;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Bas;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.AplikasiPemandu;

public sealed record SemakanSenarai(long Id, string Jenis, DateOnly Tarikh, DateTimeOffset MasaKlien, Guid PemanduId, string NamaPemandu,
    string? SyarikatId, string? NoPendaftaran, bool Lulus, string ItemJson, string CincangSha256, DateTimeOffset DiterimaPada);

public sealed record KesediaanPemandu(Guid PemanduId, string Nama, string? SyarikatId, string? NoPendaftaran, bool? Kenderaan, bool? Pemandu,
    DateTimeOffset? MasaTerakhir);

public sealed record SosSenarai(long Id, Guid PemanduId, string NamaPemandu, string? SyarikatId, string? NoPendaftaran, DateTimeOffset MasaKlien,
    double? Latitud, double? Longitud, string? Catatan, long? AmaranId, long? RakamanId, DateTimeOffset? DitanganiPada, string? DitanganiOleh,
    string? Tindakan);

public sealed record TanganiSos(string Tindakan);

public sealed record BenangMesej(Guid PemanduId, string NamaPemandu, string? SyarikatId, string IsiTerakhir, DateTimeOffset MasaTerakhir, int BelumDibaca);

public sealed record MesejKePemandu(string Isi);

public sealed record KedudukanGanjaran(Guid PemanduId, string Nama, string? SyarikatId, int MataBulan, int MataJumlah);

/// <summary>
/// Operator and APAD side of the driver app: checklists with signatures, driver readiness today, SOS follow-up, two-way messages and
/// reward points. Company users see only their own drivers.
/// </summary>
public static class PengurusanAplikasiEndpoints
{
    public static IEndpointRouteBuilder MapPengurusanAplikasi(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/aplikasi-pemandu/urus").WithTags("Aplikasi pemandu (pengurusan)").RequireAuthorization(Polisi.PemantauanTelematik);
        g.MapGet("/semakan", Semakan);
        g.MapGet("/semakan/{id:long}/tandatangan.png", Tandatangan);
        g.MapGet("/kesediaan", Kesediaan);
        g.MapGet("/sos", Sos);
        g.MapPost("/sos/{id:long}/tangani", Tangani);
        g.MapGet("/mesej", Benang);
        g.MapGet("/mesej/{pemanduId:guid}", MesejPemandu);
        g.MapPost("/mesej/{pemanduId:guid}", Balas);
        g.MapGet("/ganjaran", Ganjaran);
        return app;
    }

    /// <summary>Officers may filter by company; company users are always limited to their own.</summary>
    private static string? Syarikat(ClaimsPrincipal user, string? diminta) =>
        user.BolehLihatSemuaSyarikat() ? (string.IsNullOrWhiteSpace(diminta) ? null : diminta.Trim().ToUpperInvariant()) : user.SyarikatId() ?? "-";

    private static async Task<IResult> Semakan(DateOnly? tarikh, string? syarikat, bool? gagal, ClaimsPrincipal user, NpgsqlDataSource db,
        TimeProvider jam, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<SemakanSenarai>(new CommandDefinition("""
            SELECT s.id AS Id, s.jenis AS Jenis, s.tarikh AS Tarikh, s.masa_klien AS MasaKlien, s.pemandu_id AS PemanduId, d.nama AS NamaPemandu,
                   s.syarikat_id AS SyarikatId, s.no_pendaftaran AS NoPendaftaran, s.lulus AS Lulus, s.item::text AS ItemJson,
                   s.cincang_sha256 AS CincangSha256, s.diterima_pada AS DiterimaPada
            FROM apl.semakan_harian s JOIN pemandu.pemandu d ON d.id = s.pemandu_id
            WHERE s.tarikh = @tarikh AND (@syarikat::text IS NULL OR s.syarikat_id = @syarikat) AND (NOT @gagal OR NOT s.lulus)
            ORDER BY s.masa_klien DESC LIMIT 500
            """, new { tarikh = tarikh ?? PenilaiOperasi.TarikhTempatan(jam.GetUtcNow()), syarikat = Syarikat(user, syarikat), gagal = gagal == true },
            cancellationToken: ct)));
    }

    private static async Task<IResult> Tandatangan(long id, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var r = await conn.QuerySingleOrDefaultAsync<(byte[] Png, string? SyarikatId)?>(new CommandDefinition(
            "SELECT tandatangan_png, syarikat_id FROM apl.semakan_harian WHERE id = @id", new { id }, cancellationToken: ct));
        if (r is null || (!user.BolehLihatSemuaSyarikat() && r.Value.SyarikatId != user.SyarikatId())) return TypedResults.NotFound();
        return TypedResults.File(r.Value.Png, "image/png");
    }

    /// <summary>Active drivers of the company with their checklist status today (null = not submitted).</summary>
    private static async Task<IResult> Kesediaan(DateOnly? tarikh, string? syarikat, ClaimsPrincipal user, NpgsqlDataSource db, TimeProvider jam,
        CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<KesediaanPemandu>(new CommandDefinition("""
            SELECT d.id AS PemanduId, d.nama AS Nama, d.syarikat_id AS SyarikatId, t.no_pendaftaran AS NoPendaftaran,
                   (SELECT bool_or(lulus) FROM apl.semakan_harian s WHERE s.pemandu_id = d.id AND s.tarikh = @tarikh AND s.jenis = 'KENDERAAN') AS Kenderaan,
                   (SELECT bool_or(lulus) FROM apl.semakan_harian s WHERE s.pemandu_id = d.id AND s.tarikh = @tarikh AND s.jenis = 'PEMANDU') AS Pemandu,
                   (SELECT max(masa_klien) FROM apl.semakan_harian s WHERE s.pemandu_id = d.id AND s.tarikh = @tarikh) AS MasaTerakhir
            FROM pemandu.pemandu d
            LEFT JOIN pemandu.penugasan t ON t.pemandu_id = d.id AND t.tamat IS NULL
            WHERE d.status = 'AKTIF' AND d.syarikat_id IS NOT NULL AND (@syarikat::text IS NULL OR d.syarikat_id = @syarikat)
            ORDER BY d.syarikat_id, d.nama LIMIT 1000
            """, new { tarikh = tarikh ?? PenilaiOperasi.TarikhTempatan(jam.GetUtcNow()), syarikat = Syarikat(user, syarikat) }, cancellationToken: ct)));
    }

    private static async Task<IResult> Sos(bool? semua, string? syarikat, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<SosSenarai>(new CommandDefinition("""
            SELECT s.id AS Id, s.pemandu_id AS PemanduId, d.nama AS NamaPemandu, s.syarikat_id AS SyarikatId, s.no_pendaftaran AS NoPendaftaran,
                   s.masa_klien AS MasaKlien, ST_Y(s.lokasi::geometry) AS Latitud, ST_X(s.lokasi::geometry) AS Longitud, s.catatan AS Catatan,
                   s.amaran_id AS AmaranId, s.rakaman_id AS RakamanId, s.ditangani_pada AS DitanganiPada, s.ditangani_oleh AS DitanganiOleh,
                   s.tindakan AS Tindakan
            FROM apl.sos s JOIN pemandu.pemandu d ON d.id = s.pemandu_id
            WHERE (@syarikat::text IS NULL OR s.syarikat_id = @syarikat) AND (@semua OR s.ditangani_pada IS NULL)
            ORDER BY s.masa_klien DESC LIMIT 200
            """, new { syarikat = Syarikat(user, syarikat), semua = semua == true }, cancellationToken: ct)));
    }

    private static async Task<IResult> Tangani(long id, TanganiSos t, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var tindakan = (t.Tindakan ?? "").Trim();
        if (tindakan.Length is < 3 or > 500)
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["tindakan"] = ["Catat tindakan yang diambil (3 hingga 500 aksara)."] });
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var r = await conn.QuerySingleOrDefaultAsync<(long? AmaranId, string? SyarikatId)?>(new CommandDefinition("""
            UPDATE apl.sos SET ditangani_pada = now(), ditangani_oleh = @oleh, tindakan = @tindakan
            WHERE id = @id AND ditangani_pada IS NULL AND (@syarikat::text IS NULL OR syarikat_id = @syarikat)
            RETURNING amaran_id, syarikat_id
            """, new { id, oleh = JejakAudit.Pelaku(user), tindakan, syarikat = user.BolehLihatSemuaSyarikat() ? null : user.SyarikatId() ?? "-" },
            tx, cancellationToken: ct));
        if (r is null) return TypedResults.NotFound();
        if (r.Value.AmaranId is { } a)
        {
            await conn.ExecuteAsync(new CommandDefinition(
                "UPDATE telematik.amaran SET diakui_pada = now(), diakui_oleh = @oleh WHERE id = @a AND diakui_pada IS NULL",
                new { a, oleh = JejakAudit.Pelaku(user) }, tx, cancellationToken: ct));
        }
        await audit.RekodAsync(TindakanAudit.SosDitangani, $"SOS {id}", new { id, tindakan }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.NoContent();
    }

    private static async Task<IResult> Benang(string? syarikat, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<BenangMesej>(new CommandDefinition("""
            SELECT DISTINCT ON (m.pemandu_id) m.pemandu_id AS PemanduId, d.nama AS NamaPemandu, d.syarikat_id AS SyarikatId, m.isi AS IsiTerakhir,
                   m.masa AS MasaTerakhir,
                   (SELECT count(*)::int FROM apl.mesej x WHERE x.pemandu_id = m.pemandu_id AND x.arah = 'DARI_PEMANDU' AND x.dibaca_pada IS NULL) AS BelumDibaca
            FROM apl.mesej m JOIN pemandu.pemandu d ON d.id = m.pemandu_id
            WHERE (@syarikat::text IS NULL OR d.syarikat_id = @syarikat)
            ORDER BY m.pemandu_id, m.id DESC
            """, new { syarikat = Syarikat(user, syarikat) }, cancellationToken: ct)));
    }

    private static async Task<bool> BolehAsync(NpgsqlConnection conn, ClaimsPrincipal user, Guid pemanduId, CancellationToken ct)
    {
        if (user.BolehLihatSemuaSyarikat()) return await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM pemandu.pemandu WHERE id = @pemanduId)", new { pemanduId }, cancellationToken: ct));
        return await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
            "SELECT EXISTS (SELECT 1 FROM pemandu.pemandu WHERE id = @pemanduId AND syarikat_id = @s)", new { pemanduId, s = user.SyarikatId() },
            cancellationToken: ct));
    }

    private static async Task<IResult> MesejPemandu(Guid pemanduId, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        if (!await BolehAsync(conn, user, pemanduId, ct)) return TypedResults.NotFound();
        var senarai = await conn.QueryAsync<Mesej>(new CommandDefinition("""
            SELECT id AS Id, arah AS Arah, pihak AS Pihak, pengirim AS Pengirim, isi AS Isi, masa AS Masa, dibaca_pada AS DibacaPada
            FROM apl.mesej WHERE pemandu_id = @pemanduId ORDER BY id DESC LIMIT 200
            """, new { pemanduId }, cancellationToken: ct));
        // Opening the conversation marks the driver's messages as read.
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE apl.mesej SET dibaca_pada = now() WHERE pemandu_id = @pemanduId AND arah = 'DARI_PEMANDU' AND dibaca_pada IS NULL",
            new { pemanduId }, cancellationToken: ct));
        var nama = await conn.ExecuteScalarAsync<string>(new CommandDefinition("SELECT nama FROM pemandu.pemandu WHERE id = @pemanduId",
            new { pemanduId }, cancellationToken: ct));
        return TypedResults.Ok(new { nama, mesej = senarai.Reverse() });
    }

    private static async Task<IResult> Balas(Guid pemanduId, MesejKePemandu m, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        var isi = (m.Isi ?? "").Trim();
        if (isi.Length is < 1 or > 1000)
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["isi"] = ["Mesej mesti 1 hingga 1000 aksara."] });
        await using var conn = await db.OpenConnectionAsync(ct);
        if (!await BolehAsync(conn, user, pemanduId, ct)) return TypedResults.NotFound();
        var id = await conn.ExecuteScalarAsync<long>(new CommandDefinition("""
            INSERT INTO apl.mesej (pemandu_id, syarikat_id, arah, pengirim, pihak, isi)
            SELECT id, syarikat_id, 'KE_PEMANDU', @oleh, @pihak, @isi FROM pemandu.pemandu WHERE id = @pemanduId
            RETURNING id
            """, new { pemanduId, oleh = JejakAudit.Pelaku(user), pihak = user.BolehLihatSemuaSyarikat() ? "APAD" : "PENGENDALI", isi },
            cancellationToken: ct));
        return TypedResults.Created($"/api/aplikasi-pemandu/urus/mesej/{pemanduId}", new { id });
    }

    private static async Task<IResult> Ganjaran(DateOnly? bulan, string? syarikat, ClaimsPrincipal user, NpgsqlDataSource db, TimeProvider jam,
        CancellationToken ct)
    {
        var b = bulan ?? PenilaiOperasi.TarikhTempatan(jam.GetUtcNow());
        var mula = new DateOnly(b.Year, b.Month, 1);
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<KedudukanGanjaran>(new CommandDefinition("""
            SELECT d.id AS PemanduId, d.nama AS Nama, d.syarikat_id AS SyarikatId,
                   COALESCE(sum(m.mata) FILTER (WHERE m.tarikh >= @mula AND m.tarikh < @akhir), 0)::int AS MataBulan,
                   COALESCE(sum(m.mata), 0)::int AS MataJumlah
            FROM pemandu.pemandu d JOIN apl.mata_ganjaran m ON m.pemandu_id = d.id
            WHERE (@syarikat::text IS NULL OR d.syarikat_id = @syarikat)
            GROUP BY d.id, d.nama, d.syarikat_id
            ORDER BY MataBulan DESC, MataJumlah DESC LIMIT 200
            """, new { mula, akhir = mula.AddMonths(1), syarikat = Syarikat(user, syarikat) }, cancellationToken: ct)));
    }
}
