using Dapper;
using Npgsql;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.Perancang;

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

    public static DateTimeOffset Utc(DateTime d) => new(DateTime.SpecifyKind(d, DateTimeKind.Utc));
}
