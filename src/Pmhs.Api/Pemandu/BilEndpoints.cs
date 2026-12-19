using System.Diagnostics;
using System.Globalization;
using System.Security.Claims;
using Dapper;
using Npgsql;
using Pmhs.Api.Integrasi;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Pemandu;

/// <summary>
/// Modul Pentadbiran (PDP) pieces that need the administrator: monthly search bills (postpaid, decided by Moktar
/// 2026-12-19), announcements for the public portal, and the integration status page.
/// </summary>
public static class BilEndpoints
{
    private static readonly TimeSpan Myt = TimeSpan.FromHours(8);

    internal const string PilihBil = """
        SELECT b.id AS Id, b.no_bil AS NoBil, b.syarikat_id AS SyarikatId, s.nama AS NamaSyarikat, b.bulan AS Bulan, b.bilangan_carian AS BilanganCarian,
               b.jumlah_sen AS JumlahSen, b.status AS Status, b.rujukan_gerbang AS RujukanGerbang, b.rujukan_bayaran AS RujukanBayaran,
               b.dijana_pada AS DijanaPada, b.dijana_oleh AS DijanaOleh, b.dibayar_pada AS DibayarPada
        FROM pemandu.bil b JOIN teras.syarikat s ON s.id = b.syarikat_id
        """;

    public static RouteGroupBuilder MapPentadbiranPdp(this RouteGroupBuilder admin)
    {
        admin.MapGet("/bil", SenaraiBil);
        admin.MapPost("/bil/jana", JanaBil);
        admin.MapPost("/bil/{id:long}/bayar", TandaDibayar);
        admin.MapPost("/bil/{id:long}/batal", Batal);

        admin.MapGet("/pengumuman", SenaraiPengumuman);
        admin.MapPost("/pengumuman", CiptaPengumuman);
        admin.MapPut("/pengumuman/{id:int}", KemasKiniPengumuman);

        admin.MapGet("/integrasi", StatusIntegrasi);
        admin.MapPost("/integrasi/{sistem}/uji", UjiCapaian);
        return admin;
    }

    /// <summary>"2026-12" -> [1 Dec 00:00 MYT, 1 Jan 00:00 MYT). Null or unreadable -> (null, null).</summary>
    public static (DateTimeOffset? Mula, DateTimeOffset? Tamat) JulatBulan(string? bulan)
    {
        if (!DateTime.TryParseExact(bulan, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var b)) return (null, null);
        // Npgsql only writes UTC DateTimeOffsets.
        var mula = new DateTimeOffset(b.Year, b.Month, 1, 0, 0, 0, Myt);
        return (mula.ToUniversalTime(), mula.AddMonths(1).ToUniversalTime());
    }

    /// <summary>The bill's "bulan" column: first day of the month in Malaysia time.</summary>
    private static DateTime HariBulan(DateTimeOffset mula) => mula.ToOffset(Myt).Date;

    // ---------- Bills ----------

    private static async Task<IResult> SenaraiBil(string? bulan, string? syarikat, string? status, NpgsqlDataSource db, CancellationToken ct)
    {
        var (mula, _) = JulatBulan(bulan);
        await using var conn = await db.OpenConnectionAsync(ct);
        var bil = await conn.QueryAsync<Bil>(new CommandDefinition(PilihBil + """
             WHERE (@bulan::date IS NULL OR b.bulan = @bulan)
               AND (@syarikat::text IS NULL OR b.syarikat_id = @syarikat)
               AND (@status::text IS NULL OR b.status = @status)
             ORDER BY b.bulan DESC, b.syarikat_id
             LIMIT 1000
            """, new
        {
            bulan = mula is { } m ? HariBulan(m) : (DateTime?)null,
            syarikat = string.IsNullOrWhiteSpace(syarikat) ? null : syarikat.Trim().ToUpperInvariant(),
            status = string.IsNullOrWhiteSpace(status) ? null : status,
        }, cancellationToken: ct));
        var belum = await conn.QueryAsync<(string SyarikatId, string Bulan, int Bilangan, int JumlahSen)>(new CommandDefinition("""
            SELECT syarikat_id, to_char(masa AT TIME ZONE 'Asia/Kuala_Lumpur', 'YYYY-MM'), count(*)::int, sum(caj_sen)::int
            FROM pemandu.carian WHERE bil_id IS NULL AND caj_sen > 0
            GROUP BY 1, 2 ORDER BY 2, 1
            """, cancellationToken: ct));
        return TypedResults.Ok(new { bil, belumDibil = belum.Select(b => new { b.SyarikatId, b.Bulan, b.Bilangan, b.JumlahSen }) });
    }

