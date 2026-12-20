using Dapper;
using Npgsql;
using Pmhs.Api.Barangan;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.Telematik;

namespace Pmhs.Api.Bas;

public sealed record HasilPusingan(int PerjalananDijana, int PerjalananDinilai, int PenghantaranDinilai, int Amaran);

/// <summary>
/// The periodic side of Mod Bas and Mod Barangan. Each round: generate tomorrow's and today's trips from the BOP,
/// evaluate open bus trips and deliveries against the vehicles' fixes, and flag vehicles on the road with an expired
/// PUSPAKOM inspection or permit. Every trip and delivery is evaluated in its own transaction under a row lock
/// (SKIP LOCKED), so several API instances can run rounds at the same time without double alerts.
/// </summary>
public sealed class PenilaiOperasi(NpgsqlDataSource db, ILogger<PenilaiOperasi> log)
{
    /// <summary>Malaysia is UTC+8 all year (no daylight saving), so a fixed offset avoids depending on tzdata in the image.</summary>
    public static readonly TimeSpan OffsetMalaysia = TimeSpan.FromHours(8);

    public static DateTimeOffset Tempatan(DateTimeOffset masa) => masa.ToOffset(OffsetMalaysia);

    public static DateOnly TarikhTempatan(DateTimeOffset masa) => DateOnly.FromDateTime(Tempatan(masa).DateTime);

    public async Task<HasilPusingan> JalankanAsync(DateTimeOffset kini, CancellationToken ct)
    {
        var hari = TarikhTempatan(kini);
        var dijana = await JanaPerjalananAsync(hari, ct) + await JanaPerjalananAsync(hari.AddDays(1), ct);
        var (dinilai, amaranBas) = await NilaiPerjalananAsync(kini, ct);
        var (penghantaran, amaranBrg) = await NilaiPenghantaranAsync(kini, ct);
        var amaranDok = await SemakDokumenAsync(kini, ct);
        return new HasilPusingan(dijana, dinilai, penghantaran, amaranBas + amaranBrg + amaranDok);
    }

    // ------------------------------------------------------------------ trip generation from the BOP

