using System.Text.Json;
using Dapper;
using Npgsql;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.Sistem;

namespace Pmhs.Api.Telematik;

/// <summary>Diterima = valid fixes in the batch; Pendua = those already stored (same vehicle and time), skipped.</summary>
public sealed record HasilKedudukan(int Diterima, int Amaran, int Pendua = 0);

public sealed record HasilPeristiwa(int Diterima, int Amaran, int Diabaikan);

/// <summary>
/// The one ingestion pipeline behind every channel (REST push, REST pull, MQTT): validation and normalisation,
/// storage in the TimescaleDB hypertable, then the trigger engine, all in the caller's transaction.
/// </summary>
public static class PemprosesTelematik
{
    private static readonly HashSet<string> StatusEnjinSah = new(StringComparer.Ordinal) { "ON", "OFF", "IDLE" };

    /// <summary>Rejects records that cannot be right. GUESS: 5 minutes of allowed clock skew into the future.</summary>
    public static IReadOnlyList<string> Sahkan(KedudukanMasuk k, DateTimeOffset kini)
    {
        var ralat = new List<string>();
        if (string.IsNullOrWhiteSpace(k.NoPendaftaran)) ralat.Add("NoPendaftaran wajib diisi.");
        if (string.IsNullOrWhiteSpace(k.SyarikatId)) ralat.Add("SyarikatId wajib diisi.");
        if (k.Latitud is < -90 or > 90) ralat.Add("Latitud mesti antara -90 dan 90.");
        if (k.Longitud is < -180 or > 180) ralat.Add("Longitud mesti antara -180 dan 180.");
        if (k.KelajuanKmj is < 0 or > 300) ralat.Add("KelajuanKmj mesti antara 0 dan 300.");
        if (k.ArahDarjah is < 0 or > 360) ralat.Add("ArahDarjah mesti antara 0 dan 360.");
        if (k.StatusEnjin is not null && !StatusEnjinSah.Contains(k.StatusEnjin)) ralat.Add("StatusEnjin mesti ON, OFF atau IDLE.");
        if (k.Masa > kini.AddMinutes(5)) ralat.Add("Masa tidak boleh lebih 5 minit ke hadapan.");
        if (k.Masa < kini.AddDays(-30)) ralat.Add("Masa lebih lama daripada 30 hari.");
        return ralat;
    }

    /// <summary>Same normalisation as the admin screens: "wxy 1234" becomes "WXY1234", company ids are upper case.</summary>
    public static KedudukanMasuk Normalkan(KedudukanMasuk k) => k with
    {
        NoPendaftaran = RujukanEndpoints.NormalkanNoPendaftaran(k.NoPendaftaran),
        SyarikatId = RujukanEndpoints.NormalkanIdSyarikat(k.SyarikatId),
        StatusEnjin = k.StatusEnjin?.Trim().ToUpperInvariant(),
    };

