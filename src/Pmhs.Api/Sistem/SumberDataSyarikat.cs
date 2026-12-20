using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.RegularExpressions;
using Npgsql;
using Pmhs.Api.Auth;

namespace Pmhs.Api.Sistem;

/// <summary>
/// Row-level security (migration V0023): an operator's request gets database connections that carry the startup
/// setting <c>pmhs.syarikat_id</c>, so PostgreSQL itself hides other companies' rows on the protected tables. One small
/// pool per company, created on first use. Like the IC key, the setting travels in the startup options, so a pooled
/// connection can never keep another request's company.
/// </summary>
public sealed partial class SumberDataSyarikat(string connectionString, IConfiguration config, ILogger<SumberDataSyarikat> log) : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, NpgsqlDataSource> _sumber = new(StringComparer.Ordinal);
    private readonly int _saizKolam = Math.Clamp(config.GetValue("KeselamatanBaris:SaizKolamSyarikat", 10), 1, 100);
    private readonly string _peranan = config["KeselamatanBaris:Peranan"] ?? "pmhs_pengendali";
    private string? _pilihanPeranan;

    public bool Aktif { get; } = config.GetValue("KeselamatanBaris:Aktif", true);

    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex IdSah();

    public NpgsqlDataSource Untuk(string syarikat)
    {
        // A company id that could break out of the options string never reaches it; that request sees no rows.
        var id = IdSah().IsMatch(syarikat) ? syarikat : "-tidak-sah-";
        return _sumber.GetOrAdd(id, s =>
        {
            var b = new NpgsqlConnectionStringBuilder(connectionString)
            {
                MaxPoolSize = _saizKolam,
                ConnectionIdleLifetime = 60,
            };
            b.Options = ((b.Options ?? "") + " -c pmhs.syarikat_id=" + s + PilihanPeranan()).Trim();
            return NpgsqlDataSource.Create(b.ConnectionString);
        });
    }

    /// <summary>
    /// " -c role=pmhs_pengendali" when the API user is a member of that role. RLS never applies to a superuser or a
    /// BYPASSRLS role, so without the switch the policies would be skipped; that case is logged once.
    /// </summary>
    private string PilihanPeranan()
    {
        if (_pilihanPeranan is not null) return _pilihanPeranan;
        using var conn = new NpgsqlConnection(connectionString);
        conn.Open();
        using var cmd = new NpgsqlCommand("""
            SELECT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = @r) AND pg_has_role(current_user, @r, 'MEMBER'),
                   (SELECT rolsuper OR rolbypassrls FROM pg_roles WHERE rolname = current_user)
            """, conn);
        cmd.Parameters.AddWithValue("r", _peranan);
        using var r = cmd.ExecuteReader();
        r.Read();
        var ahli = r.GetBoolean(0);
        var pintas = r.GetBoolean(1);
        if (!ahli && pintas)
            log.LogWarning("Keselamatan baris TIDAK berkesan: pengguna pangkalan data memintas RLS dan bukan ahli peranan {Peranan}. Lihat V0023.", _peranan);
        return _pilihanPeranan = ahli && IdSah().IsMatch(_peranan) ? " -c role=" + _peranan : "";
    }

    /// <summary>Only operators are limited; everyone who may see all companies, and drivers or system clients, are not.</summary>
    public static string? SyarikatTerhad(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true && user.IsInRole(Peranan.PengendaliSyarikat) && !user.BolehLihatSemuaSyarikat()
            ? user.SyarikatId()
            : null;

    public async ValueTask DisposeAsync()
    {
        foreach (var s in _sumber.Values) await s.DisposeAsync();
        _sumber.Clear();
    }
}

/// <summary>
/// Request services for an operator's request: <see cref="NpgsqlDataSource"/> resolves to the company's pool, every other
/// service comes from the normal request scope. Endpoints take the data source as a parameter, so their queries run
/// under row-level security.
/// </summary>
public sealed class PenyediaPerkhidmatanSyarikat(IServiceProvider dalam, NpgsqlDataSource sumber)
    : IServiceProvider, ISupportRequiredService, IKeyedServiceProvider
{
    public object? GetService(Type serviceType) => serviceType == typeof(NpgsqlDataSource) ? sumber : dalam.GetService(serviceType);

    public object GetRequiredService(Type serviceType) =>
        serviceType == typeof(NpgsqlDataSource) ? sumber : dalam.GetRequiredService(serviceType);

    public object? GetKeyedService(Type serviceType, object? serviceKey) =>
        dalam is IKeyedServiceProvider k ? k.GetKeyedService(serviceType, serviceKey) : null;

    public object GetRequiredKeyedService(Type serviceType, object? serviceKey) =>
        dalam is IKeyedServiceProvider k ? k.GetRequiredKeyedService(serviceType, serviceKey)
            : throw new InvalidOperationException($"Tiada perkhidmatan {serviceType} dengan kunci {serviceKey}.");
}

public static class KeselamatanBaris
{
    /// <summary>After authentication: switch an operator's request to the company-limited connections.</summary>
    public static IApplicationBuilder GunaKeselamatanBaris(this IApplicationBuilder app) =>
        app.Use(async (ctx, next) =>
        {
            var sumber = ctx.RequestServices.GetRequiredService<SumberDataSyarikat>();
            if (sumber.Aktif && SumberDataSyarikat.SyarikatTerhad(ctx.User) is { } syarikat)
            {
                var asal = ctx.RequestServices;
                ctx.RequestServices = new PenyediaPerkhidmatanSyarikat(asal, sumber.Untuk(syarikat));
                try
                {
                    await next(ctx);
                }
                finally
                {
                    ctx.RequestServices = asal;
                }
                return;
            }
            await next(ctx);
        });
}
