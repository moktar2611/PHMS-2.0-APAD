using System.Security.Claims;
using Dapper;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Npgsql;
using Pmhs.Api.Auth;
using Pmhs.Api.Migrations;
using Pmhs.Api.PapanPemuka;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.Telematik;

var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("Pmhs")
    ?? throw new InvalidOperationException("ConnectionStrings:Pmhs is not set.");

builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
SqlMapper.AddTypeHandler(new DateTimeOffsetHandler());

builder.Services
    .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer(o =>
    {
        var kc = builder.Configuration.GetSection("Keycloak");
        o.Authority = kc["Authority"];
        o.Audience = kc["Audience"];
        o.RequireHttpsMetadata = kc.GetValue("RequireHttpsMetadata", true);
        o.MapInboundClaims = false;
        o.TokenValidationParameters.NameClaimType = "preferred_username";
        o.TokenValidationParameters.RoleClaimType = "roles";
    });

builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
    .AddPolicy(Polisi.Pentadbiran, p => p.RequireRole(Peranan.PentadbirSistem))
    .AddPolicy(Polisi.PemantauanTelematik, p => p.RequireRole(
        Peranan.PentadbirSistem, Peranan.PegawaiBppp, Peranan.PegawaiBat, Peranan.PegawaiUppl, Peranan.PengendaliSyarikat))
    .AddPolicy(Polisi.HantarTelematik, p => p.RequireRole(Peranan.SistemTelematik))
    .AddPolicy(Polisi.BukaRakaman, p => p.RequireRole(Peranan.PentadbirSistem, Peranan.PegawaiBppp, Peranan.PegawaiUppl));

builder.Services.AddHealthChecks()
    .AddNpgSql(sp => sp.GetRequiredService<NpgsqlDataSource>(), tags: ["ready"]);
builder.Services.AddProblemDetails();
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<JejakAudit>();

var kcAdmin = new KeycloakPentadbiranOptions();
builder.Configuration.GetSection("Keycloak").Bind(kcAdmin);
builder.Services.AddSingleton(kcAdmin);
builder.Services.AddSingleton<TokenPentadbirKeycloak>();
builder.Services.AddExceptionHandler<RalatKeycloakHandler>();
builder.Services.AddHttpClient<IPengurusanPengguna, KeycloakPengurusanPengguna>(c => c.Timeout = TimeSpan.FromSeconds(10));

// Telematik Berpusat (SF-TB): REST pull from providers and MQTT ingestion run as background services.
builder.Services.AddHttpClient<PenarikTelematik>(c => c.Timeout = TimeSpan.FromSeconds(30));
builder.Services.AddHostedService<PerkhidmatanTarik>();
var mqtt = new TetapanMqtt();
builder.Configuration.GetSection("Mqtt").Bind(mqtt);
builder.Services.AddSingleton(mqtt);
builder.Services.AddSingleton<PelangganMqtt>();
builder.Services.AddHostedService(sp => sp.GetRequiredService<PelangganMqtt>());

var app = builder.Build();

if (app.Configuration.GetValue("Database:MigrateOnStartup", false))
{
    PenghijrahanPangkalanData.Jalankan(connectionString, app.Logger);
}

app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseAuthentication();
app.UseAuthorization();

app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false }).AllowAnonymous();
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = c => c.Tags.Contains("ready") }).AllowAnonymous();

app.MapGet("/api/saya", (ClaimsPrincipal user) => new
{
    nama = user.Identity?.Name,
    peranan = user.SenaraiPeranan(),
    syarikatId = user.SyarikatId(),
});

var pentadbiran = app.MapGroup("/api/pentadbiran").RequireAuthorization(Polisi.Pentadbiran).WithTags("Pentadbiran");
pentadbiran.MapGet("/ping", () => new { ok = true });
pentadbiran.MapPengguna();
pentadbiran.MapRujukan();
pentadbiran.MapStatus();
pentadbiran.MapPentadbiranTelematik();
app.MapKodRujukan(pentadbiran);

// Display settings every signed-in screen may need (e.g. how often to refresh itself).
app.MapGet("/api/rujukan/paparan", async (NpgsqlDataSource db, CancellationToken ct) =>
{
    await using var conn = await db.OpenConnectionAsync(ct);
    var p = await ParameterSistem.BacaAsync(conn, ct);
    return new { selangMuatSemulaSaat = p.GetValueOrDefault(KunciParameter.SelangMuatSemulaSaat, 30) };
}).WithTags("Rujukan");

app.MapTelematik();
app.MapPapanPemuka();

app.Run();

public partial class Program;

internal sealed class DateTimeOffsetHandler : SqlMapper.TypeHandler<DateTimeOffset>
{
    public override void SetValue(System.Data.IDbDataParameter parameter, DateTimeOffset value) => parameter.Value = value.UtcDateTime;
    public override DateTimeOffset Parse(object value) => value switch
    {
        DateTime dt => new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc)),
        DateTimeOffset dto => dto,
        _ => throw new InvalidCastException($"Cannot convert {value.GetType()} to DateTimeOffset"),
    };
}
