using System.Security.Claims;
using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.Telematik;
using Testcontainers.PostgreSql;

namespace Pmhs.Api.Tests;

/// <summary>
/// Runs the real API against a throwaway PostgreSQL + PostGIS + TimescaleDB container.
/// Keycloak is replaced by a local signing key so tests can mint tokens with any role.
/// </summary>
public class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private const string Issuer = "http://ujian.local/realms/pmhs";
    private static readonly SymmetricSecurityKey Key = new(Encoding.UTF8.GetBytes("kunci-ujian-sahaja-panjang-sekurang-kurangnya-32-bait"));

    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder(Environment.GetEnvironmentVariable("PMHS_POSTGRES_IMAGE") ?? "timescale/timescaledb-ha:pg18.7-ts2.32.3")
        .WithDatabase("pmhs")
        .WithUsername("pmhs")
        .WithPassword("ujian")
        .Build();

    /// <summary>For tests' own SQL; carries the dev IC encryption key like the API's connections (V0020).</summary>
    public string ConnectionString
    {
        get
        {
            // Starting the API runs the migrations, so a test may use SQL before its first request, whatever the test order.
            _ = Services;
            return _db.GetConnectionString() + ";Options=-c pmhs.kunci_kp=kunci-no-kp-dev-only-0123456789abcdef";
        }
    }

    public PenggunaPalsu Pengguna { get; } = new();

    /// <summary>Stand-in for a telematics provider's API, for the REST pull tests.</summary>
    public PenyediaPalsu Penyedia { get; } = new();

    /// <summary>Stand-in for the on-premise model server (OpenAI-compatible API).</summary>
    public LlmPalsu Llm { get; } = new();

    public virtual async ValueTask InitializeAsync() => await _db.StartAsync();

    /// <summary>Extra settings for subclasses (e.g. an MQTT broker).</summary>
    protected virtual void TambahTetapan(IWebHostBuilder builder)
    {
    }

    public virtual async Task DisposeAsyncTambahan()
    {
        await Task.CompletedTask;
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        await DisposeAsyncTambahan();
        await _db.DisposeAsync();
        await base.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Pmhs", _db.GetConnectionString());
        builder.UseSetting("Database:MigrateOnStartup", "true");
        // Tests call PenarikTelematik directly; the background puller would race with them.
        builder.UseSetting("Telematik:Tarik:Aktif", "false");
        // Tests run the Mod Bas/Barangan evaluator by hand with a chosen clock.
        builder.UseSetting("ModBas:Aktif", "false");
        builder.UseSetting("Telematik:RahsiaPenyedia:palsu", "rahsia-ujian");
        builder.UseSetting("Pelancongan:SemakTobtabAktif", "false");
        builder.UseSetting("AplikasiPemandu:Aktif", "false");
        builder.UseSetting("Gtfs:Aktif", "false");
        builder.UseSetting("Notifikasi:Aktif", "false"); // tests run the expiry check by hand with a chosen date
        builder.UseSetting("Ringkasan:Aktif", "false"); // and the weekly summary
        builder.UseSetting("Karbon:Aktif", "false"); // tests compute emissions by hand
        builder.UseSetting("Mqtt:Hos", "");
        builder.UseSetting("Llm:UrlAsas", "http://llm-palsu.local");
        builder.UseSetting("Llm:ModelLalai", "palsu");
        builder.UseSetting("Llm:PembersihanAktif", "false"); // tests run the clean-up by hand
        builder.UseSetting("Awam:HadPermintaanSeminit", "100000"); // appsettings.Development.json points at a local broker
        TambahTetapan(builder);
        builder.ConfigureTestServices(services =>
        {
            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, o =>
            {
                o.Authority = null;
                o.Configuration = new OpenIdConnectConfiguration { Issuer = Issuer };
                o.TokenValidationParameters.ValidIssuer = Issuer;
                o.TokenValidationParameters.ValidAudience = "pmhs-api";
                o.TokenValidationParameters.IssuerSigningKey = Key;
            });
            services.RemoveAll<IPengurusanPengguna>();
            services.AddSingleton<IPengurusanPengguna>(Pengguna);
            services.AddHttpClient<PenarikTelematik>().ConfigurePrimaryHttpMessageHandler(() => Penyedia).SetHandlerLifetime(Timeout.InfiniteTimeSpan);
            services.AddHttpClient<Pmhs.Api.PembantuAi.IKlienLlm, Pmhs.Api.PembantuAi.KlienLlm>()
                .ConfigurePrimaryHttpMessageHandler(() => Llm).SetHandlerLifetime(Timeout.InfiniteTimeSpan);
        });
    }

    public static string Token(string username, string[] roles, string? syarikatId = null, string audience = "pmhs-api", string azp = "klien-ujian")
    {
        var claims = new Dictionary<string, object>
        {
            ["preferred_username"] = username,
            ["roles"] = roles,
            ["azp"] = azp,
        };
        if (syarikatId is not null) claims["syarikat_id"] = syarikatId;

        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Audience = audience,
            Subject = new ClaimsIdentity([new Claim("sub", username)]),
            Claims = claims,
            Expires = DateTime.UtcNow.AddMinutes(5),
            SigningCredentials = new SigningCredentials(Key, SecurityAlgorithms.HmacSha256),
        });
    }

    public HttpClient ClientAs(string username, string[] roles, string? syarikatId = null, string azp = "klien-ujian")
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", Token(username, roles, syarikatId, azp: azp));
        return client;
    }
}
