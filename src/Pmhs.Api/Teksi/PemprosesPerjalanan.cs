using Dapper;
using Npgsql;
using Pmhs.Api.Bas;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.Telematik;

namespace Pmhs.Api.Teksi;

/// <summary>A route point from an e-hailing platform (Journey Planner fields: time, lat/lon, altitude).</summary>
public sealed record TitikLaluan(DateTimeOffset Masa, double Latitud, double Longitud, double? AltitudM = null);

/// <summary>One hire, from a taxi meter (TEK) or an e-hailing platform (EH), already normalised.</summary>
public sealed record PerjalananMasuk(
    string Rujukan,
    string NoPendaftaran,
    DateTimeOffset Mula,
    DateTimeOffset Tamat,
    double LatMula,
    double LonMula,
    double LatTamat,
    double LonTamat,
    decimal JarakKm,
    int? TambangSen,
    int? MasaMenungguSaat = null,
    string? KaedahBayaran = null,
    string? NoKpPemandu = null,
    int? BilanganPenumpang = null,
    IReadOnlyList<TitikLaluan>? Laluan = null);

public sealed record RalatItem(int Indeks, string? Rujukan, IReadOnlyList<string> Ralat);

public sealed record HasilTerima(int Diterima, int Diabaikan, int Ditolak, int Amaran, IReadOnlyList<RalatItem> Ralat);

public static class JenisAmaranTeksi
{
    public const string TambangBerlebihan = "TAMBANG_BERLEBIHAN";
    public const string JarakTidakSepadan = "JARAK_TIDAK_SEPADAN";
    public const string PemanduTidakSah = "PEMANDU_TIDAK_SAH";
    public const string EvpTidakSah = "EVP_TIDAK_SAH";
}

public static class KunciParameterTek
{
    public const string ToleransiTambangPeratus = "tek.toleransi_tambang_peratus";
    public const string ToleransiJarakPeratus = "tek.toleransi_jarak_peratus";
    public const string ToleransiJarakMinimumM = "tek.toleransi_jarak_minimum_m";
    public const string SurcajMalamMulaJam = "tek.surcaj_malam_mula_jam";
    public const string SurcajMalamTamatJam = "tek.surcaj_malam_tamat_jam";
    public const string HariAmaranEvp = "eh.hari_amaran_evp";
    public const string BundarTambangSen = "tek.bundar_tambang_sen";
    public const string TahapTambang = "tek.tahap_tambang_berlebihan";
    public const string TahapJarak = "tek.tahap_jarak_tidak_sepadan";
    public const string TahapPemandu = "tek.tahap_pemandu_tidak_sah";
    public const string TahapEvp = "eh.tahap_evp_tidak_sah";
    public const string PemanduWajibEh = "eh.pemandu_wajib_dikenali";
    public const string HariMaksLewat = "tek.hari_maks_lewat";
    public const string JamMaksPerjalanan = "tek.jam_maks_perjalanan";
    public const string HariMaksLaporan = "tek.hari_maks_laporan";
    public const string KunciTarifLalu = "tek.kunci_tarif_lalu";
    public const string HariMaksEksportLaluan = "eh.hari_maks_eksport_laluan";
    public const string MaksSemakanAgensi = "eh.maks_semakan_agensi";
    public const string KenderaanKongsi = "eh.kenderaan_syarikat_lain";

    /// <summary>Alert level parameters store 1..4 (choice list); 0 or unknown falls back to the default.</summary>
    public static string Tahap(int nilai, string lalai) => nilai switch { 1 => "RENDAH", 2 => "SEDERHANA", 3 => "TINGGI", 4 => "KRITIKAL", _ => lalai };
}

/// <summary>
/// Stores hires for both Mod Teksi (meter data through the telematics provider) and Mod E-Hailing (platform data), and
/// runs the per-trip exceptional triggers: fare above tariff (TEK), reported distance vs GPS track, driver without a
/// valid PSV licence and e-hailing vehicle without a valid eVP. Driver PSV status comes from the driver database
/// (SF-PDP). These alerts are separate flags: they do not enter the driver score (decided 2026-12-19 for AADK/PSV).
/// </summary>
public static class PemprosesPerjalanan
{
    public const int MaksItem = 500;
    public const int MaksTitikLaluan = 5000;
    private static readonly HashSet<string> KaedahSah = new(StringComparer.Ordinal) { "TUNAI", "KAD", "EWALLET", "KUPON", "LAIN" };

