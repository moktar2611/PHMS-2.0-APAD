using Npgsql;

namespace Pmhs.Api.Sistem;

/// <summary>
/// Driver IC numbers are encrypted in PostgreSQL with pgcrypto (migration V0020). The key never goes into the
/// database: it travels as the session setting <c>pmhs.kunci_kp</c> in the connection's startup options, which are
/// not written to the server log the way a SET statement would be. SQL reads with <c>pemandu.kp_buka(no_kp_sulit)</c>
/// and looks up with <c>no_kp_indeks = pemandu.kp_indeks(@kp)</c>.
/// </summary>
public static class PenyulitanKp
{
    public static string TambahKunci(string connectionString, IConfiguration config)
    {
        var kunci = config["Kripto:KunciKp"];
        if (string.IsNullOrEmpty(kunci)) return connectionString;
        if (kunci.Any(c => char.IsWhiteSpace(c) || c is '\\' or '\'' or '"'))
            throw new InvalidOperationException("Kripto:KunciKp tidak boleh mengandungi ruang, tanda petik atau garis condong terbalik.");
        var b = new NpgsqlConnectionStringBuilder(connectionString);
        b.Options = ((b.Options ?? "") + " -c pmhs.kunci_kp=" + kunci).Trim();
        return b.ConnectionString;
    }
}
