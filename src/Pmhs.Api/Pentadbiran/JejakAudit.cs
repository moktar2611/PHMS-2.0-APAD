using System.Security.Claims;
using System.Text.Json;
using Dapper;
using Npgsql;

namespace Pmhs.Api.Pentadbiran;

/// <summary>Writes rows to the append-only tadbir.log_audit table.</summary>
public sealed class JejakAudit(NpgsqlDataSource db, IHttpContextAccessor http)
{
    private const string Sql = """
        INSERT INTO tadbir.log_audit (pelaku, tindakan, sasaran, butiran, alamat_ip)
        VALUES (@Pelaku, @Tindakan, @Sasaran, @Butiran::jsonb, @AlamatIp)
        """;

    /// <summary>
    /// Records an action. Pass the connection and transaction when the audited change is in the
    /// same database, so the change and its audit row commit or roll back together.
    /// </summary>
    public async Task RekodAsync(string tindakan, string? sasaran, object? butiran, CancellationToken ct,
        NpgsqlConnection? conn = null, NpgsqlTransaction? tx = null)
    {
        var context = http.HttpContext;
        var param = new
        {
            Pelaku = Pelaku(context?.User),
            Tindakan = tindakan,
            Sasaran = sasaran,
            Butiran = butiran is null ? null : JsonSerializer.Serialize(butiran, JsonSerializerOptions.Web),
            // Behind Kong this needs ForwardedHeaders configured, otherwise it is the gateway's address.
            AlamatIp = context?.Connection.RemoteIpAddress?.ToString(),
        };

        if (conn is not null)
        {
            await conn.ExecuteAsync(new CommandDefinition(Sql, param, tx, cancellationToken: ct));
            return;
        }

        await using var c = await db.OpenConnectionAsync(ct);
        await c.ExecuteAsync(new CommandDefinition(Sql, param, cancellationToken: ct));
    }

    /// <summary>
    /// Records that someone <i>read</i> personal data (a driver profile, a complaint, a driver search), as KRISA's
    /// "capaian data" log and Akta 709 expect. Skipped when audit.log_capaian is off. Never fails the request.
    /// </summary>
    public async Task RekodCapaianAsync(string tindakan, string? sasaran, object? butiran, CancellationToken ct)
    {
        try
        {
            await using var c = await db.OpenConnectionAsync(ct);
            if ((await ParameterSistem.BacaAsync(c, ct)).GetValueOrDefault(KunciParameterAudit.LogCapaian, 1) != 1) return;
            await RekodAsync(tindakan, sasaran, butiran, ct, c);
        }
        catch (NpgsqlException)
        {
            // The page still opens; the database error itself shows up in the logs and metrics.
        }
    }

    public static string Pelaku(ClaimsPrincipal? user) =>
        user?.Identity?.Name ?? user?.FindFirstValue("sub") ?? "tidak-diketahui";
}

public sealed record RekodAudit(
    long Id, DateTimeOffset Masa, string Pelaku, string Tindakan, string? Sasaran, string? Butiran, string? AlamatIp);

/// <summary>Action codes stored in log_audit.tindakan. Stable identifiers; the portal shows Malay labels.</summary>
public static class KunciParameterAudit
{
    public const string LogCapaian = "audit.log_capaian";
}

