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
using Testcontainers.PostgreSql;

namespace Pmhs.Api.Tests;

/// <summary>
/// Runs the real API against a throwaway PostgreSQL + PostGIS + TimescaleDB container.
/// Keycloak is replaced by a local signing key so tests can mint tokens with any role.
/// </summary>
public sealed class ApiFactory : WebApplicationFactory<Program>, IAsyncLifetime
{
    private const string Issuer = "http://ujian.local/realms/pmhs";
    private static readonly SymmetricSecurityKey Key = new(Encoding.UTF8.GetBytes("kunci-ujian-sahaja-panjang-sekurang-kurangnya-32-bait"));

    private readonly PostgreSqlContainer _db = new PostgreSqlBuilder(Environment.GetEnvironmentVariable("PMHS_POSTGRES_IMAGE") ?? "timescale/timescaledb-ha:pg17")
        .WithDatabase("pmhs")
        .WithUsername("pmhs")
        .WithPassword("ujian")
        .Build();

    public string ConnectionString => _db.GetConnectionString();

    public PenggunaPalsu Pengguna { get; } = new();

    public async Task InitializeAsync() => await _db.StartAsync();

    async Task IAsyncLifetime.DisposeAsync()
    {
        await _db.DisposeAsync();
        await base.DisposeAsync();
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Pmhs", _db.GetConnectionString());
        builder.UseSetting("Database:MigrateOnStartup", "true");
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
        });
    }

    public static string Token(string username, string[] roles, string? syarikatId = null, string audience = "pmhs-api")
    {
        var claims = new Dictionary<string, object>
        {
            ["preferred_username"] = username,
            ["roles"] = roles,
            ["azp"] = "klien-ujian",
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

    public HttpClient ClientAs(string username, string[] roles, string? syarikatId = null)
    {
        var client = CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", Token(username, roles, syarikatId));
        return client;
    }
}