    public static PerjalananMasuk Normalkan(PerjalananMasuk p) => p with
    {
        Rujukan = (p.Rujukan ?? "").Trim(),
        NoPendaftaran = RujukanEndpoints.NormalkanNoPendaftaran(p.NoPendaftaran),
        KaedahBayaran = RujukanEndpoints.Kosong(p.KaedahBayaran)?.ToUpperInvariant(),
        NoKpPemandu = Pemandu.RepositoriPemandu.NormalkanKp(p.NoKpPemandu),
        Laluan = p.Laluan?.OrderBy(t => t.Masa).ToList(),
    };

    /// <summary>
    /// What intake validation needs from the settings: active payment methods (code list kaedah_bayaran, default list
    /// if it is empty) and the tek.* limits.
    /// </summary>
    public static async Task<(IReadOnlySet<string> Kaedah, TetapanSemakan Tetapan)> SemakanMasukAsync(NpgsqlDataSource db, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var kod = (await conn.QueryAsync<string>(new CommandDefinition(
            "SELECT kod FROM tadbir.senarai_kod WHERE kategori = 'kaedah_bayaran' AND aktif", cancellationToken: ct))).ToHashSet(StringComparer.Ordinal);
        return (kod.Count > 0 ? kod : KaedahSah, await TetapanAsync(conn, null, ct));
    }

    public static IReadOnlyList<string> Sahkan(PerjalananMasuk p, DateTimeOffset kini, IReadOnlySet<string>? kaedahSah = null, TetapanSemakan? tetapan = null)
    {
        var ts = tetapan ?? new TetapanSemakan();
        var r = new List<string>();
        if (p.Rujukan.Length is < 1 or > 100) r.Add("Rujukan wajib (1 hingga 100 aksara).");
        if (p.NoPendaftaran.Length is < 2 or > 15) r.Add("NoPendaftaran tidak sah.");
        if (p.Tamat < p.Mula) r.Add("Tamat mesti selepas Mula.");
        if (p.Tamat - p.Mula > TimeSpan.FromHours(ts.JamMaksPerjalanan)) r.Add($"Perjalanan tidak boleh melebihi {ts.JamMaksPerjalanan} jam.");
        if (p.Tamat > kini.AddMinutes(5)) r.Add("Tamat tidak boleh lebih 5 minit ke hadapan.");
        if (p.Mula < kini.AddDays(-ts.HariMaksLewat)) r.Add($"Mula lebih lama daripada {ts.HariMaksLewat} hari.");
        if (p.LatMula is < -90 or > 90 || p.LatTamat is < -90 or > 90) r.Add("Latitud mesti antara -90 dan 90.");
        if (p.LonMula is < -180 or > 180 || p.LonTamat is < -180 or > 180) r.Add("Longitud mesti antara -180 dan 180.");
        if (p.JarakKm is < 0 or > 2000) r.Add("JarakKm mesti antara 0 dan 2000.");
        if (p.TambangSen is < 0 or > 10_000_000) r.Add("TambangSen tidak sah.");
        if (p.MasaMenungguSaat is < 0 or > 86_400) r.Add("MasaMenungguSaat mesti antara 0 dan 86400.");
        if (p.BilanganPenumpang is < 1 or > 20) r.Add("BilanganPenumpang mesti antara 1 dan 20.");
        var kaedah = kaedahSah ?? KaedahSah;
        if (p.KaedahBayaran is { } k && !kaedah.Contains(k)) r.Add($"KaedahBayaran mesti salah satu: {string.Join(", ", kaedah.Order())}.");
        if (p.Laluan is { Count: > MaksTitikLaluan }) r.Add($"Laluan maksimum {MaksTitikLaluan} titik.");
        if (p.Laluan is { } l && l.Any(t => t.Latitud is < -90 or > 90 || t.Longitud is < -180 or > 180 || t.AltitudM is < -500 or > 9000))
            r.Add("Titik laluan mengandungi koordinat atau altitud yang tidak sah.");
        return r;
    }