    /// <summary>Creates the trips of one service day. Existing trips are left alone, so it is safe to call repeatedly.
    /// On a public holiday (Pentadbiran > Cuti umum) each BOP trip follows its own holiday rule (bas.jadual.cuti).</summary>
    public async Task<int> JanaPerjalananAsync(DateOnly tarikh, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        return await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
            WITH j AS (
                SELECT j.id, j.laluan_id, l.syarikat_id, j.no_pendaftaran_lalai,
                       ((@Tarikh::date + j.masa_bertolak) AT TIME ZONE 'Asia/Kuala_Lumpur') AS bertolak,
                       (SELECT max(minit_dari_mula) FROM bas.laluan_hentian h WHERE h.laluan_id = l.id) AS minit,
                       (SELECT count(*) FROM bas.laluan_hentian h WHERE h.laluan_id = l.id) AS bil
                FROM bas.jadual j
                JOIN bas.laluan l ON l.id = j.laluan_id
                WHERE j.aktif AND l.aktif
                  AND @Tarikh::date >= j.sah_dari AND (j.sah_hingga IS NULL OR @Tarikh::date <= j.sah_hingga)
                  AND CASE WHEN NOT EXISTS (SELECT 1 FROM tadbir.cuti_umum c WHERE c.tarikh = @Tarikh::date AND c.aktif)
                                THEN extract(isodow FROM @Tarikh::date)::smallint = ANY (j.hari)
                           WHEN j.cuti = 'TIDAK' THEN false
                           WHEN j.cuti = 'IKUT_AHAD' THEN 7::smallint = ANY (j.hari)
                           ELSE extract(isodow FROM @Tarikh::date)::smallint = ANY (j.hari) END
            ), baru AS (
                INSERT INTO bas.perjalanan (jadual_id, laluan_id, syarikat_id, tarikh, rancang_bertolak, rancang_tiba,
                                            no_pendaftaran, hentian_jumlah, jarak_rancang_km)
                SELECT j.id, j.laluan_id, j.syarikat_id, @Tarikh::date, j.bertolak, j.bertolak + make_interval(mins => j.minit),
                       j.no_pendaftaran_lalai, j.bil, bas.jarak_laluan_km(j.laluan_id)
                FROM j WHERE j.bil >= 2
                ON CONFLICT (jadual_id, tarikh) DO NOTHING
                RETURNING id, laluan_id, rancang_bertolak
            ), h AS (
                INSERT INTO bas.perjalanan_hentian (perjalanan_id, urutan, hentian_id, rancang)
                SELECT b.id, lh.urutan, lh.hentian_id, b.rancang_bertolak + make_interval(mins => lh.minit_dari_mula)
                FROM baru b JOIN bas.laluan_hentian lh ON lh.laluan_id = b.laluan_id
                RETURNING 1
            )
            SELECT count(*)::int FROM baru
            """, new { Tarikh = tarikh }, cancellationToken: ct));
    }

    // ------------------------------------------------------------------ bus trips

    private sealed class BarisPerjalanan
    {
        public long Id { get; init; }
        public int LaluanId { get; init; }
        public string SyarikatId { get; init; } = "";
        public DateTimeOffset RancangBertolak { get; init; }
        public DateTimeOffset RancangTiba { get; init; }
        public string? NoPendaftaran { get; init; }
        public Guid? PemanduId { get; init; }
        public bool LewatDiamaran { get; init; }
        public bool SisihanDiamaran { get; init; }
        public string Status { get; init; } = "";
    }

    private sealed class BarisHentian
    {
        public int Urutan { get; init; }
        public int HentianId { get; init; }
        public string Nama { get; init; } = "";
        public double Latitud { get; init; }
        public double Longitud { get; init; }
        public int RadiusM { get; init; }
        public DateTimeOffset Rancang { get; init; }
    }

    private sealed class BarisTitik
    {
        public DateTimeOffset Masa { get; init; }
        public double Latitud { get; init; }
        public double Longitud { get; init; }
        public float? KelajuanKmj { get; init; }
    }

    public static async Task<TetapanBas> TetapanBasAsync(NpgsqlConnection conn, CancellationToken ct, NpgsqlTransaction? tx = null)
    {
        var p = await ParameterSistem.BacaAsync(conn, ct, tx);
        var d = new TetapanBas();
        return new TetapanBas(
            p.GetValueOrDefault(KunciParameterBas.TepatMasaAwalMinit, d.TepatMasaAwalMinit),
            p.GetValueOrDefault(KunciParameterBas.TepatMasaLewatMinit, d.TepatMasaLewatMinit),
            p.GetValueOrDefault(KunciParameterBas.TidakDijalankanMinit, d.TidakDijalankanMinit),
            p.GetValueOrDefault(KunciParameterBas.TamatSelepasMinit, d.TamatSelepasMinit),
            p.GetValueOrDefault(KunciParameterBas.PeratusHentianPatuh, d.PeratusHentianPatuh),
            p.GetValueOrDefault(KunciParameterBas.SisihanLaluanM, d.SisihanLaluanM),
            p.GetValueOrDefault(KunciParameterBas.SisihanLaluanMinit, d.SisihanLaluanMinit));
    }

    internal static async Task<List<Titik>> TitikAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string no, DateTimeOffset dari, DateTimeOffset hingga, CancellationToken ct) =>
        (await conn.QueryAsync<BarisTitik>(new CommandDefinition("""
            SELECT masa AS Masa, ST_Y(lokasi::geometry) AS Latitud, ST_X(lokasi::geometry) AS Longitud, kelajuan_kmj AS KelajuanKmj
            FROM telematik.kedudukan
            WHERE no_pendaftaran = @no AND masa >= @dari AND masa <= @hingga
            ORDER BY masa
            LIMIT 50000
            """, new { no, dari = dari.UtcDateTime, hingga = hingga.UtcDateTime }, tx, cancellationToken: ct)))
        .Select(b => new Titik(b.Masa, b.Latitud, b.Longitud, b.KelajuanKmj)).ToList();

    internal static async Task<List<(double Lat, double Lon)>> GarisLaluanAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, int laluanId, CancellationToken ct)
    {
        var bentuk = (await conn.QueryAsync<(double Lat, double Lon)>(new CommandDefinition("""
            SELECT ST_Y(d.geom), ST_X(d.geom) FROM bas.laluan l, ST_DumpPoints(l.bentuk) d WHERE l.id = @laluanId ORDER BY d.path
            """, new { laluanId }, tx, cancellationToken: ct))).ToList();
        if (bentuk.Count >= 2) return bentuk;
        return (await conn.QueryAsync<(double Lat, double Lon)>(new CommandDefinition("""
            SELECT ST_Y(h.lokasi::geometry), ST_X(h.lokasi::geometry)
            FROM bas.laluan_hentian lh JOIN bas.hentian h ON h.id = lh.hentian_id
            WHERE lh.laluan_id = @laluanId ORDER BY lh.urutan
            """, new { laluanId }, tx, cancellationToken: ct))).ToList();
    }

    private async Task<(int Dinilai, int Amaran)> NilaiPerjalananAsync(DateTimeOffset kini, CancellationToken ct)
    {
        List<long> ids;
        await using (var c = await db.OpenConnectionAsync(ct))
        {
            ids = (await c.QueryAsync<long>(new CommandDefinition("""
                SELECT id FROM bas.perjalanan
                WHERE status IN ('DIJADUALKAN', 'BERJALAN') AND rancang_bertolak <= @Had
                ORDER BY rancang_bertolak LIMIT 5000
                """, new { Had = (kini + PenilaiPerjalanan.TetingkapAwal).UtcDateTime }, cancellationToken: ct))).ToList();
        }

        int dinilai = 0, amaran = 0;
        foreach (var id in ids)
        {
            try
            {
                amaran += await NilaiSatuPerjalananAsync(id, kini, ct);
                dinilai++;
            }
            catch (NpgsqlException e)
            {
                log.LogWarning(e, "Penilaian perjalanan {Id} gagal", id);
            }
        }
        return (dinilai, amaran);
    }

    /// <summary>Evaluates one trip. Returns the number of alerts raised.</summary>
    public async Task<int> NilaiSatuPerjalananAsync(long id, DateTimeOffset kini, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var p = await conn.QuerySingleOrDefaultAsync<BarisPerjalanan>(new CommandDefinition("""
            SELECT id AS Id, laluan_id AS LaluanId, syarikat_id AS SyarikatId, rancang_bertolak AS RancangBertolak, rancang_tiba AS RancangTiba,
                   no_pendaftaran AS NoPendaftaran, pemandu_id AS PemanduId, lewat_diamaran AS LewatDiamaran,
                   sisihan_diamaran AS SisihanDiamaran, status AS Status
            FROM bas.perjalanan WHERE id = @id AND status IN ('DIJADUALKAN', 'BERJALAN')
            FOR UPDATE SKIP LOCKED
            """, new { id }, tx, cancellationToken: ct));
        if (p is null) return 0;

        var t = await TetapanBasAsync(conn, ct, tx);
        var hentian = (await conn.QueryAsync<BarisHentian>(new CommandDefinition("""
            SELECT ph.urutan AS Urutan, ph.hentian_id AS HentianId, h.nama AS Nama, ST_Y(h.lokasi::geometry) AS Latitud,
                   ST_X(h.lokasi::geometry) AS Longitud, h.radius_m::int AS RadiusM, ph.rancang AS Rancang
            FROM bas.perjalanan_hentian ph JOIN bas.hentian h ON h.id = ph.hentian_id
            WHERE ph.perjalanan_id = @id ORDER BY ph.urutan
            """, new { id }, tx, cancellationToken: ct)))
            .Select(h => new HentianRancang(h.Urutan, h.HentianId, h.Nama, h.Latitud, h.Longitud, h.RadiusM, h.Rancang)).ToList();

        var hingga = new[] { kini, p.RancangTiba + TimeSpan.FromMinutes(t.TamatSelepasMinit) }.Min();
        var titik = p.NoPendaftaran is null ? [] : await TitikAsync(conn, tx, p.NoPendaftaran, p.RancangBertolak - PenilaiPerjalanan.TetingkapAwal, hingga, ct);
        var garis = await GarisLaluanAsync(conn, tx, p.LaluanId, ct);

        var h = PenilaiPerjalanan.Nilai(new PerjalananSemasa(p.RancangBertolak, p.RancangTiba, p.NoPendaftaran is not null, p.LewatDiamaran, p.SisihanDiamaran),
            hentian, titik, garis, kini, t);

        // The driver is whoever is assigned to the bus when it leaves (SF-PDP penugasan), unless the operator named one.
        Guid? pemandu = p.PemanduId;
        if (pemandu is null && p.NoPendaftaran is not null && h.SebenarBertolak is { } bt)
        {
            pemandu = await conn.ExecuteScalarAsync<Guid?>(new CommandDefinition("""
                SELECT pemandu_id FROM pemandu.penugasan
                WHERE no_pendaftaran = @no AND mula <= @bt AND (tamat IS NULL OR tamat > @bt)
                ORDER BY mula DESC LIMIT 1
                """, new { no = p.NoPendaftaran, bt = bt.UtcDateTime }, tx, cancellationToken: ct));
        }

        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE bas.perjalanan SET status = @Status, sebenar_bertolak = @Bertolak, sebenar_tiba = @Tiba, lewat_bertolak_saat = @Lewat,
                   hentian_dilawati = @Dilawati, jarak_sebenar_km = @Jarak, tepat_masa = @Tepat, patuh = @Patuh,
                   lewat_diamaran = @LewatDiamaran, sisihan_diamaran = @SisihanDiamaran, pemandu_id = @Pemandu,
                   sebab_batal = CASE WHEN @Status = 'TIDAK_DIJALANKAN' THEN @Sebab ELSE sebab_batal END,
                   dinilai_pada = @Kini, dikemas_kini_pada = now()
            WHERE id = @Id
            """, new
        {
            Id = id,
            h.Status,
            Bertolak = h.SebenarBertolak?.UtcDateTime,
            Tiba = h.SebenarTiba?.UtcDateTime,
            Lewat = h.LewatBertolakSaat,
            Dilawati = h.HentianDilawati,
            Jarak = h.JarakSebenarKm,
            Tepat = h.TepatMasa,
            Patuh = h.Patuh,
            h.LewatDiamaran,
            h.SisihanDiamaran,
            Pemandu = pemandu,
            Sebab = h.SebabTutup,
            Kini = kini.UtcDateTime,
        }, tx, cancellationToken: ct));

        for (var i = 0; i < hentian.Count; i++)
        {
            var sebenar = h.TibaHentian[i];
            await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE bas.perjalanan_hentian SET sebenar = @Sebenar, beza_saat = @Beza WHERE perjalanan_id = @Id AND urutan = @Urutan
                """, new
            {
                Id = id,
                hentian[i].Urutan,
                Sebenar = sebenar?.UtcDateTime,
                Beza = sebenar is { } s ? (int?)Math.Round((s - hentian[i].Rancang).TotalSeconds) : null,
            }, tx, cancellationToken: ct));
        }

        foreach (var a in h.Amaran)
        {
            var no = p.NoPendaftaran ?? "-";
            var lat = a.Latitud ?? (titik.Count > 0 ? titik[^1].Latitud : hentian.FirstOrDefault()?.Latitud ?? 0);
            var lon = a.Longitud ?? (titik.Count > 0 ? titik[^1].Longitud : hentian.FirstOrDefault()?.Longitud ?? 0);
            await PemprosesTelematik.SimpanAmaranAsync(conn, tx, no, p.SyarikatId,
                new AmaranBaharu(a.Masa, a.Jenis, a.Tahap, a.Mesej, lat, lon, null, null, new { perjalananId = id, butiran = a.Butiran }),
                "PMHS", $"bas:{id}:{a.Jenis}", null, ct);
        }
        await tx.CommitAsync(ct);
        return h.Amaran.Count;
    }

    // ------------------------------------------------------------------ deliveries

    private sealed class BarisPenghantaran
    {
        public long Id { get; init; }
        public string SyarikatId { get; init; } = "";
        public string NoPendaftaran { get; init; } = "";
        public string Status { get; init; } = "";
        public double? AsalLat { get; init; }
        public double? AsalLon { get; init; }
        public double DestinasiLat { get; init; }
        public double DestinasiLon { get; init; }
        public DateTimeOffset? RancangBertolak { get; init; }
        public DateTimeOffset? EtaRancang { get; init; }
        public DateTimeOffset? SebenarBertolak { get; init; }
        public DateTimeOffset DiciptaPada { get; init; }
        public bool LewatDiamaran { get; init; }
        public bool LebihMuatan { get; init; }
        public int BeratMuatanKg { get; init; }
        public string JenisMuatan { get; init; } = "";
        public Guid? PemanduId { get; init; }
        public string NoRujukan { get; init; } = "";
    }

    public static async Task<TetapanBarangan> TetapanBaranganAsync(NpgsqlConnection conn, CancellationToken ct, NpgsqlTransaction? tx = null)
    {
        var p = await ParameterSistem.BacaAsync(conn, ct, tx);
        var d = new TetapanBarangan();
        return new TetapanBarangan(
            p.GetValueOrDefault(KunciParameterBas.RadiusTibaM, d.RadiusTibaM),
            p.GetValueOrDefault(KunciParameterBas.LajuPurataKmj, d.LajuPurataKmj),
            p.GetValueOrDefault(KunciParameterBas.FaktorJalanPeratus, d.FaktorJalanPeratus),
            p.GetValueOrDefault(KunciParameterBas.LewatTibaMinit, d.LewatTibaMinit));
    }

    private async Task<(int Dinilai, int Amaran)> NilaiPenghantaranAsync(DateTimeOffset kini, CancellationToken ct)
    {
        List<long> ids;
        await using (var c = await db.OpenConnectionAsync(ct))
        {
            ids = (await c.QueryAsync<long>(new CommandDefinition("""
                SELECT id FROM barangan.penghantaran
                WHERE status IN ('DIRANCANG', 'DALAM_PERJALANAN') AND (rancang_bertolak IS NULL OR rancang_bertolak <= @Had)
                ORDER BY id LIMIT 5000
                """, new { Had = (kini + TimeSpan.FromHours(2)).UtcDateTime }, cancellationToken: ct))).ToList();
        }
        int dinilai = 0, amaran = 0;
        foreach (var id in ids)
        {
            try
            {
                amaran += await NilaiSatuPenghantaranAsync(id, kini, ct);
                dinilai++;
            }
            catch (NpgsqlException e)
            {
                log.LogWarning(e, "Penilaian penghantaran {Id} gagal", id);
            }
        }
        return (dinilai, amaran);
    }

    public async Task<int> NilaiSatuPenghantaranAsync(long id, DateTimeOffset kini, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var p = await conn.QuerySingleOrDefaultAsync<BarisPenghantaran>(new CommandDefinition("""
            SELECT id AS Id, syarikat_id AS SyarikatId, no_pendaftaran AS NoPendaftaran, status AS Status,
                   ST_Y(asal_lokasi::geometry) AS AsalLat, ST_X(asal_lokasi::geometry) AS AsalLon,
                   ST_Y(destinasi_lokasi::geometry) AS DestinasiLat, ST_X(destinasi_lokasi::geometry) AS DestinasiLon,
                   rancang_bertolak AS RancangBertolak, eta_rancang AS EtaRancang, sebenar_bertolak AS SebenarBertolak,
                   dicipta_pada AS DiciptaPada, lewat_diamaran AS LewatDiamaran, lebih_muatan AS LebihMuatan,
                   berat_muatan_kg AS BeratMuatanKg, jenis_muatan AS JenisMuatan, pemandu_id AS PemanduId, no_rujukan AS NoRujukan
            FROM barangan.penghantaran WHERE id = @id AND status IN ('DIRANCANG', 'DALAM_PERJALANAN')
            FOR UPDATE SKIP LOCKED
            """, new { id }, tx, cancellationToken: ct));
        if (p is null) return 0;

        var t = await TetapanBaranganAsync(conn, ct, tx);
        // Fixes since the delivery could have started; at most two days back.
        var dari = p.SebenarBertolak ?? (p.RancangBertolak is { } r ? r - TimeSpan.FromHours(2) : p.DiciptaPada);
        if (dari < kini - TimeSpan.FromDays(2)) dari = kini - TimeSpan.FromDays(2);
        var titik = await TitikAsync(conn, tx, p.NoPendaftaran, dari, kini, ct);
        var h = PenilaiPenghantaran.Nilai(new PenghantaranSemasa(p.Status, p.AsalLat, p.AsalLon, p.DestinasiLat, p.DestinasiLon,
            p.RancangBertolak, p.EtaRancang, p.LewatDiamaran), titik, kini, t);

        if (h.Status == PenilaiPenghantaran.DalamPerjalanan && p.Status == PenilaiPenghantaran.Dirancang)
        {
            // Another delivery already running on this vehicle: wait until it arrives (unique index would refuse it).
            var sibuk = await conn.ExecuteScalarAsync<bool>(new CommandDefinition("""
                SELECT EXISTS (SELECT 1 FROM barangan.penghantaran WHERE no_pendaftaran = @no AND status = 'DALAM_PERJALANAN' AND id <> @id)
                """, new { no = p.NoPendaftaran, id }, tx, cancellationToken: ct));
            if (sibuk) return 0;
        }

        Guid? pemandu = p.PemanduId;
        if (pemandu is null && h.Bertolak is { } bt)
        {
            pemandu = await conn.ExecuteScalarAsync<Guid?>(new CommandDefinition("""
                SELECT pemandu_id FROM pemandu.penugasan
                WHERE no_pendaftaran = @no AND mula <= @bt AND (tamat IS NULL OR tamat > @bt) ORDER BY mula DESC LIMIT 1
                """, new { no = p.NoPendaftaran, bt = bt.UtcDateTime }, tx, cancellationToken: ct));
        }

        await conn.ExecuteAsync(new CommandDefinition("""
            UPDATE barangan.penghantaran SET status = @Status,
                   sebenar_bertolak = COALESCE(sebenar_bertolak, @Bertolak), sebenar_tiba = COALESCE(sebenar_tiba, @Tiba),
                   eta_semasa = @Eta, jarak_baki_km = @Baki, eta_dikira_pada = @Kini, lewat_diamaran = @LewatDiamaran,
                   pemandu_id = @Pemandu, dikemas_kini_pada = now()
            WHERE id = @Id
            """, new
        {
            Id = id,
            h.Status,
            Bertolak = h.Bertolak?.UtcDateTime,
            Tiba = h.Tiba?.UtcDateTime,
            Eta = h.EtaSemasa?.UtcDateTime,
            Baki = h.JarakBakiKm,
            Kini = kini.UtcDateTime,
            h.LewatDiamaran,
            Pemandu = pemandu,
        }, tx, cancellationToken: ct));

        var amaran = new List<AmaranBaharu>();
        var akhir = titik.Count > 0 ? titik[^1] : null;
        if (h.Bertolak is { } mula && p.LebihMuatan)
        {
            var x = titik.First(x => x.Masa >= mula);
            amaran.Add(new AmaranBaharu(mula, JenisAmaranBas.LebihMuatan, "TINGGI",
                $"Bertolak dengan muatan melebihi BDM ({p.BeratMuatanKg:N0} kg diisytiharkan, {p.NoRujukan})", x.Latitud, x.Longitud,
                p.BeratMuatanKg, null, new { penghantaranId = id }));
        }
        if (h.LewatTiba && akhir is not null)
        {
            amaran.Add(new AmaranBaharu(kini, JenisAmaranBas.LewatTiba, "RENDAH",
                $"Dijangka lewat tiba: ETA {Tempatan(h.EtaSemasa!.Value):HH:mm} ({p.NoRujukan})",
                akhir.Latitud, akhir.Longitud, (float?)h.JarakBakiKm, null, new { penghantaranId = id, etaRancang = p.EtaRancang, etaSemasa = h.EtaSemasa }));
        }
        foreach (var a in amaran)
        {
            await PemprosesTelematik.SimpanAmaranAsync(conn, tx, p.NoPendaftaran, p.SyarikatId, a, "PMHS", $"brg:{id}:{a.Jenis}", null, ct);
        }
        await tx.CommitAsync(ct);
        return amaran.Count;
    }

    // ------------------------------------------------------------------ documents

    /// <summary>
    /// One alert per vehicle, kind and day when a vehicle with an expired PUSPAKOM inspection, a failed inspection or an
    /// expired permit moves in the last hour. GUESS: alert only once the vehicle is actually on the road.
    /// </summary>
    public async Task<int> SemakDokumenAsync(DateTimeOffset kini, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var tarikh = TarikhTempatan(kini);
        var calon = (await conn.QueryAsync<(string No, string Syarikat, string Jenis, string Mesej, double Lat, double Lon, DateTime Masa)>(new CommandDefinition("""
            WITH k AS (
                SELECT k.no_pendaftaran, k.syarikat_id, k.puspakom_luput, k.puspakom_keputusan, k.permit_luput, k.no_permit,
                       -- Tourism vehicles (SF-PEL) whose operator's TOBTAB licence MOTAC reports as expired, suspended or unknown.
                       CASE WHEN k.kategori_permit IN (SELECT kod FROM teras.kategori_permit WHERE kumpulan = 'PELANCONGAN') AND (t.status IN ('TAMAT', 'DIGANTUNG', 'TIADA_REKOD')
                                 OR (t.status = 'SAH' AND t.tarikh_luput < @Tarikh))
                            THEN CASE WHEN t.status = 'SAH' THEN 'TAMAT' ELSE t.status END END AS tobtab_tidak_sah,
                       t.no_lesen AS no_tobtab,
                       -- E-hailing vehicles (SF-EH) moving without an eVP, or with one that is expired, suspended or revoked.
                       ((k.kategori_permit IN (SELECT kod FROM teras.kategori_permit WHERE kumpulan = 'EHAILING') OR k.mod_kod = 'E_HAILING')
                        AND (e.no_pendaftaran IS NULL OR e.status <> 'SAH' OR e.tarikh_luput < @Tarikh)) AS evp_tidak_sah,
                       e.no_evp, e.status AS status_evp
                FROM teras.kenderaan k
                LEFT JOIN pelancongan.lesen_tobtab t ON t.syarikat_id = k.syarikat_id
                LEFT JOIN ehailing.evp e ON e.no_pendaftaran = k.no_pendaftaran
                WHERE k.aktif AND ((k.puspakom_luput < @Tarikh OR k.puspakom_keputusan = 'GAGAL') OR k.permit_luput < @Tarikh
                      OR (k.kategori_permit IN (SELECT kod FROM teras.kategori_permit WHERE kumpulan = 'PELANCONGAN') AND (t.status IN ('TAMAT', 'DIGANTUNG', 'TIADA_REKOD') OR (t.status = 'SAH' AND t.tarikh_luput < @Tarikh)))
                      OR ((k.kategori_permit IN (SELECT kod FROM teras.kategori_permit WHERE kumpulan = 'EHAILING') OR k.mod_kod = 'E_HAILING')
                          AND (e.no_pendaftaran IS NULL OR e.status <> 'SAH' OR e.tarikh_luput < @Tarikh)))
            ), gerak AS (
                SELECT DISTINCT ON (d.no_pendaftaran) d.no_pendaftaran, d.masa, ST_Y(d.lokasi::geometry) AS lat, ST_X(d.lokasi::geometry) AS lon
                FROM telematik.kedudukan d JOIN k ON k.no_pendaftaran = d.no_pendaftaran
                WHERE d.masa > @Dari AND d.masa <= @Kini AND d.kelajuan_kmj >= 5
                ORDER BY d.no_pendaftaran, d.masa DESC
            )
            SELECT k.no_pendaftaran, k.syarikat_id, 'PUSPAKOM_TAMAT',
                   CASE WHEN k.puspakom_keputusan = 'GAGAL' THEN 'Kenderaan gagal pemeriksaan PUSPAKOM tetapi masih beroperasi'
                        ELSE 'Pemeriksaan PUSPAKOM tamat ' || to_char(k.puspakom_luput, 'DD/MM/YYYY') || ' tetapi kenderaan masih beroperasi' END,
                   g.lat, g.lon, g.masa
            FROM k JOIN gerak g USING (no_pendaftaran)
            WHERE k.puspakom_luput < @Tarikh OR k.puspakom_keputusan = 'GAGAL'
            UNION ALL
            SELECT k.no_pendaftaran, k.syarikat_id, 'PERMIT_TAMAT',
                   'Permit ' || COALESCE(k.no_permit, '') || ' tamat ' || to_char(k.permit_luput, 'DD/MM/YYYY') || ' tetapi kenderaan masih beroperasi',
                   g.lat, g.lon, g.masa
            FROM k JOIN gerak g USING (no_pendaftaran)
            WHERE k.permit_luput < @Tarikh
            UNION ALL
            SELECT k.no_pendaftaran, k.syarikat_id, 'TOBTAB_TIDAK_SAH',
                   'Lesen TOBTAB ' || COALESCE(k.no_tobtab, '') || ' ' ||
                   CASE k.tobtab_tidak_sah WHEN 'DIGANTUNG' THEN 'digantung' WHEN 'TIADA_REKOD' THEN 'tiada dalam rekod MOTAC' ELSE 'tamat tempoh' END ||
                   ' tetapi kenderaan pelancongan masih beroperasi',
                   g.lat, g.lon, g.masa
            FROM k JOIN gerak g USING (no_pendaftaran)
            WHERE k.tobtab_tidak_sah IS NOT NULL
            UNION ALL
            SELECT k.no_pendaftaran, k.syarikat_id, 'EVP_TIDAK_SAH',
                   CASE WHEN k.no_evp IS NULL THEN 'Kenderaan e-hailing beroperasi tanpa eVP dalam rekod'
                        WHEN k.status_evp = 'DIGANTUNG' THEN 'eVP ' || k.no_evp || ' digantung tetapi kenderaan e-hailing masih beroperasi'
                        WHEN k.status_evp = 'DIBATALKAN' THEN 'eVP ' || k.no_evp || ' dibatalkan tetapi kenderaan e-hailing masih beroperasi'
                        ELSE 'eVP ' || k.no_evp || ' tamat tempoh tetapi kenderaan e-hailing masih beroperasi' END,
                   g.lat, g.lon, g.masa
            FROM k JOIN gerak g USING (no_pendaftaran)
            WHERE k.evp_tidak_sah
            """, new { Tarikh = tarikh, Dari = (kini - TimeSpan.FromHours(1)).UtcDateTime, Kini = kini.UtcDateTime }, tx, cancellationToken: ct))).ToList();

        var tahapEvp = Teksi.KunciParameterTek.Tahap(
            (await ParameterSistem.BacaAsync(conn, ct, tx)).GetValueOrDefault(Teksi.KunciParameterTek.TahapEvp), "TINGGI");
        var n = 0;
        foreach (var c in calon)
        {
            var baru = await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO barangan.amaran_dokumen (no_pendaftaran, jenis, tarikh) VALUES (@No, @Jenis, @Tarikh) ON CONFLICT DO NOTHING
                """, new { c.No, c.Jenis, Tarikh = tarikh }, tx, cancellationToken: ct));
            if (baru == 0) continue;
            await PemprosesTelematik.SimpanAmaranAsync(conn, tx, c.No, c.Syarikat,
                new AmaranBaharu(new DateTimeOffset(DateTime.SpecifyKind(c.Masa, DateTimeKind.Utc)), c.Jenis, c.Jenis == Teksi.JenisAmaranTeksi.EvpTidakSah ? tahapEvp : "TINGGI", c.Mesej, c.Lat, c.Lon, null, null, null),
                "PMHS", null, null, ct);
            n++;
        }
        await tx.CommitAsync(ct);
        return n;
    }
}

