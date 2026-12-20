using System.Security.Claims;
using Dapper;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Pemandu;

/// <summary>
/// Modul Pengendali (proposal s.5.3): operators register their drivers, assign them to vehicles, and pay per search
/// for the performance summary of any driver in the repository (not the full record). Everything is limited to the
/// syarikat_id on the user's Keycloak profile.
/// </summary>
public static class PengendaliEndpoints
{
    public static readonly string[] Tujuan = ["PENGAMBILAN", "SEMAKAN_BERKALA", "SIASATAN"];

    public static IEndpointRouteBuilder MapPengendali(this IEndpointRouteBuilder app)
    {
        var g = app.MapGroup("/api/pengendali").WithTags("Modul Pengendali").RequireAuthorization(Polisi.Pengendali);
        g.MapGet("/pemandu", PemanduSaya);
        g.MapGet("/pemandu/{id:guid}", RingkasanPemanduSaya);
        g.MapPost("/pemandu", DaftarPemandu);
        g.MapPost("/pemandu/{id:guid}/lepas", LepasPemandu);
        g.MapGet("/penugasan", PenugasanSaya);
        g.MapPost("/carian", Cari);
        g.MapGet("/carian", SejarahCarian);
        g.MapGet("/carian/{id:long}", LihatCarian);
        g.MapGet("/bil", BilSaya);
        g.MapGet("/aduan", AduanSaya);
        return app;
    }

    private static string Syarikat(ClaimsPrincipal user) => user.SyarikatId()!;

    // ---------- Own drivers ----------

    private static async Task<IResult> PemanduSaya(ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<PemanduSenarai>(new CommandDefinition("""
            SELECT d.id AS Id, pemandu.kp_buka(d.no_kp_sulit) AS NoKp, d.nama AS Nama, d.syarikat_id AS SyarikatId, s.nama AS NamaSyarikat, d.status AS Status,
                   psv.status AS StatusPsv, psv.tarikh_luput AS PsvLuput, t.no_pendaftaran AS KenderaanSemasa, d.agensi_disemak_pada AS AgensiDisemakPada
            FROM pemandu.pemandu d
            JOIN teras.syarikat s ON s.id = d.syarikat_id
            LEFT JOIN LATERAL (SELECT status, tarikh_luput FROM pemandu.lesen l WHERE l.pemandu_id = d.id AND l.jenis = 'PSV'
                               ORDER BY (l.status = 'SAH') DESC, l.tarikh_luput DESC NULLS LAST LIMIT 1) psv ON true
            LEFT JOIN pemandu.penugasan t ON t.pemandu_id = d.id AND t.tamat IS NULL
            WHERE d.syarikat_id = @syarikat
            ORDER BY d.nama
            """, new { syarikat = Syarikat(user) }, cancellationToken: ct));
        return TypedResults.Ok(rows);
    }

    /// <summary>Free summary for the operator's own drivers (they are its employees), with the QR token for the card.</summary>
    private static async Task<IResult> RingkasanPemanduSaya(Guid id, ClaimsPrincipal user, NpgsqlDataSource db, RepositoriPemandu repo, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var d = await conn.QuerySingleOrDefaultAsync<(string NoKp, string? SyarikatId, DateTimeOffset? Disemak)?>(new CommandDefinition(
            "SELECT pemandu.kp_buka(no_kp_sulit) AS no_kp, syarikat_id, agensi_disemak_pada FROM pemandu.pemandu WHERE id = @id", new { id }, cancellationToken: ct));
        if (d is null || d.Value.SyarikatId != Syarikat(user)) return TypedResults.NotFound();
        var p = await RepositoriPemandu.ParameterAsync(conn, ct);
        var gagal = await repo.SegarkanJikaLamaAsync(id, d.Value.NoKp, d.Value.Disemak, p, ct);
        var r = await repo.RingkasanAsync(conn, id, p, gagal, ct);
        var tugas = await PemanduEndpoints.PenugasanAsync(conn, "t.pemandu_id = @id AND t.syarikat_id = @syarikat", new { id, syarikat = Syarikat(user) }, ct);
        return TypedResults.Ok(new { ringkasan = r, noKp = d.Value.NoKp, penugasan = tugas });
    }