    /// <summary>The provider code for a Keycloak client, or the client id itself when the client is not registered as a provider.</summary>
    public static async Task<string> SumberAsync(NpgsqlConnection conn, string? klienId, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(klienId)) return "tidak-diketahui";
        return await conn.ExecuteScalarAsync<string?>(new CommandDefinition(
            "SELECT kod FROM telematik.penyedia WHERE klien_id = @klienId", new { klienId }, cancellationToken: ct)) ?? klienId;
    }

    public static async Task<TetapanEnjin> TetapanAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct)
    {
        var p = await ParameterSistem.BacaAsync(conn, ct, tx);
        var d = new TetapanEnjin();
        return new TetapanEnjin(
            p.GetValueOrDefault(KunciParameter.LajuBerterusanSaat, d.LajuBerterusanSaat),
            p.GetValueOrDefault(KunciParameter.TempohSenyapLajuMinit, d.SenyapLajuMinit),
            p.GetValueOrDefault(KunciParameter.BrekKasarMg, d.BrekKasarMg),
            p.GetValueOrDefault(KunciParameter.PecutanKasarMg, d.PecutanKasarMg),
            p.GetValueOrDefault(KunciParameter.BelokanKasarMg, d.BelokanKasarMg),
            p.GetValueOrDefault(KunciParameter.HentamanDisyakiMg, d.HentamanDisyakiMg),
            p.GetValueOrDefault(KunciParameter.SelangMaksKasarSaat, d.SelangMaksKasarSaat),
            p.GetValueOrDefault(KunciParameter.TempohSenyapPeristiwaSaat, d.SenyapPeristiwaSaat),
            p.GetValueOrDefault(KunciParameter.HadMemanduBerterusanMinit, d.HadMemanduMinit),
            p.GetValueOrDefault(KunciParameter.RehatMinimumMinit, d.RehatMinit),
            p.GetValueOrDefault(KunciParameter.LajuBergerakKmj, d.LajuBergerakKmj),
            p.GetValueOrDefault(KunciParameter.LajuKritikalLebihKmj, d.LajuKritikalLebihKmj));
    }

    /// <summary>Stores already validated and normalised fixes and runs the trigger engine on them.</summary>
    public static async Task<HasilKedudukan> ProsesKedudukanAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, string sumber, IReadOnlyList<KedudukanMasuk> kedudukan, CancellationToken ct)
    {
        if (kedudukan.Count == 0) return new HasilKedudukan(0, 0);

        // At-least-once channels (MQTT QoS 1, REST retries, overlapping pulls) can repeat a fix: the unique (vehicle, time)
        // index keeps the first copy, and only new fixes reach the trigger engine so an alert is never raised twice.
        var baharu = (await conn.QueryAsync<(string No, DateTime Masa)>(new CommandDefinition("""
            INSERT INTO telematik.kedudukan
                (masa, no_pendaftaran, syarikat_id, lokasi, kelajuan_kmj, arah_darjah, sumber, status_enjin, odometer_km, pemandu_rujukan)
            SELECT u.masa, u.no, u.syarikat, ST_SetSRID(ST_MakePoint(u.lon, u.lat), 4326)::geography,
                   u.laju, u.arah, @Sumber, u.enjin, u.odo, u.pemandu
            FROM unnest(@Masa::timestamptz[], @No::text[], @Syarikat::text[], @Lat::float8[], @Lon::float8[],
                        @Laju::real[], @Arah::real[], @Enjin::text[], @Odo::real[], @Pemandu::text[])
                 AS u(masa, no, syarikat, lat, lon, laju, arah, enjin, odo, pemandu)
            ON CONFLICT DO NOTHING
            RETURNING no_pendaftaran, masa
            """, new
        {
            Sumber = sumber,
            Masa = kedudukan.Select(k => k.Masa.UtcDateTime).ToArray(),
            No = kedudukan.Select(k => k.NoPendaftaran).ToArray(),
            Syarikat = kedudukan.Select(k => k.SyarikatId).ToArray(),
            Lat = kedudukan.Select(k => k.Latitud).ToArray(),
            Lon = kedudukan.Select(k => k.Longitud).ToArray(),
            Laju = kedudukan.Select(k => k.KelajuanKmj).ToArray(),
            Arah = kedudukan.Select(k => k.ArahDarjah).ToArray(),
            Enjin = kedudukan.Select(k => k.StatusEnjin).ToArray(),
            Odo = kedudukan.Select(k => k.OdometerKm).ToArray(),
            Pemandu = kedudukan.Select(k => k.PemanduRujukan).ToArray(),
        }, tx, cancellationToken: ct))).Select(r => (r.No, Mikro(r.Masa))).ToHashSet();

        var simpan = baharu.Count == kedudukan.Count
            ? kedudukan
            : kedudukan.Where(k => baharu.Remove((k.NoPendaftaran, Mikro(k.Masa.UtcDateTime)))).ToList();
        var pendua = kedudukan.Count - simpan.Count;
        MetrikPmhs.KedudukanDiterima(sumber, simpan.Count, pendua);
        var kini = DateTimeOffset.UtcNow;
        foreach (var k in simpan) MetrikPmhs.KelewatanKedudukan(sumber, (kini - k.Masa).TotalSeconds);

        var amaran = simpan.Count == 0 ? 0 : await JalankanEnjinAsync(conn, tx, simpan, ct);
        MetrikPmhs.AmaranDicipta(amaran);
        return new HasilKedudukan(kedudukan.Count, amaran, pendua);
    }

    // PostgreSQL keeps microseconds; .NET ticks are 100 ns. Compare on what the database stored.
    private static long Mikro(DateTime t) => t.Ticks / 10;

    private sealed record InfoKenderaan(string No, string? ModKod, float Had, int? BdmKg, bool Berbahaya);

    // A class with setters rather than a positional record: Dapper applies the DateTimeOffset type handler and
    // int[] conversion to properties only.
    private sealed class BarisKeadaan
    {
        public string NoPendaftaran { get; set; } = "";
        public DateTimeOffset? Masa { get; set; }
        public float? KelajuanKmj { get; set; }
        public float? ArahDarjah { get; set; }
        public DateTimeOffset? LebihLajuSejak { get; set; }
        public float? LebihLajuMaks { get; set; }
        public bool LebihLajuDiamaran { get; set; }
        public int[] Zon { get; set; } = [];
        public DateTimeOffset? MemanduSejak { get; set; }
        public DateTimeOffset? BerhentiSejak { get; set; }
        public bool KeletihanDiamaran { get; set; }
        public string AmaranTerakhir { get; set; } = "{}";
    }

    private static async Task<int> JalankanEnjinAsync(NpgsqlConnection conn, NpgsqlTransaction tx, IReadOnlyList<KedudukanMasuk> kedudukan, CancellationToken ct)
    {
        var t = await TetapanAsync(conn, tx, ct);
        var p = await ParameterSistem.BacaAsync(conn, ct, tx);
        var nombor = kedudukan.Select(k => k.NoPendaftaran).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

        var info = (await conn.QueryAsync<InfoKenderaan>(new CommandDefinition("""
            SELECT u.no AS No, k.mod_kod AS ModKod, COALESCE(k.had_laju_kmj, m.had_laju_lalai_kmj, @HadTanpaDaftar)::real AS Had,
                   k.bdm_kg AS BdmKg,
                   -- Dangerous goods on board: a delivery in progress, or one planned to leave within the hour / up to
                           -- 12 h ago that the operations round has not marked as started yet (it runs once a minute).
                           -- GUESS: the window; APAD may prefer only deliveries the operator started explicitly.
                   EXISTS (SELECT 1 FROM barangan.penghantaran p
                           WHERE p.no_pendaftaran = u.no AND p.jenis_muatan = 'BERBAHAYA'
                             AND (p.status = 'DALAM_PERJALANAN'
                                  OR (p.status = 'DIRANCANG' AND p.rancang_bertolak BETWEEN now() - interval '12 hours' AND now() + interval '1 hour'))) AS Berbahaya
            FROM unnest(@No::text[]) AS u(no)
            LEFT JOIN teras.kenderaan k ON k.no_pendaftaran = u.no AND k.aktif
            LEFT JOIN teras.mod_kenderaan m ON m.kod = k.mod_kod
            """, new { No = nombor, HadTanpaDaftar = p.GetValueOrDefault(KunciParameter.HadLajuTanpaDaftarKmj, 90) }, tx, cancellationToken: ct)))
            .ToDictionary(i => i.No, StringComparer.Ordinal);

        var semuaZon = (await conn.QueryAsync<ZonInfo>(new CommandDefinition("""
            SELECT id AS Id, nama AS Nama, jenis AS Jenis, had_laju_kmj::int AS HadLajuKmj FROM telematik.zon_geofence WHERE aktif
            """, transaction: tx, cancellationToken: ct))).ToDictionary(z => z.Id);

        // Zones containing each fix, for the vehicle's mode, in one round trip. Since Mod Barangan (V0005) a zone can
        // also be limited to heavy vehicles (BDM), to vehicles carrying dangerous goods, and to local time windows.
        var zonIkutIndeks = new Dictionary<int, List<ZonInfo>>();
        if (semuaZon.Count > 0)
        {
            var padanan = await conn.QueryAsync<(int I, int Zon)>(new CommandDefinition("""
                SELECT f.i, z.id
                FROM unnest(@I::int[], @Lon::float8[], @Lat::float8[], @Mod::text[], @Bdm::int[], @Bahaya::bool[], @Masa::timestamptz[])
                     AS f(i, lon, lat, mod, bdm, bahaya, masa)
                JOIN telematik.zon_geofence z
                  ON z.aktif AND ST_Covers(z.sempadan, ST_SetSRID(ST_MakePoint(f.lon, f.lat), 4326))
                 AND (z.mod_kod IS NULL OR f.mod = ANY (z.mod_kod))
                 AND (z.bdm_minimum_kg IS NULL OR f.bdm >= z.bdm_minimum_kg)
                 AND (NOT z.muatan_berbahaya_sahaja OR f.bahaya)
                 AND telematik.zon_berkuat_kuasa(z.waktu_mula, z.waktu_tamat, z.hari, z.tarikh_mula, z.tarikh_tamat, f.masa)
                """, new
            {
                I = Enumerable.Range(0, kedudukan.Count).ToArray(),
                Lon = kedudukan.Select(k => k.Longitud).ToArray(),
                Lat = kedudukan.Select(k => k.Latitud).ToArray(),
                Mod = kedudukan.Select(k => info.GetValueOrDefault(k.NoPendaftaran)?.ModKod).ToArray(),
                Bdm = kedudukan.Select(k => info.GetValueOrDefault(k.NoPendaftaran)?.BdmKg).ToArray(),
                Bahaya = kedudukan.Select(k => info.GetValueOrDefault(k.NoPendaftaran)?.Berbahaya ?? false).ToArray(),
                Masa = kedudukan.Select(k => k.Masa.UtcDateTime).ToArray(),
            }, tx, cancellationToken: ct));
            foreach (var (i, zon) in padanan)
            {
                if (!zonIkutIndeks.TryGetValue(i, out var l)) zonIkutIndeks[i] = l = [];
                l.Add(semuaZon[zon]);
            }
        }

        // Lock each vehicle's state row in a fixed order so concurrent batches cannot deadlock.
        await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO telematik.keadaan_kenderaan (no_pendaftaran) SELECT n FROM unnest(@No::text[]) AS n ORDER BY n
            ON CONFLICT (no_pendaftaran) DO NOTHING
            """, new { No = nombor }, tx, cancellationToken: ct));
        var keadaan = (await conn.QueryAsync<BarisKeadaan>(new CommandDefinition("""
            SELECT no_pendaftaran AS NoPendaftaran, masa AS Masa, kelajuan_kmj AS KelajuanKmj, arah_darjah AS ArahDarjah,
                   lebih_laju_sejak AS LebihLajuSejak, lebih_laju_maks AS LebihLajuMaks, lebih_laju_diamaran AS LebihLajuDiamaran,
                   zon AS Zon, memandu_sejak AS MemanduSejak, berhenti_sejak AS BerhentiSejak,
                   keletihan_diamaran AS KeletihanDiamaran, amaran_terakhir::text AS AmaranTerakhir
            FROM telematik.keadaan_kenderaan WHERE no_pendaftaran = ANY (@No) ORDER BY no_pendaftaran FOR UPDATE
            """, new { No = nombor }, tx, cancellationToken: ct)))
            .ToDictionary(b => b.NoPendaftaran, Dari, StringComparer.Ordinal);

        var syarikat = new Dictionary<string, string>(StringComparer.Ordinal);
        var baharu = new List<(string No, AmaranBaharu A)>();
        foreach (var (k, i) in kedudukan.Select((k, i) => (k, i)).OrderBy(x => x.k.Masa))
        {
            var s = keadaan[k.NoPendaftaran];
            syarikat[k.NoPendaftaran] = k.SyarikatId;
            var zon = zonIkutIndeks.TryGetValue(i, out var z) ? (IReadOnlyList<ZonInfo>)z : [];
            foreach (var a in EnjinPencetus.Nilai(s, k, info[k.NoPendaftaran].Had, zon, semuaZon, t))
            {
                baharu.Add((k.NoPendaftaran, a));
            }
        }

        foreach (var s in keadaan.Values)
        {
            await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE telematik.keadaan_kenderaan SET
                    masa = @Masa, kelajuan_kmj = @KelajuanKmj, arah_darjah = @ArahDarjah,
                    lebih_laju_sejak = @LebihLajuSejak, lebih_laju_maks = @LebihLajuMaks, lebih_laju_diamaran = @LebihLajuDiamaran,
                    zon = @Zon, memandu_sejak = @MemanduSejak, berhenti_sejak = @BerhentiSejak,
                    keletihan_diamaran = @KeletihanDiamaran, amaran_terakhir = @AmaranTerakhir::jsonb
                WHERE no_pendaftaran = @NoPendaftaran
                """, new
            {
                s.NoPendaftaran,
                Masa = s.Masa?.UtcDateTime,
                s.KelajuanKmj,
                s.ArahDarjah,
                LebihLajuSejak = s.LebihLajuSejak?.UtcDateTime,
                s.LebihLajuMaks,
                s.LebihLajuDiamaran,
                s.Zon,
                MemanduSejak = s.MemanduSejak?.UtcDateTime,
                BerhentiSejak = s.BerhentiSejak?.UtcDateTime,
                s.KeletihanDiamaran,
                AmaranTerakhir = JsonSerializer.Serialize(Pangkas(s.AmaranTerakhir, s.Masa)),
            }, tx, cancellationToken: ct));
        }

        foreach (var (no, a) in baharu)
        {
            long? rakaman = null;
            if (a.BukaRakaman)
            {
                rakaman = await BukaRakamanAsync(conn, tx, no, syarikat[no], a.Masa, "PMHS", null, null, a.Latitud, a.Longitud,
                    a.Mesej, "enjin-pmhs", ct);
            }
            await SimpanAmaranAsync(conn, tx, no, syarikat[no], a, "PMHS", null, rakaman, ct);
        }
        return baharu.Count;
    }

    private static KeadaanKenderaan Dari(BarisKeadaan b) => new()
    {
        NoPendaftaran = b.NoPendaftaran,
        Masa = b.Masa,
        KelajuanKmj = b.KelajuanKmj,
        ArahDarjah = b.ArahDarjah,
        LebihLajuSejak = b.LebihLajuSejak,
        LebihLajuMaks = b.LebihLajuMaks,
        LebihLajuDiamaran = b.LebihLajuDiamaran,
        Zon = b.Zon,
        MemanduSejak = b.MemanduSejak,
        BerhentiSejak = b.BerhentiSejak,
        KeletihanDiamaran = b.KeletihanDiamaran,
        AmaranTerakhir = JsonSerializer.Deserialize<Dictionary<string, DateTimeOffset>>(b.AmaranTerakhir) ?? [],
    };

    /// <summary>Quiet-period timestamps older than a day can never matter again; dropping them keeps the row small.</summary>
    private static Dictionary<string, DateTimeOffset> Pangkas(Dictionary<string, DateTimeOffset> d, DateTimeOffset? kini) =>
        kini is null ? d : d.Where(x => kini.Value - x.Value < TimeSpan.FromDays(1)).ToDictionary(StringComparer.Ordinal);

    /// <summary>Inserts an alert. Returns its id, or null when a provider re-sent an event it already sent.</summary>
    public static async Task<long?> SimpanAmaranAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string no, string syarikat,
        AmaranBaharu a, string sumber, string? rujukan, long? rakaman, CancellationToken ct) =>
        await conn.ExecuteScalarAsync<long?>(new CommandDefinition("""
            INSERT INTO telematik.amaran
                (masa, no_pendaftaran, syarikat_id, jenis, tahap, mesej, lokasi, nilai, had, sumber, rujukan_sumber, butiran, rakaman_id)
            VALUES (@Masa, @No, @Syarikat, @Jenis, @Tahap, @Mesej, ST_SetSRID(ST_MakePoint(@Lon, @Lat), 4326)::geography,
                    @Nilai, @Had, @Sumber, @Rujukan, @Butiran::jsonb, @Rakaman)
            ON CONFLICT (sumber, rujukan_sumber) WHERE rujukan_sumber IS NOT NULL DO NOTHING
            RETURNING id
            """, new
        {
            Masa = a.Masa.UtcDateTime,
            No = no,
            Syarikat = syarikat,
            a.Jenis,
            a.Tahap,
            a.Mesej,
            Lon = a.Longitud,
            Lat = a.Latitud,
            a.Nilai,
            a.Had,
            Sumber = sumber,
            Rujukan = rujukan,
            Butiran = a.Butiran is null ? null : JsonSerializer.Serialize(a.Butiran, JsonSerializerOptions.Web),
            Rakaman = rakaman,
        }, tx, cancellationToken: ct));

    /// <summary>Opens (or finds, for a provider event already seen) a crash recording.</summary>
    public static async Task<long> BukaRakamanAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string no, string syarikat,
        DateTimeOffset masa, string punca, string? penyedia, string? rujukan, double? lat, double? lon, string? catatan,
        string oleh, CancellationToken ct)
    {
        var id = await conn.ExecuteScalarAsync<long?>(new CommandDefinition("""
            INSERT INTO telematik.rakaman_hentaman
                (no_pendaftaran, syarikat_id, masa_hentaman, punca, penyedia_kod, rujukan_penyedia, lokasi, catatan, dicipta_oleh)
            VALUES (@No, @Syarikat, @Masa, @Punca, @Penyedia, @Rujukan,
                    CASE WHEN @Lat::float8 IS NULL THEN NULL ELSE ST_SetSRID(ST_MakePoint(@Lon, @Lat), 4326)::geography END,
                    @Catatan, @Oleh)
            ON CONFLICT (penyedia_kod, rujukan_penyedia) DO NOTHING
            RETURNING id
            """, new { No = no, Syarikat = syarikat, Masa = masa.UtcDateTime, Punca = punca, Penyedia = penyedia, Rujukan = rujukan, Lat = lat, Lon = lon, Catatan = catatan, Oleh = oleh },
            tx, cancellationToken: ct));
        return id ?? await conn.ExecuteScalarAsync<long>(new CommandDefinition(
            "SELECT id FROM telematik.rakaman_hentaman WHERE penyedia_kod = @Penyedia AND rujukan_penyedia = @Rujukan",
            new { Penyedia = penyedia, Rujukan = rujukan }, tx, cancellationToken: ct));
    }

    // ------------------------------------------------------------------ provider events

    public static IReadOnlyList<string> Sahkan(PeristiwaMasuk p, DateTimeOffset kini)
    {
        var ralat = new List<string>();
        if (string.IsNullOrWhiteSpace(p.RujukanPeristiwa) || p.RujukanPeristiwa.Length > 128) ralat.Add("RujukanPeristiwa wajib diisi (maksimum 128 aksara).");
        if (string.IsNullOrWhiteSpace(p.NoPendaftaran)) ralat.Add("NoPendaftaran wajib diisi.");
        if (string.IsNullOrWhiteSpace(p.SyarikatId)) ralat.Add("SyarikatId wajib diisi.");
        if (!PetaPeristiwa.ContainsKey(p.Jenis ?? "")) ralat.Add($"Jenis tidak dikenali: {p.Jenis}.");
        if (p.Latitud is < -90 or > 90) ralat.Add("Latitud mesti antara -90 dan 90.");
        if (p.Longitud is < -180 or > 180) ralat.Add("Longitud mesti antara -180 dan 180.");
        if (p.Masa > kini.AddMinutes(5)) ralat.Add("Masa tidak boleh lebih 5 minit ke hadapan.");
        return ralat;
    }

    /// <summary>Provider event code -> PMHS alert (null = stored nowhere, e.g. ignition on/off). Severities are GUESSES.</summary>
    internal static readonly IReadOnlyDictionary<string, (string Jenis, string Tahap, string Nama)?> PetaPeristiwa =
        new Dictionary<string, (string, string, string)?>(StringComparer.Ordinal)
        {
            ["OVERSPEED"] = (JenisAmaran.LajuBerlebihan, "TINGGI", "Laju berlebihan (peranti)"),
            ["HARSH_ACCEL"] = (JenisAmaran.PecutanKasar, "SEDERHANA", "Pecutan kasar (peranti)"),
            ["HARSH_BRAKE"] = (JenisAmaran.BrekKasar, "SEDERHANA", "Brek kasar (peranti)"),
            ["HARSH_TURN"] = (JenisAmaran.BelokanKasar, "SEDERHANA", "Belokan kasar (peranti)"),
            ["SOS"] = (JenisAmaran.Sos, "KRITIKAL", "Butang kecemasan SOS ditekan"),
            ["COLLISION"] = (JenisAmaran.Hentaman, "KRITIKAL", "Hentaman dikesan oleh peranti"),
            ["DEVICE_TAMPER"] = (JenisAmaran.GangguanPeranti, "SEDERHANA", "Peranti diusik"),
            ["POWER_CUT"] = (JenisAmaran.GangguanPeranti, "SEDERHANA", "Bekalan kuasa peranti terputus"),
            ["GPS_LOST"] = (JenisAmaran.GangguanPeranti, "RENDAH", "Isyarat GPS hilang"),
            ["IGNITION_ON"] = null,
            ["IGNITION_OFF"] = null,
        };

    public static async Task<HasilPeristiwa> ProsesPeristiwaAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, string sumber, IReadOnlyList<PeristiwaMasuk> peristiwa, CancellationToken ct)
    {
        int amaran = 0, diabaikan = 0;
        foreach (var p in peristiwa)
        {
            if (PetaPeristiwa[p.Jenis] is not { } peta)
            {
                diabaikan++;
                continue;
            }
            var no = RujukanEndpoints.NormalkanNoPendaftaran(p.NoPendaftaran);
            var syarikat = RujukanEndpoints.NormalkanIdSyarikat(p.SyarikatId);

            long? rakaman = null;
            if (p.Jenis == "COLLISION" || (p.Jenis == "SOS" && p.AdaRakaman))
            {
                rakaman = await BukaRakamanAsync(conn, tx, no, syarikat, p.Masa, "PENYEDIA", sumber, p.RujukanPeristiwa,
                    p.Latitud, p.Longitud, peta.Nama, sumber, ct);
            }

            var mesej = peta.Nama + (p.KelajuanKmj is { } v ? $": {Math.Round(v)} km/j" : "")
                + (p.HadLajuKmj is { } h ? $" (had {Math.Round(h)} km/j)" : "")
                + (p.DayaG is { } g ? $", {g:0.00} g" : "");
            var a = new AmaranBaharu(p.Masa, peta.Jenis, peta.Tahap, mesej, p.Latitud, p.Longitud,
                p.Jenis == "OVERSPEED" ? p.KelajuanKmj : p.DayaG, p.Jenis == "OVERSPEED" ? p.HadLajuKmj : null,
                new { jenisPenyedia = p.Jenis, p.TempohSaat, p.AdaRakaman });
            if (await SimpanAmaranAsync(conn, tx, no, syarikat, a, sumber, p.RujukanPeristiwa, rakaman, ct) is not null) amaran++;
        }
        return new HasilPeristiwa(peristiwa.Count, amaran, diabaikan);
    }

    // ------------------------------------------------------------------ device recordings

    public static IReadOnlyList<string> Sahkan(RakamanMasuk r)
    {
        var ralat = new List<string>();
        if (string.IsNullOrWhiteSpace(r.RujukanPeristiwa)) ralat.Add("RujukanPeristiwa wajib diisi.");
        if (string.IsNullOrWhiteSpace(r.NoPendaftaran)) ralat.Add("NoPendaftaran wajib diisi.");
        if (string.IsNullOrWhiteSpace(r.SyarikatId)) ralat.Add("SyarikatId wajib diisi.");
        if (r.Sampel is null || r.Sampel.Length is 0 or > 7200) ralat.Add("Hantar antara 1 dan 7200 sampel.");
        else if (r.Sampel.Any(s => s.Latitud is < -90 or > 90 || s.Longitud is < -180 or > 180)) ralat.Add("Koordinat sampel tidak sah.");
        return ralat;
    }

    /// <summary>Stores device samples for a recording, creating the recording if the event was not seen first.</summary>
    public static async Task<(long Id, int Sampel)> SimpanRakamanAsync(
        NpgsqlConnection conn, NpgsqlTransaction tx, string sumber, RakamanMasuk r, CancellationToken ct)
    {
        var akhir = r.Sampel.MinBy(s => Math.Abs((s.Masa - r.MasaHentaman).Ticks));
        var id = await BukaRakamanAsync(conn, tx, RujukanEndpoints.NormalkanNoPendaftaran(r.NoPendaftaran),
            RujukanEndpoints.NormalkanIdSyarikat(r.SyarikatId), r.MasaHentaman, "PENYEDIA", sumber, r.RujukanPeristiwa,
            akhir?.Latitud, akhir?.Longitud, "Rakaman peranti", sumber, ct);
        var bil = await SimpanSampelAsync(conn, tx, id, r.Sampel, ct);
        return (id, bil);
    }

    public static async Task<int> SimpanSampelAsync(NpgsqlConnection conn, NpgsqlTransaction tx, long id, IReadOnlyList<SampelMasuk> sampel, CancellationToken ct)
    {
        var bil = await conn.ExecuteAsync(new CommandDefinition("""
            INSERT INTO telematik.sampel_rakaman (rakaman_id, masa, latitud, longitud, kelajuan_kmj, arah_darjah, pecutan_x, pecutan_y, pecutan_z, brek)
            SELECT @Id, u.* FROM unnest(@Masa::timestamptz[], @Lat::float8[], @Lon::float8[], @Laju::real[], @Arah::real[],
                                        @X::real[], @Y::real[], @Z::real[], @Brek::boolean[]) AS u
            ON CONFLICT (rakaman_id, masa) DO NOTHING
            """, new
        {
            Id = id,
            Masa = sampel.Select(s => s.Masa.UtcDateTime).ToArray(),
            Lat = sampel.Select(s => s.Latitud).ToArray(),
            Lon = sampel.Select(s => s.Longitud).ToArray(),
            Laju = sampel.Select(s => s.KelajuanKmj).ToArray(),
            Arah = sampel.Select(s => s.ArahDarjah).ToArray(),
            X = sampel.Select(s => s.PecutanX).ToArray(),
            Y = sampel.Select(s => s.PecutanY).ToArray(),
            Z = sampel.Select(s => s.PecutanZ).ToArray(),
            Brek = sampel.Select(s => s.Brek).ToArray(),
        }, tx, cancellationToken: ct));
        await conn.ExecuteAsync(new CommandDefinition(
            "UPDATE telematik.rakaman_hentaman SET sampel_diterima_pada = now() WHERE id = @id", new { id }, tx, cancellationToken: ct));
        return bil;
    }
}