public static class TindakanAudit
{
    public const string PemanduDilihat = "PEMANDU_DILIHAT";
    public const string AduanDilihat = "ADUAN_DILIHAT";
    public const string CarianPemandu = "CARIAN_PEMANDU";
    public const string LogEksport = "EKSPORT_LAPORAN";
    public const string ImportPukal = "IMPORT_PUKAL";
    public const string PenggunaDicipta = "PENGGUNA_DICIPTA";
    public const string PenggunaDikemasKini = "PENGGUNA_DIKEMAS_KINI";
    public const string KataLaluanDisetSemula = "KATA_LALUAN_DISET_SEMULA";
    public const string DuaFaktorDisetSemula = "2FA_DISET_SEMULA";
    public const string SyarikatDicipta = "SYARIKAT_DICIPTA";
    public const string SyarikatDikemasKini = "SYARIKAT_DIKEMAS_KINI";
    public const string KenderaanDicipta = "KENDERAAN_DICIPTA";
    public const string KenderaanDikemasKini = "KENDERAAN_DIKEMAS_KINI";
    public const string ParameterDikemasKini = "PARAMETER_DIKEMAS_KINI";
    public const string AmaranDiakui = "AMARAN_DIAKUI";
    public const string ZonDicipta = "ZON_DICIPTA";
    public const string ZonDikemasKini = "ZON_DIKEMAS_KINI";
    public const string PenyediaDicipta = "PENYEDIA_DICIPTA";
    public const string PenyediaDikemasKini = "PENYEDIA_DIKEMAS_KINI";
    public const string TarikManual = "TARIK_MANUAL";
    public const string RakamanDibuka = "RAKAMAN_DIBUKA";
    public const string ModKenderaanDicipta = "MOD_KENDERAAN_DICIPTA";
    public const string ModKenderaanDikemasKini = "MOD_KENDERAAN_DIKEMAS_KINI";
    public const string KodDicipta = "KOD_DICIPTA";
    public const string KodDikemasKini = "KOD_DIKEMAS_KINI";
    public const string KategoriPermitDikemasKini = "KATEGORI_PERMIT_DIKEMAS_KINI";

    // Journey Planner and driver app (Phase 2 Q3).
    public const string PoiDicipta = "POI_DICIPTA";
    public const string PoiDikemasKini = "POI_DIKEMAS_KINI";
    public const string NotisJpDicipta = "NOTIS_JP_DICIPTA";
    public const string NotisJpDikemasKini = "NOTIS_JP_DIKEMAS_KINI";
    public const string SosDitangani = "SOS_DITANGANI";

    // Journey Planner: outside timetables (GTFS) and modes.
    public const string SuapanGtfsDicipta = "SUAPAN_GTFS_DICIPTA";
    public const string SuapanGtfsDikemasKini = "SUAPAN_GTFS_DIKEMAS_KINI";
    public const string SuapanGtfsDipadam = "SUAPAN_GTFS_DIPADAM";
    public const string SuapanGtfsDiimport = "SUAPAN_GTFS_DIIMPORT";
    public const string PeraturanModDikemasKini = "PERATURAN_MOD_DIKEMAS_KINI";
    public const string PaparanModDikemasKini = "PAPARAN_MOD_DIKEMAS_KINI";
    public const string PautanTempahanDikemasKini = "PAUTAN_TEMPAHAN_DIKEMAS_KINI";

    // In-app notifications.
    public const string JenisNotifikasiDikemasKini = "JENIS_NOTIFIKASI_DIKEMAS_KINI";
    public const string PengumumanDalamanDihantar = "PENGUMUMAN_DALAMAN_DIHANTAR";

    // Pembantu AI (on-premise LLM).
    public const string KegunaanAiDikemasKini = "KEGUNAAN_AI_DIKEMAS_KINI";
    public const string DokumenAiDicipta = "DOKUMEN_AI_DICIPTA";
    public const string DokumenAiDikemasKini = "DOKUMEN_AI_DIKEMAS_KINI";
    public const string DokumenAiDipadam = "DOKUMEN_AI_DIPADAM";

    // Chatbot awam (Tanya APAD).
    public const string TeksChatbotAwamDikemasKini = "TEKS_CHATBOT_AWAM_DIKEMAS_KINI";
    public const string CadanganChatbotAwamDicipta = "CADANGAN_CHATBOT_AWAM_DICIPTA";
    public const string CadanganChatbotAwamDikemasKini = "CADANGAN_CHATBOT_AWAM_DIKEMAS_KINI";
    public const string CadanganChatbotAwamDipadam = "CADANGAN_CHATBOT_AWAM_DIPADAM";
}