    /// <summary>
    /// Registers a driver under the operator. New IC: creates the driver and asks the agencies. Existing driver with no
    /// employer: links. Existing driver at another company: refused (GUESS: the previous operator, or APAD, must
    /// release them first, so one operator cannot take another's driver).
    /// </summary>
    private static async Task<IResult> DaftarPemandu(PemanduPengendaliMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, RepositoriPemandu repo,
        JejakAudit audit, CancellationToken ct)
    {
        var ralat = PemanduEndpoints.Sahkan(masuk.NoKp, masuk.Nama, masuk.NoTelefon);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        var kp = RepositoriPemandu.NormalkanKp(masuk.NoKp)!;
        var syarikat = Syarikat(user);

        Guid id;
        await using (var conn = await db.OpenConnectionAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            var sedia = await conn.QuerySingleOrDefaultAsync<(Guid Id, string? SyarikatId)?>(new CommandDefinition(
                "SELECT id, syarikat_id FROM pemandu.pemandu WHERE no_kp_indeks = pemandu.kp_indeks(@kp) FOR UPDATE", new { kp }, tx, cancellationToken: ct));
            if (sedia is { SyarikatId: not null } s)
            {
                return TypedResults.ValidationProblem(new Dictionary<string, string[]>
                {
                    ["noKp"] = [s.SyarikatId == syarikat
                        ? "Pemandu ini sudah berdaftar dengan syarikat anda."
                        : "Pemandu ini masih berdaftar dengan syarikat lain. Syarikat tersebut atau APAD perlu melepaskannya dahulu."],
                });
            }
            if (sedia is { } ada)
            {
                id = ada.Id;
                await conn.ExecuteAsync(new CommandDefinition("UPDATE pemandu.pemandu SET syarikat_id = @syarikat, dikemas_kini_pada = now() WHERE id = @id",
                    new { id, syarikat }, tx, cancellationToken: ct));
                await audit.RekodAsync(TindakanAuditPdp.PemanduDidaftarPengendali, id.ToString(), new { syarikat, baharu = false }, ct, conn, tx);
                await tx.CommitAsync(ct);
            }
            else
            {
                id = Guid.Empty;
            }
        }

        if (id == Guid.Empty)
        {
            var hasil = await PemanduEndpoints.CiptaRekodAsync(db, audit, kp, masuk.Nama.Trim(), string.IsNullOrWhiteSpace(masuk.NoTelefon) ? null : masuk.NoTelefon.Trim(),
                syarikat, "AKTIF", JejakAudit.Pelaku(user), ct);
            if (hasil.Ralat is not null) return TypedResults.ValidationProblem(hasil.Ralat);
            id = hasil.Id;
            await audit.RekodAsync(TindakanAuditPdp.PemanduDidaftarPengendali, id.ToString(), new { syarikat, baharu = true }, ct);
        }
        var segerak = await repo.SegarkanAgensiAsync(id, kp, ct);
        return TypedResults.Created($"/api/pengendali/pemandu/{id}", new { id, segerak.AgensiGagal });
    }

