using Dapper;
using Npgsql;
using Pmhs.Api.Pentadbiran;

namespace Pmhs.Api.PetiNotifikasi;

/// <summary>
/// Expiry reminders (PSV licence, eVP, vehicle permit, PUSPAKOM) and clean-up of old notifications. Each reminder stage
/// (first reminder, last reminder, expired) is sent once per document and expiry date, so the job can run as often as
/// needed. Documents that expired longer ago than the first-reminder window are ignored, so a new installation is not
/// flooded with years-old expiries.
/// </summary>
public sealed class PenyemakLuput(NpgsqlDataSource db)
{
    public const string KunciHariAwal = "notifikasi.hari_peringatan_luput";
    public const string KunciHariAkhir = "notifikasi.hari_peringatan_akhir";

    public async Task<int> SemakAsync(DateOnly hariIni, CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var t = await ParameterSistem.BacaTetapanAsync(conn, ct);
        var awal = t.Integer(KunciHariAwal, 30);
        var akhir = t.Integer(KunciHariAkhir, 7);

        return await conn.ExecuteScalarAsync<int>(new CommandDefinition("""
            WITH calon AS (
                SELECT 'LESEN_PSV_LUPUT' AS jenis, d.syarikat_id, d.id AS pemandu_id, l.tarikh_luput,
                       'psv:' || d.id || ':' || l.kelas AS entiti,
                       jsonb_build_object('nama_pemandu', d.nama, 'pemandu_id', d.id) AS nilai
                FROM pemandu.lesen l JOIN pemandu.pemandu d ON d.id = l.pemandu_id
                WHERE l.jenis = 'PSV' AND l.tarikh_luput IS NOT NULL AND d.status = 'AKTIF'
                UNION ALL
                SELECT 'EVP_LUPUT', e.syarikat_id, NULL, e.tarikh_luput, 'evp:' || e.no_pendaftaran,
                       jsonb_build_object('no_pendaftaran', e.no_pendaftaran, 'no_evp', e.no_evp)
                FROM ehailing.evp e WHERE e.status = 'SAH'
                UNION ALL
                SELECT 'PERMIT_LUPUT', k.syarikat_id, NULL, k.permit_luput, 'permit:' || k.no_pendaftaran,
                       jsonb_build_object('no_pendaftaran', k.no_pendaftaran, 'no_permit', coalesce(k.no_permit, '-'))
                FROM teras.kenderaan k WHERE k.aktif AND k.permit_luput IS NOT NULL
                UNION ALL
                SELECT 'PUSPAKOM_LUPUT', k.syarikat_id, NULL, k.puspakom_luput, 'puspakom:' || k.no_pendaftaran,
                       jsonb_build_object('no_pendaftaran', k.no_pendaftaran)
                FROM teras.kenderaan k WHERE k.aktif AND k.puspakom_luput IS NOT NULL
            ),
            berperingkat AS (
                SELECT c.*, (c.tarikh_luput - @hariIni) AS hari,
                       CASE WHEN c.tarikh_luput - @hariIni <= 0 THEN 'TAMAT'
                            WHEN @akhir > 0 AND c.tarikh_luput - @hariIni <= @akhir THEN 'AKHIR'
                            ELSE 'AWAL' END AS peringkat
                FROM calon c
                WHERE c.tarikh_luput - @hariIni BETWEEN -@awal AND @awal
            )
            SELECT count(notifikasi.cipta(
                       jenis, syarikat_id, pemandu_id,
                       nilai || jsonb_build_object(
                           'tarikh_luput', to_char(tarikh_luput, 'DD/MM/YYYY'),
                           'hari', hari,
                           'status_luput', CASE WHEN hari < 0 THEN 'telah tamat' WHEN hari = 0 THEN 'tamat hari ini'
                                                ELSE 'akan tamat dalam ' || hari || ' hari' END),
                       CASE peringkat WHEN 'TAMAT' THEN 'TINGGI' WHEN 'AKHIR' THEN 'SEDERHANA' ELSE 'RENDAH' END,
                       entiti, jenis || ':' || entiti || ':' || tarikh_luput || ':' || peringkat))::int
            FROM berperingkat
            """, new { hariIni, awal, akhir }, cancellationToken: ct));
    }

    public async Task<int> BersihAsync(CancellationToken ct)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        var simpan = (await ParameterSistem.BacaTetapanAsync(conn, ct)).Integer(NotifikasiEndpoints.KunciSimpanHari, 90);
        return await conn.ExecuteAsync(new CommandDefinition(
            "DELETE FROM notifikasi.notifikasi WHERE dicipta_pada < now() - make_interval(days => @simpan)", new { simpan }, cancellationToken: ct));
    }
}

/// <summary>Runs <see cref="PenyemakLuput"/> every Notifikasi:SelangMinit (default 60). Off with Notifikasi:Aktif = false.</summary>
public sealed class PerkhidmatanNotifikasi(PenyemakLuput penyemak, IConfiguration config, TimeProvider masa, ILogger<PerkhidmatanNotifikasi> log)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!config.GetValue("Notifikasi:Aktif", true)) return;
        using var pemasa = new PeriodicTimer(TimeSpan.FromMinutes(Math.Max(1, config.GetValue("Notifikasi:SelangMinit", 60))));
        do
        {
            try
            {
                var luput = await penyemak.SemakAsync(Bas.PenilaiOperasi.TarikhTempatan(masa.GetUtcNow()), stoppingToken);
                var dipadam = await penyemak.BersihAsync(stoppingToken);
                if (luput + dipadam > 0) log.LogInformation("Notifikasi: {Luput} peringatan tamat tempoh, {Dipadam} dipadam", luput, dipadam);
            }
            catch (NpgsqlException e)
            {
                log.LogWarning(e, "Pusingan notifikasi gagal");
            }
        }
        while (await pemasa.WaitForNextTickAsync(stoppingToken));
    }
}