/// <summary>Runs <see cref="PenilaiOperasi"/> every ModBas:SelangSaat seconds (off with ModBas:Aktif=false, as in tests).</summary>
public sealed class PerkhidmatanOperasi(PenilaiOperasi penilai, IConfiguration config, TimeProvider masa, Sistem.PencatatKerja kerja, ILogger<PerkhidmatanOperasi> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("ModBas:Aktif", true)) return;
        using var pemasa = new PeriodicTimer(TimeSpan.FromSeconds(Math.Max(5, config.GetValue("ModBas:SelangSaat", 60))));
        do
        {
            await kerja.JalankanAsync("OPERASI_BAS_BARANGAN", async ct =>
            {
                var h = await penilai.JalankanAsync(masa.GetUtcNow(), ct);
                if (h.PerjalananDijana + h.Amaran > 0)
                {
                    log.LogInformation("Pusingan operasi: {Dijana} perjalanan dijana, {Dinilai} dinilai, {Brg} penghantaran, {Amaran} amaran",
                        h.PerjalananDijana, h.PerjalananDinilai, h.PenghantaranDinilai, h.Amaran);
                }
            }, stoppingToken);
        }
        while (await pemasa.WaitForNextTickAsync(stoppingToken));
    }
}

public static class KunciParameterBas
{
    public const string TepatMasaAwalMinit = "bas.tepat_masa_awal_minit";
    public const string TepatMasaLewatMinit = "bas.tepat_masa_lewat_minit";
    public const string TidakDijalankanMinit = "bas.tidak_dijalankan_minit";
    public const string TamatSelepasMinit = "bas.tamat_selepas_minit";
    public const string PeratusHentianPatuh = "bas.peratus_hentian_patuh";
    public const string SisihanLaluanM = "bas.sisihan_laluan_m";
    public const string SisihanLaluanMinit = "bas.sisihan_laluan_minit";
    public const string RadiusTibaM = "brg.radius_tiba_m";
    public const string LajuPurataKmj = "brg.laju_purata_kmj";
    public const string FaktorJalanPeratus = "brg.faktor_jalan_peratus";
    public const string LewatTibaMinit = "brg.lewat_tiba_minit";
    public const string HariAmaranTamat = "dokumen.hari_amaran_tamat";
    public const string HentianImportPerluKelulusan = "bas.hentian_import_perlu_kelulusan";
}