    private static async Task<IResult> LepasPemandu(Guid id, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var syarikat = Syarikat(user);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var n = await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE pemandu.pemandu SET syarikat_id = NULL, dikemas_kini_pada = now() WHERE id = @id AND syarikat_id = @syarikat",
            new { id, syarikat }, tx, cancellationToken: ct));
        if (n == 0) return TypedResults.NotFound();
        await conn.ExecuteAsync(new CommandDefinition("UPDATE pemandu.penugasan SET tamat = now() WHERE pemandu_id = @id AND tamat IS NULL",
            new { id }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAuditPdp.PemanduDilepaskan, id.ToString(), new { syarikat }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Ok();
    }

    private static async Task<IResult> PenugasanSaya(ClaimsPrincipal user, bool? semua, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await PemanduEndpoints.PenugasanAsync(conn,
            semua == true ? "t.syarikat_id = @syarikat" : "t.syarikat_id = @syarikat AND t.tamat IS NULL", new { syarikat = Syarikat(user) }, ct));
    }

    // ---------- Paid search ----------

    /// <summary>
    /// Search by exact IC number only (no name search: the repository is not a people-finder). A match is charged
    /// pdp.caj_carian_sen unless the same company searched the same driver within pdp.jam_lihat_semula_percuma;
    /// no match is free. The operator must declare a lawful purpose (Akta 709).
    /// </summary>
    private static async Task<IResult> Cari(CarianMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, RepositoriPemandu repo, JejakAudit audit, CancellationToken ct)
    {
        var ralat = new Dictionary<string, string[]>();
        var kp = RepositoriPemandu.NormalkanKp(masuk.NoKp);
        if (kp is null) ralat["noKp"] = ["No. kad pengenalan mesti 12 digit."];
        if (!Tujuan.Contains(masuk.Tujuan)) ralat["tujuan"] = ["Pilih tujuan carian."];
        if (!masuk.Akuan) ralat["akuan"] = ["Sila sahkan akuan tujuan carian dan persetujuan caj."];
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        var syarikat = Syarikat(user);
        var pengguna = JejakAudit.Pelaku(user);

        await using var conn = await db.OpenConnectionAsync(ct);
        var p = await RepositoriPemandu.ParameterAsync(conn, ct);
        var jamPercuma = p.GetValueOrDefault(KunciParameterPdp.JamLihatSemulaPercuma, 24);
        var d = await conn.QuerySingleOrDefaultAsync<(Guid Id, DateTimeOffset? Disemak)?>(new CommandDefinition(
            "SELECT id, agensi_disemak_pada FROM pemandu.pemandu WHERE no_kp_indeks = pemandu.kp_indeks(@kp)", new { kp }, cancellationToken: ct));

        long carianId;
        int caj;
        bool cajBaharu;
        DateTimeOffset masa;
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            // Serialise a company's searches so a double-click cannot charge twice.
            await conn.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(hashtext('pdp.carian:' || @syarikat))", new { syarikat }, tx, cancellationToken: ct));
            var baruIni = d is null ? false : await conn.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS (SELECT 1 FROM pemandu.carian WHERE syarikat_id = @syarikat AND pemandu_id = @id AND caj_sen > 0
                               AND masa > now() - make_interval(hours => @jam))
                """, new { syarikat, id = d.Value.Id, jam = jamPercuma }, tx, cancellationToken: ct));
            cajBaharu = d is not null && !baruIni;
            caj = cajBaharu ? p.GetValueOrDefault(KunciParameterPdp.CajCarianSen, 500) : 0;
            (carianId, masa) = await conn.QuerySingleAsync<(long, DateTimeOffset)>(new CommandDefinition("""
                INSERT INTO pemandu.carian (syarikat_id, pengguna, tujuan, pemandu_id, caj_sen) VALUES (@syarikat, @pengguna, @Tujuan, @id, @caj)
                RETURNING id, masa
                """, new { syarikat, pengguna, masuk.Tujuan, id = d?.Id, caj }, tx, cancellationToken: ct));
            await audit.RekodAsync(TindakanAuditPdp.CarianPemandu, d?.Id.ToString(), new { carianId, masuk.Tujuan, dijumpai = d is not null, caj }, ct, conn, tx);
            await tx.CommitAsync(ct);
        }

        if (d is null) return TypedResults.Ok(new HasilCarian(carianId, false, 0, false, masa, null));
        var gagal = await repo.SegarkanJikaLamaAsync(d.Value.Id, kp!, d.Value.Disemak, p, ct);
        var ringkasan = await repo.RingkasanAsync(conn, d.Value.Id, p, gagal, ct);
        return TypedResults.Ok(new HasilCarian(carianId, true, caj, cajBaharu, masa.AddHours(jamPercuma), ringkasan));
    }

    /// <summary>Re-open a past result without a new charge, within the free window. After that a new search is needed.</summary>
    private static async Task<IResult> LihatCarian(long id, ClaimsPrincipal user, NpgsqlDataSource db, RepositoriPemandu repo, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var c = await conn.QuerySingleOrDefaultAsync<(DateTimeOffset Masa, Guid? PemanduId, int CajSen)?>(new CommandDefinition(
            "SELECT masa, pemandu_id, caj_sen FROM pemandu.carian WHERE id = @id AND syarikat_id = @syarikat",
            new { id, syarikat = Syarikat(user) }, cancellationToken: ct));
        if (c is null) return TypedResults.NotFound();
        var p = await RepositoriPemandu.ParameterAsync(conn, ct);
        var hingga = c.Value.Masa.AddHours(p.GetValueOrDefault(KunciParameterPdp.JamLihatSemulaPercuma, 24));
        if (c.Value.PemanduId is null) return TypedResults.Ok(new HasilCarian(id, false, 0, false, hingga, null));
        if (DateTimeOffset.UtcNow > hingga)
            return TypedResults.Problem(statusCode: StatusCodes.Status410Gone, title: "Tempoh lihat semula telah tamat. Buat carian baharu.");
        var r = await repo.RingkasanAsync(conn, c.Value.PemanduId.Value, p, [], ct);
        return TypedResults.Ok(new HasilCarian(id, true, c.Value.CajSen, c.Value.CajSen > 0, hingga, r)); // CajBaharu: this search was charged
    }

    private static async Task<IResult> SejarahCarian(ClaimsPrincipal user, string? bulan, NpgsqlDataSource db, CancellationToken ct)
    {
        var (mula, tamat) = BilEndpoints.JulatBulan(bulan);
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = (await conn.QueryAsync<(long Id, DateTimeOffset Masa, string Pengguna, string Tujuan, Guid? PemanduId, string? Nama, string? NoKp, int CajSen, string? NoBil)>(
            new CommandDefinition("""
                SELECT c.id, c.masa, c.pengguna, c.tujuan, c.pemandu_id, d.nama, pemandu.kp_buka(d.no_kp_sulit) AS no_kp, c.caj_sen, b.no_bil
                FROM pemandu.carian c
                LEFT JOIN pemandu.pemandu d ON d.id = c.pemandu_id
                LEFT JOIN pemandu.bil b ON b.id = c.bil_id
                WHERE c.syarikat_id = @syarikat AND (@mula::timestamptz IS NULL OR (c.masa >= @mula AND c.masa < @tamat))
                ORDER BY c.masa DESC LIMIT 500
                """, new { syarikat = Syarikat(user), mula, tamat }, cancellationToken: ct)))
            .Select(r => new CarianSejarah(r.Id, r.Masa, r.Pengguna, r.Tujuan, r.PemanduId, r.Nama, r.NoKp is null ? null : RepositoriPemandu.TopengKp(r.NoKp), r.CajSen, r.NoBil))
            .ToList();
        return TypedResults.Ok(rows);
    }

    private static async Task<IResult> BilSaya(ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var bil = await conn.QueryAsync<Bil>(new CommandDefinition(BilEndpoints.PilihBil + " WHERE b.syarikat_id = @syarikat ORDER BY b.bulan DESC",
            new { syarikat = Syarikat(user) }, cancellationToken: ct));
        var belumDibil = await conn.QuerySingleAsync<(int Bilangan, int JumlahSen)>(new CommandDefinition("""
            SELECT count(*)::int, COALESCE(sum(caj_sen), 0)::int FROM pemandu.carian WHERE syarikat_id = @syarikat AND bil_id IS NULL AND caj_sen > 0
            """, new { syarikat = Syarikat(user) }, cancellationToken: ct));
        return TypedResults.Ok(new { bil, belumDibil = new { belumDibil.Bilangan, belumDibil.JumlahSen } });
    }

    /// <summary>Complaints about the company or its drivers. Complainant contact details are withheld (Akta 709).</summary>
    private static async Task<IResult> AduanSaya(ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = await conn.QueryAsync<AduanRingkas>(new CommandDefinition(AduanEndpoints.PilihRingkas + """
             WHERE a.syarikat_id = @syarikat ORDER BY a.dicipta_pada DESC LIMIT 500
            """, new { syarikat = Syarikat(user) }, cancellationToken: ct));
        return TypedResults.Ok(rows);
    }
}
