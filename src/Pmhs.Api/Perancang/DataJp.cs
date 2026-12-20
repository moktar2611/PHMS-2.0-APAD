using Dapper;
using Npgsql;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.Teksi;

namespace Pmhs.Api.Perancang;

/// <summary>A public mode with how it is drawn: Kumpulan BAS, REL, FERI, TEKSI, EHAILING or LAIN picks the icon.</summary>
public sealed record ModPaparan(string Kod, string Nama, string? NamaEn, string Kumpulan, string Warna);

/// <summary>A booking link template for a taxi / e-hailing leg; placeholders {dari_lat} {dari_lon} {ke_lat} {ke_lon} {dari_nama} {ke_nama}.</summary>
public sealed record PautanTempahan(string Nama, string Jenis, string TemplatUrl);

/// <summary>Reads stops, today's trips with live times, and the jp.* settings for the planner and the departure board.</summary>
public static class DataJp
{
    public static async Task<TetapanJp> TetapanAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var p = await ParameterSistem.BacaTetapanAsync(conn, ct);
        return new TetapanJp(
            p.Integer("jp.jalan_maks_m", 800),
            p.Integer("jp.radius_pertukaran_m", 300),
            p.Integer("jp.laju_jalan_m_minit", 75),
            p.Perpuluhan("jp.faktor_jalan", 1.3m),
            p.Integer("jp.minit_tukar_minimum", 3),
            p.Integer("jp.maks_pertukaran", 2),
            p.Integer("jp.bilangan_cadangan", 3),
            p.Integer("jp.jam_tetingkap", 3));
    }

    /// <summary>Vehicle modes shown to the public (code list mod_awam_jp, editable in Senarai kod).</summary>
    public static async Task<IReadOnlyList<ItemKod>> ModAwamAsync(NpgsqlConnection conn, CancellationToken ct) =>
        await KodRujukanEndpoints.SenaraiAsync(conn, "mod_awam_jp", aktifSahaja: true, ct);

    public static async Task<IReadOnlyList<HentianJp>> HentianAsync(NpgsqlConnection conn, CancellationToken ct) =>
        (await conn.QueryAsync<HentianJp>(new CommandDefinition("""
            SELECT id AS Id, kod AS Kod, nama AS Nama, ST_Y(lokasi::geometry) AS Latitud, ST_X(lokasi::geometry) AS Longitud, mesra_oku AS MesraOku
            FROM bas.hentian WHERE aktif
            """, cancellationToken: ct))).ToList();

    private sealed record BarisWaktu(long Id, int LaluanId, string KodLaluan, string NamaLaluan, string Mod, string SyarikatId, string? NoPendaftaran,
        string Status, int HentianId, int Urutan, DateTime Rancang, DateTime? Sebenar);

    /// <summary>
    /// Scheduled or running trips of public modes that are still on the road between <paramref name="dari"/> and
    /// <paramref name="hingga"/>, with expected times from the stops observed so far. Cancelled and finished trips are left out.
    /// </summary>
    public static async Task<IReadOnlyList<TripJp>> TripAsync(NpgsqlConnection conn, DateTimeOffset dari, DateTimeOffset hingga,
        IReadOnlyCollection<string> mod, CancellationToken ct, long? satuTrip = null)
    {
        var baris = await conn.QueryAsync<BarisWaktu>(new CommandDefinition("""
            SELECT p.id AS Id, l.id AS LaluanId, l.kod AS KodLaluan, l.nama AS NamaLaluan, kp.mod_kod AS Mod, p.syarikat_id AS SyarikatId,
                   p.no_pendaftaran AS NoPendaftaran, p.status AS Status,
                   ph.hentian_id AS HentianId, ph.urutan::int AS Urutan, ph.rancang AS Rancang, ph.sebenar AS Sebenar
            FROM bas.perjalanan p
            JOIN bas.laluan l ON l.id = p.laluan_id
            JOIN teras.kategori_permit kp ON kp.kod = l.kategori_permit
            JOIN bas.perjalanan_hentian ph ON ph.perjalanan_id = p.id
            WHERE (@satuTrip::bigint IS NOT NULL AND p.id = @satuTrip)
               OR (@satuTrip::bigint IS NULL
                   AND p.status IN ('DIJADUALKAN', 'BERJALAN')
                   AND l.aktif AND kp.mod_kod = ANY (@mod)
                   AND p.rancang_bertolak <= @hingga
                   AND p.rancang_tiba >= @dariLewat)
            ORDER BY p.id, ph.urutan
            """, new { satuTrip, mod = mod.ToArray(), hingga = hingga.UtcDateTime, dariLewat = dari.UtcDateTime.AddHours(-2) }, cancellationToken: ct));

        var hasil = new List<TripJp>();
        foreach (var g in baris.GroupBy(b => b.Id))
        {
            var senarai = g.ToList();
            var rancang = senarai.Select(b => Utc(b.Rancang)).ToList();
            var sebenar = senarai.Select(b => b.Sebenar is { } s ? Utc(s) : (DateTimeOffset?)null).ToList();
            var (masa, lewat) = AnggaranEta.Kira(rancang, sebenar);
            var f = senarai[0];
            var waktu = senarai.Select((b, i) => new WaktuHentian(b.HentianId, b.Urutan, rancang[i], masa[i], sebenar[i] is not null)).ToList();
            // A running trip with no observed stop yet is treated as on time; a trip whose last stop is past is gone.
            if (satuTrip is null && waktu[^1].Masa < dari) continue;
            hasil.Add(new TripJp(f.Id, f.LaluanId, f.KodLaluan, f.NamaLaluan, f.Mod, f.SyarikatId, f.NoPendaftaran, f.Status,
                f.Status == "BERJALAN" ? lewat : 0, waktu));
        }
        return hasil;
    }

    /// <summary>Public modes with their display colour and group (jp.paparan_mod; modes without a row get the bus look).</summary>
    public static async Task<IReadOnlyList<ModPaparan>> ModPaparanAsync(NpgsqlConnection conn, CancellationToken ct) =>
        (await conn.QueryAsync<ModPaparan>(new CommandDefinition("""
            SELECT k.kod AS Kod, k.nama AS Nama, p.nama_en AS NamaEn, coalesce(p.kumpulan, 'BAS') AS Kumpulan, coalesce(p.warna, '#1545B3') AS Warna
            FROM tadbir.senarai_kod k LEFT JOIN jp.paparan_mod p ON p.kod = k.kod
            WHERE k.kategori = 'mod_awam_jp' AND k.aktif ORDER BY k.susunan, k.kod
            """, cancellationToken: ct))).ToList();

    /// <summary>Display of the taxi and e-hailing legs (jp.paparan_mod rows TEKSI and EHAILING).</summary>
    public static async Task<IReadOnlyList<ModPaparan>> PaparanKeretaAsync(NpgsqlConnection conn, CancellationToken ct) =>
        (await conn.QueryAsync<ModPaparan>(new CommandDefinition("""
            SELECT p.kod AS Kod, CASE p.kod WHEN 'TEKSI' THEN 'Teksi' ELSE 'E-hailing' END AS Nama, p.nama_en AS NamaEn, p.kumpulan AS Kumpulan,
                   p.warna AS Warna
            FROM jp.paparan_mod p WHERE p.kod IN ('TEKSI', 'EHAILING') ORDER BY p.kod DESC
            """, cancellationToken: ct))).ToList();

    /// <summary>
    /// Taxi / e-hailing first-last leg settings, or null when switched off (jp.akses_kereta). Taxi fares use the cheapest
    /// statewide taxi tariff (teksi.tarif); e-hailing fares use the jp.eh_* estimate (platforms set their own prices).
    /// </summary>
    public static async Task<AksesKereta?> AksesKeretaAsync(NpgsqlConnection conn, string jenis, IReadOnlySet<int> hentianLayak, DateTimeOffset mula,
        CancellationToken ct)
    {
        var p = await ParameterSistem.BacaTetapanAsync(conn, ct);
        if (!p.Ya("jp.akses_kereta", true)) return null;
        Func<int, int, int>? tambang;
        int menunggu;
        if (jenis == JenisKaki.Teksi)
        {
            menunggu = p.Integer("jp.minit_menunggu_teksi", 8);
            var tarif = await TarifTeksiAsync(conn, ct);
            var malamMula = p.Integer("tek.surcaj_malam_mula_jam", 0);
            var malamTamat = p.Integer("tek.surcaj_malam_tamat_jam", 6);
            var bundar = p.Integer("tek.bundar_tambang_sen", 1);
            tambang = tarif is null ? null : (m, _) => KalkulatorTambang.Kira(tarif, Math.Round(m / 1000m, 2), 0, mula, malamMula, malamTamat, bundar);
        }
        else
        {
            menunggu = p.Integer("jp.minit_menunggu_ehailing", 5);
            var asas = p.Integer("jp.eh_tambang_asas_sen", 200);
            var km = p.Integer("jp.eh_sen_per_km", 80);
            var minit = p.Integer("jp.eh_sen_per_minit", 25);
            var minimum = p.Integer("jp.eh_tambang_minimum_sen", 600);
            tambang = (m, pandu) => TambangEhailing(m, pandu, asas, km, minit, minimum);
        }
        return new AksesKereta(jenis, p.Integer("jp.kereta_maks_km", 15) * 1000, p.Perpuluhan("jp.faktor_jalan_raya", 1.4m),
            p.Integer("jp.laju_purata_teksi_kmj", 30), menunggu, p.Integer("jp.kereta_bilangan_stesen", 6), hentianLayak, tambang,
            p.Integer("jp.kereta_maks_peratus", 60), p.Integer("jp.minit_keutamaan_jalan", 3));
    }

    /// <summary>E-hailing estimate: base + per km + per minute, at least the minimum, rounded up to 10 sen.</summary>
    public static int TambangEhailing(int jarakM, int minitPandu, int asas, int senKm, int senMinit, int minimum)
    {
        var sen = asas + (int)Math.Ceiling(jarakM / 1000d * senKm) + minitPandu * senMinit;
        sen = Math.Max(sen, minimum);
        return (sen + 9) / 10 * 10;
    }

    /// <summary>The cheapest statewide taxi tariff in force (the usual budget taxi), or null when none is set.</summary>
    public static async Task<Tarif?> TarifTeksiAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var x = await conn.QueryFirstOrDefaultAsync<(int Permulaan, decimal KmTermasuk, int SenPerKm, int SenMinit, short Surcaj)?>(new CommandDefinition("""
            SELECT t.tambang_permulaan_sen, t.km_termasuk, t.sen_per_km, t.sen_per_minit_menunggu, t.surcaj_malam_peratus
            FROM teksi.tarif t WHERE t.negeri_kod IS NULL AND t.sah_dari <= CURRENT_DATE ORDER BY t.tambang_permulaan_sen, t.sen_per_km LIMIT 1
            """, cancellationToken: ct));
        return x is { } v ? new Tarif(v.Permulaan, v.KmTermasuk, v.SenPerKm, v.SenMinit, v.Surcaj) : null;
    }

    /// <summary>Active booking links for taxi / e-hailing legs.</summary>
    public static async Task<IReadOnlyList<PautanTempahan>> PautanTempahanAsync(NpgsqlConnection conn, CancellationToken ct) =>
        (await conn.QueryAsync<PautanTempahan>(new CommandDefinition("""
            SELECT nama AS Nama, jenis AS Jenis, templat_url AS TemplatUrl FROM jp.pautan_tempahan WHERE aktif ORDER BY susunan, nama
            """, cancellationToken: ct))).ToList();

    public static DateTimeOffset Utc(DateTime d) => new(DateTime.SpecifyKind(d, DateTimeKind.Utc));
}