    public static async Task<TetapanSemakan> TetapanAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, CancellationToken ct)
    {
        var p = await ParameterSistem.BacaAsync(conn, ct, tx);
        var d = new TetapanSemakan();
        return new TetapanSemakan(
            p.GetValueOrDefault(KunciParameterTek.ToleransiTambangPeratus, d.ToleransiTambangPeratus),
            p.GetValueOrDefault(KunciParameterTek.ToleransiJarakPeratus, d.ToleransiJarakPeratus),
            p.GetValueOrDefault(KunciParameterTek.ToleransiJarakMinimumM, d.ToleransiJarakMinimumM),
            p.GetValueOrDefault(KunciParameterTek.SurcajMalamMulaJam, d.MalamMulaJam),
            p.GetValueOrDefault(KunciParameterTek.SurcajMalamTamatJam, d.MalamTamatJam),
            Math.Max(1, p.GetValueOrDefault(KunciParameterTek.BundarTambangSen, d.BundarSen)),
            KunciParameterTek.Tahap(p.GetValueOrDefault(KunciParameterTek.TahapTambang), d.TahapTambang),
            KunciParameterTek.Tahap(p.GetValueOrDefault(KunciParameterTek.TahapJarak), d.TahapJarak),
            KunciParameterTek.Tahap(p.GetValueOrDefault(KunciParameterTek.TahapPemandu), d.TahapPemandu),
            KunciParameterTek.Tahap(p.GetValueOrDefault(KunciParameterTek.TahapEvp), d.TahapEvp),
            p.GetValueOrDefault(KunciParameterTek.PemanduWajibEh, 1) == 1,
            p.GetValueOrDefault(KunciParameterTek.HariMaksLewat, d.HariMaksLewat),
            p.GetValueOrDefault(KunciParameterTek.JamMaksPerjalanan, d.JamMaksPerjalanan));
    }

    private sealed record InfoKenderaan(string Syarikat, string? Kategori, string ModKod);

    /// <summary>
    /// Stores valid, normalised trips in the caller's transaction (one savepoint per trip). A re-sent trip (same source and
    /// reference) is ignored. <paramref name="semakKenderaan"/> returns an error when the vehicle may not be reported
    /// by this source (wrong mode, or not registered with this platform).
    /// </summary>
    public static async Task<HasilTerima> SimpanAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string modul, string sumber,
        IReadOnlyList<(int Indeks, PerjalananMasuk P)> senarai, Func<string, string, string?, string?> semakKenderaan, DateTimeOffset kini, CancellationToken ct)
    {
        var t = await TetapanAsync(conn, tx, ct);
        var nombor = senarai.Select(x => x.P.NoPendaftaran).Distinct(StringComparer.Ordinal).ToArray();
        var kenderaan = (await conn.QueryAsync<(string No, string Syarikat, string? Kategori, string ModKod)>(new CommandDefinition("""
            SELECT no_pendaftaran, syarikat_id, kategori_permit, mod_kod FROM teras.kenderaan WHERE no_pendaftaran = ANY (@nombor) AND aktif
            """, new { nombor }, tx, cancellationToken: ct))).ToDictionary(k => k.No, k => new InfoKenderaan(k.Syarikat, k.Kategori, k.ModKod), StringComparer.Ordinal);

        int diterima = 0, diabaikan = 0, amaran = 0;
        var ralat = new List<RalatItem>();
        foreach (var (i, p) in senarai)
        {
            if (!kenderaan.TryGetValue(p.NoPendaftaran, out var k))
            {
                ralat.Add(new RalatItem(i, p.Rujukan, ["Kenderaan tidak berdaftar atau tidak aktif dalam PMHS."]));
                continue;
            }
            if (semakKenderaan(p.NoPendaftaran, k.ModKod, k.Kategori) is { } salah)
            {
                ralat.Add(new RalatItem(i, p.Rujukan, [salah]));
                continue;
            }
            await tx.SaveAsync("perjalanan", ct);
            try
            {
                var (baru, a) = await SimpanSatuAsync(conn, tx, modul, sumber, p, k, t, ct);
                await tx.ReleaseAsync("perjalanan", ct);
                if (baru) diterima++; else diabaikan++;
                amaran += a;
            }
            catch (PostgresException e)
            {
                await tx.RollbackAsync("perjalanan", ct);
                ralat.Add(new RalatItem(i, p.Rujukan, [$"Tidak dapat disimpan: {e.MessageText}"]));
            }
        }
        return new HasilTerima(diterima, diabaikan, ralat.Count, amaran, ralat);
    }

    private static async Task<(bool Baru, int Amaran)> SimpanSatuAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string modul, string sumber,
        PerjalananMasuk p, InfoKenderaan k, TetapanSemakan t, CancellationToken ct)
    {
        if (await conn.ExecuteScalarAsync<bool>(new CommandDefinition(
                "SELECT EXISTS (SELECT 1 FROM teksi.perjalanan WHERE sumber = @sumber AND rujukan_sumber = @Rujukan)",
                new { sumber, p.Rujukan }, tx, cancellationToken: ct)))
            return (false, 0);

        var tarikh = PenilaiOperasi.TarikhTempatan(p.Mula);

        // Driver: the IC the meter / platform sent, else the driver assigned to the vehicle when the hire started.
        var pemandu = p.NoKpPemandu is { } kp
            ? await conn.ExecuteScalarAsync<Guid?>(new CommandDefinition("SELECT id FROM pemandu.pemandu WHERE no_kp_indeks = pemandu.kp_indeks(@kp)", new { kp }, tx, cancellationToken: ct))
            : await conn.ExecuteScalarAsync<Guid?>(new CommandDefinition("""
                SELECT pemandu_id FROM pemandu.penugasan
                WHERE no_pendaftaran = @No AND mula <= @Mula AND (tamat IS NULL OR tamat > @Mula) ORDER BY mula DESC LIMIT 1
                """, new { No = p.NoPendaftaran, Mula = p.Mula.UtcDateTime }, tx, cancellationToken: ct));

        var kawasan = await conn.QuerySingleAsync<(string? NegeriMula, string? DaerahMula, string? NegeriTamat, string? DaerahTamat)>(new CommandDefinition("""
            SELECT a.negeri_kod, a.daerah_kod, b.negeri_kod, b.daerah_kod
            FROM teras.kawasan_bagi(@LonMula, @LatMula) a, teras.kawasan_bagi(@LonTamat, @LatTamat) b
            """, new { p.LonMula, p.LatMula, p.LonTamat, p.LatTamat }, tx, cancellationToken: ct));

        // GPS distance: the platform's route when it sent one, else the hub's own fixes for the vehicle during the hire.
        decimal? jarakGps = null;
        if (p.Laluan is not { Count: >= 2 })
        {
            var (km, n) = await conn.QuerySingleAsync<(double? Km, long N)>(new CommandDefinition("""
                SELECT sum(ST_Distance(lokasi, sebelum)) / 1000.0, count(*)
                FROM (SELECT lokasi, lag(lokasi) OVER (ORDER BY masa) AS sebelum FROM telematik.kedudukan
                      WHERE no_pendaftaran = @No AND masa BETWEEN @Mula AND @Tamat) x
                """, new { No = p.NoPendaftaran, Mula = p.Mula.UtcDateTime, Tamat = p.Tamat.UtcDateTime }, tx, cancellationToken: ct));
            if (n >= 2) jarakGps = Math.Round((decimal)(km ?? 0), 2);
        }

        int? jangkaan = null;
        int? tarifId = null;
        if (modul == "TEK" && k.Kategori is { } kat)
        {
            // The tariff version in force on the trip date (Malaysia), so later rate changes do not re-price old trips.
            var tarif = (await conn.QuerySingleOrDefaultAsync<BarisTarif>(new CommandDefinition("""
                SELECT tambang_permulaan_sen AS TambangPermulaanSen, km_termasuk AS KmTermasuk, sen_per_km AS SenPerKm,
                       sen_per_minit_menunggu AS SenPerMinitMenunggu, surcaj_malam_peratus::int AS SurcajMalamPeratus, id AS Id
                FROM teksi.tarif_pada(@kat, @negeri, @tarikh)
                """, new { kat, negeri = kawasan.NegeriMula, tarikh }, tx, cancellationToken: ct)))?.Tarif;
            tarifId = tarif?.Id;
            if (tarif is not null) jangkaan = KalkulatorTambang.Kira(tarif, p.JarakKm, p.MasaMenungguSaat ?? 0, p.Mula, t.MalamMulaJam, t.MalamTamatJam, t.BundarSen);
        }

        // PSV: a known driver needs a valid PSV on the trip date. An e-hailing trip must also name a driver PMHS knows.
        var psvSah = pemandu is { } pid && await conn.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS (SELECT 1 FROM pemandu.lesen WHERE pemandu_id = @pid AND jenis = 'PSV' AND status = 'SAH'
                           AND (tarikh_luput IS NULL OR tarikh_luput >= @tarikh))
            """, new { pid, tarikh }, tx, cancellationToken: ct));
        var pemanduTidakSah = (pemandu is not null && !psvSah) || (modul == "EH" && pemandu is null && t.PemanduWajibEh);
        var evpTidakSah = modul == "EH" && !await conn.ExecuteScalarAsync<bool>(new CommandDefinition("""
            SELECT EXISTS (SELECT 1 FROM ehailing.evp WHERE no_pendaftaran = @No AND status = 'SAH' AND tarikh_luput >= @tarikh)
            """, new { No = p.NoPendaftaran, tarikh }, tx, cancellationToken: ct));

        var laluan = p.Laluan is { Count: >= 2 } l ? l : null;
        var row = await conn.QuerySingleAsync<(long Id, decimal? JarakGps)>(new CommandDefinition("""
            WITH titik AS (
                SELECT ST_SetSRID(ST_MakePoint(u.lon, u.lat, COALESCE(u.alt, 0), extract(epoch FROM u.masa)), 4326) AS g, u.masa
                FROM unnest(@TMasa::timestamptz[], @TLat::float8[], @TLon::float8[], @TAlt::float8[]) AS u(masa, lat, lon, alt)
            ), garis AS (
                SELECT CASE WHEN count(*) >= 2 THEN ST_MakeLine(g ORDER BY masa) END AS laluan FROM titik
            )
            INSERT INTO teksi.perjalanan (modul, sumber, rujukan_sumber, no_pendaftaran, syarikat_id, kategori_permit, pemandu_id, mula, tamat,
                lokasi_mula, lokasi_tamat, laluan, jarak_dilapor_km, jarak_gps_km, masa_menunggu_saat, tambang_sen, tambang_jangkaan_sen, tarif_id,
                kaedah_bayaran, bilangan_penumpang, negeri_mula, daerah_mula, negeri_tamat, daerah_tamat, pemandu_tidak_sah, evp_tidak_sah)
            SELECT @Modul, @Sumber, @Rujukan, @No, @Syarikat, @Kategori, @Pemandu, @Mula, @Tamat,
                   ST_SetSRID(ST_MakePoint(@LonMula, @LatMula), 4326)::geography, ST_SetSRID(ST_MakePoint(@LonTamat, @LatTamat), 4326)::geography,
                   garis.laluan, @Jarak,
                   COALESCE(round((ST_Length(ST_Force2D(garis.laluan)::geography) / 1000.0)::numeric, 2), @JarakGps),
                   @Menunggu, @Tambang, @Jangkaan, @TarifId, @Kaedah, @Penumpang, @NegeriMula, @DaerahMula, @NegeriTamat, @DaerahTamat, @PemanduTidakSah, @EvpTidakSah
            FROM garis
            RETURNING id, jarak_gps_km
            """, new
        {
            Modul = modul,
            Sumber = sumber,
            p.Rujukan,
            No = p.NoPendaftaran,
            k.Syarikat,
            k.Kategori,
            Pemandu = pemandu,
            Mula = p.Mula.UtcDateTime,
            Tamat = p.Tamat.UtcDateTime,
            p.LonMula,
            p.LatMula,
            p.LonTamat,
            p.LatTamat,
            Jarak = p.JarakKm,
            JarakGps = jarakGps,
            Menunggu = p.MasaMenungguSaat,
            Tambang = p.TambangSen,
            Jangkaan = jangkaan,
            TarifId = tarifId,
            Kaedah = p.KaedahBayaran,
            Penumpang = p.BilanganPenumpang,
            kawasan.NegeriMula,
            kawasan.DaerahMula,
            kawasan.NegeriTamat,
            kawasan.DaerahTamat,
            PemanduTidakSah = pemanduTidakSah,
            EvpTidakSah = evpTidakSah,
            TMasa = laluan?.Select(x => x.Masa.UtcDateTime).ToArray() ?? [],
            TLat = laluan?.Select(x => x.Latitud).ToArray() ?? [],
            TLon = laluan?.Select(x => x.Longitud).ToArray() ?? [],
            TAlt = laluan?.Select(x => x.AltitudM).ToArray() ?? [],
        }, tx, cancellationToken: ct));

        var tambangLebih = SemakanPerjalanan.TambangBerlebihan(p.TambangSen, jangkaan, t.ToleransiTambangPeratus);
        var jarakSalah = SemakanPerjalanan.JarakTidakSepadan(p.JarakKm, row.JarakGps, t);
        if (tambangLebih || jarakSalah)
        {
            await conn.ExecuteAsync(new CommandDefinition("""
                UPDATE teksi.perjalanan SET tambang_berlebihan = @tambangLebih, jarak_tidak_sepadan = @jarakSalah WHERE id = @Id
                """, new { tambangLebih, jarakSalah, row.Id }, tx, cancellationToken: ct));
        }

        var amaran = 0;
        var nama = modul == "EH" ? "e-hailing" : "teksi";
        if (tambangLebih)
        {
            amaran += await AmaranAsync(conn, tx, p, k.Syarikat, row.Id, JenisAmaranTeksi.TambangBerlebihan, t.TahapTambang,
                $"Tambang RM{p.TambangSen / 100m:0.00} melebihi tarif RM{jangkaan / 100m:0.00} bagi {p.JarakKm:0.0} km ({p.Rujukan})",
                p.TambangSen, jangkaan, harian: false, ct);
        }
        if (jarakSalah)
        {
            amaran += await AmaranAsync(conn, tx, p, k.Syarikat, row.Id, JenisAmaranTeksi.JarakTidakSepadan, t.TahapJarak,
                $"Jarak dilaporkan {p.JarakKm:0.0} km tetapi jejak GPS {row.JarakGps:0.0} km ({nama}, {p.Rujukan})",
                (float)p.JarakKm, (float?)row.JarakGps, harian: false, ct);
        }
        if (pemanduTidakSah)
        {
            amaran += await AmaranAsync(conn, tx, p, k.Syarikat, row.Id, JenisAmaranTeksi.PemanduTidakSah, t.TahapPemandu,
                pemandu is null ? $"Perjalanan {nama} oleh pemandu yang tiada dalam Pangkalan Data Pemandu ({p.Rujukan})"
                                : $"Perjalanan {nama} oleh pemandu tanpa lesen PSV yang sah ({p.Rujukan})",
                null, null, harian: true, ct);
        }
        if (evpTidakSah)
        {
            amaran += await AmaranAsync(conn, tx, p, k.Syarikat, row.Id, JenisAmaranTeksi.EvpTidakSah, t.TahapEvp,
                $"Perjalanan e-hailing tanpa eVP yang sah ({p.Rujukan})", null, null, harian: true, ct);
        }
        return (true, amaran);
    }

    /// <summary>
    /// Fare and distance alerts are per trip. PSV / eVP alerts are once per vehicle per day (shared with the daily
    /// document check), so a driver doing 20 hires without a permit raises one alert, not 20.
    /// </summary>
    private static async Task<int> AmaranAsync(NpgsqlConnection conn, NpgsqlTransaction tx, PerjalananMasuk p, string syarikat, long id,
        string jenis, string tahap, string mesej, float? nilai, float? had, bool harian, CancellationToken ct)
    {
        if (harian && await conn.ExecuteAsync(new CommandDefinition("""
                INSERT INTO barangan.amaran_dokumen (no_pendaftaran, jenis, tarikh) VALUES (@No, @jenis, @tarikh) ON CONFLICT DO NOTHING
                """, new { No = p.NoPendaftaran, jenis, tarikh = PenilaiOperasi.TarikhTempatan(p.Mula) }, tx, cancellationToken: ct)) == 0)
            return 0;
        var (lat, lon) = harian ? (p.LatMula, p.LonMula) : (p.LatTamat, p.LonTamat);
        var masa = harian ? p.Mula : p.Tamat;
        var a = new AmaranBaharu(masa, jenis, tahap, mesej, lat, lon, nilai, had, new { perjalananId = id, rujukan = p.Rujukan });
        return await PemprosesTelematik.SimpanAmaranAsync(conn, tx, p.NoPendaftaran, syarikat, a, "PMHS", $"tek:{id}:{jenis}", null, ct) is null ? 0 : 1;
    }
}
