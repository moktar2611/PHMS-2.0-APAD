using Dapper;
using Npgsql;

namespace Pmhs.Api.Pentadbiran;

public sealed record Parameter(
    string Kunci, int Nilai, int Minimum, int Maksimum, string Unit, string Keterangan,
    DateTimeOffset DikemasKiniPada, string DikemasKiniOleh);

/// <summary>Keys of tadbir.parameter rows seeded by V0002.</summary>
public static class KunciParameter
{
    public const string MinitAktif = "papan_pemuka.minit_aktif";
    public const string LajuBergerakKmj = "papan_pemuka.laju_bergerak_kmj";
    public const string HadLajuTanpaDaftarKmj = "amaran.had_laju_tanpa_daftar_kmj";
    public const string TempohSenyapLajuMinit = "amaran.tempoh_senyap_laju_minit";

    // V0003: Telematik Berpusat trigger engine and crash playback.
    public const string LajuBerterusanSaat = "amaran.tempoh_laju_berterusan_saat";
    public const string BrekKasarMg = "amaran.brek_kasar_mg";
    public const string PecutanKasarMg = "amaran.pecutan_kasar_mg";
    public const string BelokanKasarMg = "amaran.belokan_kasar_mg";
    public const string HentamanDisyakiMg = "amaran.hentaman_disyaki_mg";
    public const string SelangMaksKasarSaat = "amaran.selang_maks_kasar_saat";
    public const string TempohSenyapPeristiwaSaat = "amaran.tempoh_senyap_peristiwa_saat";
    public const string HadMemanduBerterusanMinit = "keletihan.had_memandu_berterusan_minit";
    public const string RehatMinimumMinit = "keletihan.rehat_minimum_minit";
    public const string RakamanSaatSebelum = "rakaman.saat_sebelum";
    public const string RakamanSaatSelepas = "rakaman.saat_selepas";
    public const string RadiusBerdekatanM = "rakaman.radius_berdekatan_m";
}

public static class ParameterSistem
{
    /// <summary>Reads every parameter. The table is tiny, so it is read per request rather than cached,
    /// which means a change in the admin screen takes effect on the next request.</summary>
    public static async Task<IReadOnlyDictionary<string, int>> BacaAsync(NpgsqlConnection conn, CancellationToken ct,
        NpgsqlTransaction? tx = null)
    {
        var rows = await conn.QueryAsync<(string Kunci, int Nilai)>(
            new CommandDefinition("SELECT kunci, nilai FROM tadbir.parameter", transaction: tx, cancellationToken: ct));
        return rows.ToDictionary(r => r.Kunci, r => r.Nilai, StringComparer.Ordinal);
    }
}
