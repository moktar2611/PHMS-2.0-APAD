using System.Globalization;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace Pmhs.Api.Pentadbiran;

/// <summary>
/// One row of tadbir.parameter. <see cref="Nilai"/> is the stored integer; for a decimal setting
/// (<see cref="Skala"/> &gt; 0) the real value is Nilai / 10^Skala, see <see cref="NilaiPapar"/>.
/// <see cref="Pilihan"/> lists the allowed values of a choice setting with their labels.
/// </summary>
public sealed record Parameter(
    string Kunci, int Nilai, int Minimum, int Maksimum, string Unit, string Keterangan,
    DateTimeOffset DikemasKiniPada, string DikemasKiniOleh,
    int Skala = 0, IReadOnlyDictionary<string, string>? Pilihan = null, string? Kumpulan = null, string? NamaKumpulan = null)
{
    public decimal NilaiPapar => ParameterSistem.KePapar(Nilai, Skala);
    public decimal MinimumPapar => ParameterSistem.KePapar(Minimum, Skala);
    public decimal MaksimumPapar => ParameterSistem.KePapar(Maksimum, Skala);
}

/// <summary>Keys of tadbir.parameter rows seeded by V0002 and V0002a.</summary>
public static class KunciParameter
{
    public const string MinitAktif = "papan_pemuka.minit_aktif";
    public const string LajuBergerakKmj = "papan_pemuka.laju_bergerak_kmj";
    public const string SelangMuatSemulaSaat = "papan_pemuka.selang_muat_semula_saat";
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
    public const string LajuKritikalLebihKmj = "amaran.laju_kritikal_lebih_kmj";
}

/// <summary>
/// Shared reader for admin-editable settings. Modules add their own rows to tadbir.parameter in a
/// migration and read them here, always with a code default so a missing row never breaks a rule.
/// </summary>
public static class ParameterSistem
{
    /// <summary>Reads every parameter's stored integer. The table is tiny, so it is read per request
    /// rather than cached, which means a change in the admin screen takes effect on the next request.</summary>
    public static async Task<IReadOnlyDictionary<string, int>> BacaAsync(NpgsqlConnection conn, CancellationToken ct,
        NpgsqlTransaction? tx = null)
    {
        var rows = await conn.QueryAsync<(string Kunci, int Nilai)>(
            new CommandDefinition("SELECT kunci, nilai FROM tadbir.parameter", transaction: tx, cancellationToken: ct));
        return rows.ToDictionary(r => r.Kunci, r => r.Nilai, StringComparer.Ordinal);
    }

    /// <summary>Reads every parameter with its scale, for decimal settings.</summary>
    public static async Task<Tetapan> BacaTetapanAsync(NpgsqlConnection conn, CancellationToken ct, NpgsqlTransaction? tx = null)
    {
        var rows = await conn.QueryAsync<(string Kunci, int Nilai, short Skala)>(
            new CommandDefinition("SELECT kunci, nilai, skala FROM tadbir.parameter", transaction: tx, cancellationToken: ct));
        return new Tetapan(rows.ToDictionary(r => r.Kunci, r => (r.Nilai, (int)r.Skala), StringComparer.Ordinal));
    }

    public static decimal KePapar(int nilai, int skala) => nilai / Kuasa(skala);

    /// <summary>Converts a display value to the stored integer. Returns false if it has more decimals than the scale allows.</summary>
    public static bool KeSimpan(decimal papar, int skala, out int nilai)
    {
        var x = papar * Kuasa(skala);
        nilai = 0;
        if (x != decimal.Truncate(x) || x < int.MinValue || x > int.MaxValue) return false;
        nilai = (int)x;
        return true;
    }

    public static string Format(decimal papar, int skala) => papar.ToString("F" + skala, CultureInfo.InvariantCulture);

    internal static IReadOnlyDictionary<string, string>? BacaPilihan(string? json) =>
        string.IsNullOrEmpty(json) ? null : JsonSerializer.Deserialize<Dictionary<string, string>>(json);

    private static decimal Kuasa(int skala) => skala switch { 0 => 1m, 1 => 10m, 2 => 100m, 3 => 1000m, _ => 10000m };
}

/// <summary>Snapshot of all settings, read once per request.</summary>
public sealed class Tetapan(IReadOnlyDictionary<string, (int Nilai, int Skala)> nilai)
{
    public int Integer(string kunci, int lalai) => nilai.TryGetValue(kunci, out var v) ? v.Nilai : lalai;

    public decimal Perpuluhan(string kunci, decimal lalai) =>
        nilai.TryGetValue(kunci, out var v) ? ParameterSistem.KePapar(v.Nilai, v.Skala) : lalai;

    public bool Ya(string kunci, bool lalai) => nilai.TryGetValue(kunci, out var v) ? v.Nilai != 0 : lalai;
}