    /// <summary>
    /// One bill per company for a month that has ended, covering its unbilled charged searches, then sent to iSPKP/iGFMAS.
    /// A gateway failure keeps the bill (status BELUM_DIBAYAR, no gateway reference); running Jana again re-sends those.
    /// </summary>
    private static async Task<IResult> JanaBil(JanaBilMasuk masuk, ClaimsPrincipal user, NpgsqlDataSource db, JejakAudit audit,
        IGerbangBayaran gerbang, PencatatIntegrasi integrasi, CancellationToken ct)
    {
        var (mula, tamat) = JulatBulan(masuk.Bulan);
        if (mula is null) return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["bulan"] = ["Bulan mesti dalam format YYYY-MM."] });
        if (tamat > DateTimeOffset.UtcNow) return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["bulan"] = ["Bil hanya boleh dijana selepas bulan tersebut tamat."] });
        var oleh = JejakAudit.Pelaku(user);
        var bulanTeks = mula.Value.ToOffset(Myt).ToString("yyyyMM", CultureInfo.InvariantCulture);
        var dijana = 0;

        await using (var conn = await db.OpenConnectionAsync(ct))
        await using (var tx = await conn.BeginTransactionAsync(ct))
        {
            await conn.ExecuteAsync(new CommandDefinition("SELECT pg_advisory_xact_lock(hashtext('pdp.jana_bil'))", transaction: tx, cancellationToken: ct));
            var kumpulan = await conn.QueryAsync<(string SyarikatId, int Bilangan, int Jumlah)>(new CommandDefinition("""
                SELECT syarikat_id, count(*)::int, sum(caj_sen)::int FROM pemandu.carian
                WHERE bil_id IS NULL AND caj_sen > 0 AND masa >= @mula AND masa < @tamat
                GROUP BY syarikat_id
                """, new { mula, tamat }, tx, cancellationToken: ct));
            foreach (var k in kumpulan)
            {
                var noBil = $"BIL-PDP-{bulanTeks}-{k.SyarikatId}";
                var bilId = await conn.ExecuteScalarAsync<long?>(new CommandDefinition("""
                    INSERT INTO pemandu.bil (no_bil, syarikat_id, bulan, bilangan_carian, jumlah_sen, dijana_oleh)
                    VALUES (@noBil, @SyarikatId, @bulan, @Bilangan, @Jumlah, @oleh)
                    ON CONFLICT (syarikat_id, bulan) WHERE status <> 'DIBATALKAN' DO NOTHING RETURNING id
                    """, new { noBil, k.SyarikatId, bulan = HariBulan(mula.Value), k.Bilangan, k.Jumlah, oleh }, tx, cancellationToken: ct));
                if (bilId is null) continue; // a bill for that month exists already; late searches roll into the next run by hand (GUESS)
                await conn.ExecuteAsync(new CommandDefinition("""
                    UPDATE pemandu.carian SET bil_id = @bilId
                    WHERE bil_id IS NULL AND caj_sen > 0 AND syarikat_id = @SyarikatId AND masa >= @mula AND masa < @tamat
                    """, new { bilId, k.SyarikatId, mula, tamat }, tx, cancellationToken: ct));
                await audit.RekodAsync(TindakanAuditPdp.BilDijana, noBil, new { k.Bilangan, jumlahSen = k.Jumlah }, ct, conn, tx);
                dijana++;
            }
            await tx.CommitAsync(ct);
        }

        // Send every unsent bill of the month to the gateway.
        var gagal = new List<string>();
        await using var c2 = await db.OpenConnectionAsync(ct);
        var belumHantar = (await c2.QueryAsync<Bil>(new CommandDefinition(PilihBil + " WHERE b.bulan = @bulan AND b.rujukan_gerbang IS NULL AND b.status = 'BELUM_DIBAYAR'",
            new { bulan = HariBulan(mula.Value) }, cancellationToken: ct))).ToList();
        foreach (var b in belumHantar)
        {
            try
            {
                var rujukan = await integrasi.PanggilAsync(gerbang.Kod, "HANTAR_BIL", null,
                    t => gerbang.HantarBilAsync(new BilUntukGerbang(b.NoBil, b.SyarikatId, b.NamaSyarikat ?? b.SyarikatId, b.Bulan, b.BilanganCarian, b.JumlahSen), t), ct);
                await c2.ExecuteAsync(new CommandDefinition("UPDATE pemandu.bil SET rujukan_gerbang = @rujukan WHERE id = @Id", new { rujukan, b.Id }, cancellationToken: ct));
            }
            catch (AgensiTidakTersediaException)
            {
                gagal.Add(b.NoBil);
            }
        }
        var semua = (await c2.QueryAsync<Bil>(new CommandDefinition(PilihBil + " WHERE b.bulan = @bulan ORDER BY b.syarikat_id",
            new { bulan = HariBulan(mula.Value) }, cancellationToken: ct))).ToList();
        return TypedResults.Ok(new HasilJanaBil(dijana, semua, gagal));
    }

    private static async Task<IResult> TandaDibayar(long id, BayarBilMasuk masuk, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var rujukan = masuk.RujukanBayaran?.Trim();
        if (string.IsNullOrEmpty(rujukan) || rujukan.Length > 64)
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["rujukanBayaran"] = ["No. resit / rujukan bayaran diperlukan (maksimum 64 aksara)."] });
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var noBil = await conn.ExecuteScalarAsync<string?>(new CommandDefinition("""
            UPDATE pemandu.bil SET status = 'DIBAYAR', rujukan_bayaran = @rujukan, dibayar_pada = now()
            WHERE id = @id AND status = 'BELUM_DIBAYAR' RETURNING no_bil
            """, new { id, rujukan }, tx, cancellationToken: ct));
        if (noBil is null) return TypedResults.Problem(statusCode: 409, title: "Bil tidak dijumpai atau bukan berstatus belum dibayar.");
        await audit.RekodAsync(TindakanAuditPdp.BilDibayar, noBil, new { rujukan }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Ok();
    }

    /// <summary>Cancels an unpaid bill and releases its searches so a corrected bill can be generated.</summary>
    private static async Task<IResult> Batal(long id, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var noBil = await conn.ExecuteScalarAsync<string?>(new CommandDefinition("""
            UPDATE pemandu.bil SET status = 'DIBATALKAN', no_bil = no_bil || '-BATAL-' || id
            WHERE id = @id AND status = 'BELUM_DIBAYAR' RETURNING no_bil
            """, new { id }, tx, cancellationToken: ct));
        if (noBil is null) return TypedResults.Problem(statusCode: 409, title: "Hanya bil belum dibayar boleh dibatalkan.");
        await conn.ExecuteAsync(new CommandDefinition("UPDATE pemandu.carian SET bil_id = NULL WHERE bil_id = @id", new { id }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAuditPdp.BilDibatalkan, noBil, null, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Ok();
    }

    // ---------- Announcements ----------

    private const string PilihPengumuman = """
        SELECT id AS Id, tajuk AS Tajuk, isi AS Isi, mula AS Mula, tamat AS Tamat, aktif AS Aktif, dikemas_kini_pada AS DikemasKiniPada
        FROM tadbir.pengumuman
        """;

    internal static async Task<IEnumerable<Pengumuman>> PengumumanAktifAsync(NpgsqlConnection conn, CancellationToken ct) =>
        await conn.QueryAsync<Pengumuman>(new CommandDefinition(PilihPengumuman + " WHERE aktif AND mula <= now() AND (tamat IS NULL OR tamat > now()) ORDER BY mula DESC LIMIT 20",
            cancellationToken: ct));

    private static async Task<IResult> SenaraiPengumuman(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return TypedResults.Ok(await conn.QueryAsync<Pengumuman>(new CommandDefinition(PilihPengumuman + " ORDER BY mula DESC", cancellationToken: ct)));
    }

    private static Dictionary<string, string[]> SahkanPengumuman(PengumumanMasuk p)
    {
        var ralat = new Dictionary<string, string[]>();
        if ((p.Tajuk?.Trim().Length ?? 0) is < 3 or > 200) ralat["tajuk"] = ["Tajuk mesti 3 hingga 200 aksara."];
        if ((p.Isi?.Trim().Length ?? 0) is < 3 or > 4000) ralat["isi"] = ["Isi mesti 3 hingga 4000 aksara."];
        if (p.Tamat is { } t && t <= (p.Mula ?? DateTimeOffset.UtcNow)) ralat["tamat"] = ["Tarikh tamat mesti selepas tarikh mula."];
        return ralat;
    }

    private static async Task<IResult> CiptaPengumuman(PengumumanMasuk p, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var ralat = SahkanPengumuman(p);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var id = await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
            INSERT INTO tadbir.pengumuman (tajuk, isi, mula, tamat, aktif) VALUES (@tajuk, @isi, COALESCE(@Mula, now()), @Tamat, @Aktif) RETURNING id
            """, new { tajuk = p.Tajuk.Trim(), isi = p.Isi.Trim(), p.Mula, p.Tamat, p.Aktif }, tx, cancellationToken: ct));
        await audit.RekodAsync(TindakanAuditPdp.PengumumanDicipta, id.ToString(CultureInfo.InvariantCulture), new { p.Tajuk }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Created($"/api/pentadbiran/pengumuman/{id}", new { id });
    }

    private static async Task<IResult> KemasKiniPengumuman(int id, PengumumanMasuk p, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        var ralat = SahkanPengumuman(p);
        if (ralat.Count > 0) return TypedResults.ValidationProblem(ralat);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var n = await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE tadbir.pengumuman SET tajuk = @tajuk, isi = @isi, mula = COALESCE(@Mula, mula), tamat = @Tamat, aktif = @Aktif, dikemas_kini_pada = now()
            WHERE id = @id
            """, new { id, tajuk = p.Tajuk.Trim(), isi = p.Isi.Trim(), p.Mula, p.Tamat, p.Aktif }, tx, cancellationToken: ct));
        if (n == 0) return TypedResults.NotFound();
        await audit.RekodAsync(TindakanAuditPdp.PengumumanDikemasKini, id.ToString(CultureInfo.InvariantCulture), new { p.Tajuk, p.Aktif }, ct, conn, tx);
        await tx.CommitAsync(ct);
        return TypedResults.Ok();
    }

    // ---------- Integration status (SF-API: "pemantauan status integrasi, ujian capaian") ----------

    private static async Task<IResult> StatusIntegrasi(NpgsqlDataSource db, IEnumerable<ISambunganAgensi> sambungan, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var rows = (await conn.QueryAsync<(string Arah, string Sistem, DateTimeOffset? Terakhir, DateTimeOffset? Berjaya, string? Ralat, int Jumlah, int Gagal, int? Purata)>(
            new CommandDefinition("""
                SELECT arah, sistem, max(masa), max(masa) FILTER (WHERE berjaya),
                       (array_agg(ralat ORDER BY masa DESC) FILTER (WHERE NOT berjaya))[1],
                       count(*) FILTER (WHERE masa > now() - interval '24 hours')::int,
                       count(*) FILTER (WHERE masa > now() - interval '24 hours' AND NOT berjaya)::int,
                       (avg(tempoh_ms) FILTER (WHERE masa > now() - interval '24 hours'))::int
                FROM integrasi.log_panggilan
                WHERE masa > now() - interval '30 days'
                GROUP BY arah, sistem
                """, cancellationToken: ct))).ToDictionary(r => (r.Arah, r.Sistem));

        var hasil = new List<StatusIntegrasi>();
        foreach (var s in sambungan)
        {
            rows.Remove(("KELUAR", s.Kod), out var r);
            hasil.Add(new StatusIntegrasi("KELUAR", s.Kod, s.Nama, s.Stub, r.Terakhir, r.Berjaya, r.Ralat, r.Jumlah, r.Gagal, r.Purata));
        }
        hasil.AddRange(rows.Values.OrderBy(r => r.Arah).ThenBy(r => r.Sistem)
            .Select(r => new StatusIntegrasi(r.Arah, r.Sistem, r.Arah == "MASUK" ? "Klien API luaran v1" : null, null, r.Terakhir, r.Berjaya, r.Ralat, r.Jumlah, r.Gagal, r.Purata)));
        return TypedResults.Ok(hasil);
    }

    private static async Task<IResult> UjiCapaian(string sistem, IEnumerable<ISambunganAgensi> sambungan, PencatatIntegrasi integrasi, JejakAudit audit, CancellationToken ct)
    {
        var s = sambungan.FirstOrDefault(x => string.Equals(x.Kod, sistem, StringComparison.OrdinalIgnoreCase));
        if (s is null) return TypedResults.NotFound();
        var jam = Stopwatch.StartNew();
        string? ralat = null;
        try
        {
            await integrasi.PanggilAsync(s.Kod, "UJI_CAPAIAN", null, async t => { await s.UjiCapaianAsync(t); return true; }, ct);
        }
        catch (AgensiTidakTersediaException e)
        {
            ralat = e.Message;
        }
        var hasil = new HasilUjiCapaian(s.Kod, ralat is null, (int)jam.ElapsedMilliseconds, ralat);
        await audit.RekodAsync(TindakanAuditPdp.UjiCapaianIntegrasi, s.Kod, hasil, ct);
        return TypedResults.Ok(hasil);
    }
}
