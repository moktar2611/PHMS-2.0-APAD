using System.Security.Claims;
using System.Threading.RateLimiting;
using Dapper;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Npgsql;
using Pmhs.Api;
using Pmhs.Api.AplikasiPemandu;
using Pmhs.Api.Auth;
using Pmhs.Api.Barangan;
using Pmhs.Api.Bas;
using Pmhs.Api.Dana;
using Pmhs.Api.Ehailing;
using Pmhs.Api.Integrasi;
using Pmhs.Api.Karbon;
using Pmhs.Api.Migrations;
using Pmhs.Api.PapanPemuka;
using Pmhs.Api.Pelancongan;
using Pmhs.Api.Pemandu;
using Pmhs.Api.PembantuAi;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.Perancang;
using Pmhs.Api.Perancang.Gtfs;
using Pmhs.Api.PetaLangsung;
using Pmhs.Api.PetiNotifikasi;
using Pmhs.Api.Sistem;
using Pmhs.Api.Teksi;
using Pmhs.Api.Telematik;

var builder = WebApplication.CreateBuilder(args);
KonfigurasiSelamat.Semak(builder.Configuration, builder.Environment);

// Which roles this process runs (web, pengambilan, kerja; default all), metrics/traces/logs, and job safety.
var perananProses = new PerananProses(builder.Configuration["Proses:Peranan"]);
builder.Services.AddSingleton(perananProses);
builder.AddTelemetriPmhs("pmhs-api", perananProses.ToString());
// A job that still throws despite PencatatKerja must not stop the API (the .NET default is to stop the host).
builder.Services.Configure<HostOptions>(o => o.BackgroundServiceExceptionBehavior = BackgroundServiceExceptionBehavior.Ignore);
builder.Services.AddSingleton<PencatatKerja>();

var connectionString = PenyulitanKp.TambahKunci(builder.Configuration.GetConnectionString("Pmhs")
    ?? throw new InvalidOperationException("ConnectionStrings:Pmhs is not set."), builder.Configuration);
// Npgsql's default pool (100) equals PostgreSQL's default max_connections, so one busy moment could take every connection
// and fail unrelated requests. Requests wait for a free connection instead; set "Maximum Pool Size" to change it.
if (!connectionString.Contains("Pool Size", StringComparison.OrdinalIgnoreCase))
    connectionString = new NpgsqlConnectionStringBuilder(connectionString) { MaxPoolSize = 50 }.ConnectionString;

// Deployment step (Helm pre-upgrade Job): apply database migrations and exit, so API pods start with
// Database:MigrateOnStartup=false and several replicas never race to migrate.
if (args.Contains("--migrasi-sahaja"))
{
    using var lf = LoggerFactory.Create(l => l.AddSimpleConsole());
    PenghijrahanPangkalanData.Jalankan(connectionString, lf.CreateLogger("Migrasi"));
    return;
}

builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
// Row-level security (V0023): operators' requests use company-limited connections (KeselamatanBaris:Aktif).
builder.Services.AddSingleton(sp => new SumberDataSyarikat(connectionString, builder.Configuration, sp.GetRequiredService<ILogger<SumberDataSyarikat>>()));
SqlMapper.AddTypeHandler(new DateTimeOffsetHandler());
SqlMapper.AddTypeHandler(new DateOnlyHandler());
SqlMapper.AddTypeHandler(new TimeOnlyHandler());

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
        // The driver app is a public client anyone can sign in through. Its tokens may only act as a driver, whoever signs in,
        // so a staff account used in the app (or a token taken from a phone) cannot reach officer or admin endpoints.
        var klienPemandu = kc["KlienAplikasiPemandu"] ?? "pmhs-aplikasi-pemandu";
        o.Events = new JwtBearerEvents
        {
            OnTokenValidated = c =>
            {
                if (c.Principal?.FindFirstValue("azp") == klienPemandu && c.Principal.Identity is ClaimsIdentity id)
                {
                    foreach (var r in id.FindAll("roles").Where(r => r.Value != Peranan.Pemandu).ToList()) id.RemoveClaim(r);
                    foreach (var s in id.FindAll(PenggunaSemasa.SyarikatIdClaim).ToList()) id.RemoveClaim(s);
                }
                return Task.CompletedTask;
            },
        };
    });

builder.Services.AddAuthorizationBuilder()
    .SetFallbackPolicy(new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
    .AddPolicy(Polisi.Pentadbiran, p => p.RequireRole(Peranan.PentadbirSistem))
    .AddPolicy(Polisi.PemantauanTelematik, p => p.RequireRole(
        Peranan.PentadbirSistem, Peranan.PegawaiBppp, Peranan.PegawaiBat, Peranan.PegawaiUppl, Peranan.PengendaliSyarikat))
    .AddPolicy(Polisi.HantarTelematik, p => p.RequireRole(Peranan.SistemTelematik))
    .AddPolicy(Polisi.BukaRakaman, p => p.RequireRole(Peranan.PentadbirSistem, Peranan.PegawaiBppp, Peranan.PegawaiUppl))
    .AddPolicy(Polisi.LihatPemandu, p => p.RequireRole(Peranan.PentadbirSistem, Peranan.PegawaiBppp, Peranan.PegawaiBat, Peranan.PegawaiUppl))
    .AddPolicy(Polisi.UrusPemandu, p => p.RequireRole(Peranan.PentadbirSistem))
    .AddPolicy(Polisi.Pengendali, p => p.RequireRole(Peranan.PengendaliSyarikat).RequireClaim(PenggunaSemasa.SyarikatIdClaim))
    .AddPolicy(Polisi.UrusPenugasan, p => p.RequireAssertion(c =>
        c.User.IsInRole(Peranan.PentadbirSistem) || (c.User.IsInRole(Peranan.PengendaliSyarikat) && c.User.SyarikatId() is not null)))
    .AddPolicy(Polisi.UrusAduan, p => p.RequireRole(Peranan.PentadbirSistem, Peranan.PegawaiBppp, Peranan.PegawaiUppl))
    .AddPolicy(Polisi.SistemAgensi, p => p.RequireRole(Peranan.SistemAgensi))
    .AddPolicy(Polisi.UrusHentian, p => p.RequireRole(Peranan.PentadbirSistem, Peranan.PegawaiBppp))
    .AddPolicy(Polisi.UrusOperasi, p => p.RequireAssertion(c =>
        c.User.IsInRole(Peranan.PentadbirSistem) || c.User.IsInRole(Peranan.PegawaiBppp)
        || (c.User.IsInRole(Peranan.PengendaliSyarikat) && c.User.SyarikatId() is not null)))
    .AddPolicy(Polisi.UrusDana, p => p.RequireRole(Peranan.PentadbirSistem, Peranan.PegawaiBppp))
    .AddPolicy(Polisi.TuntutanDana, p => p.RequireAssertion(c =>
        c.User.IsInRole(Peranan.PentadbirSistem) || c.User.IsInRole(Peranan.PegawaiBppp)
        || (c.User.IsInRole(Peranan.PengendaliSyarikat) && c.User.SyarikatId() is not null)))
    .AddPolicy(Polisi.UrusPelancongan, p => p.RequireRole(Peranan.PentadbirSistem, Peranan.PegawaiBppp))
    .AddPolicy(Polisi.UrusTeksi, p => p.RequireRole(Peranan.PentadbirSistem, Peranan.PegawaiBppp))
    .AddPolicy(Polisi.HantarEhailing, p => p.RequireRole(Peranan.SistemEhailing))
    .AddPolicy(Polisi.AplikasiPemandu, p => p.RequireRole(Peranan.Pemandu))
    .AddPolicy(Polisi.UrusKarbon, p => p.RequireRole(Peranan.PentadbirSistem, Peranan.PegawaiBppp))
    .AddPolicy(Polisi.UrusKreditKarbon, p => p.RequireAssertion(c =>
        c.User.IsInRole(Peranan.PentadbirSistem) || c.User.IsInRole(Peranan.PegawaiBppp)
        || (c.User.IsInRole(Peranan.PengendaliSyarikat) && c.User.SyarikatId() is not null)));

// Behind the ingress / Kong: take the client address and scheme from X-Forwarded-* so the audit trail, export log and
// per-IP limits see the real caller (security review open item 5). Off unless ProksiTerbalik:Aktif; only the listed
// proxies or networks are trusted.
builder.Services.Configure<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>(o => KonfigurasiSelamat.ProksiDipercayai(o, builder.Configuration));

builder.Services.AddHealthChecks()
    .AddNpgSql(sp => sp.GetRequiredService<NpgsqlDataSource>(), tags: ["ready"]);
builder.Services.AddProblemDetails();
builder.Services.ConfigureHttpJsonOptions(o => o.SerializerOptions.Converters.Add(new PengesahanInput.RentetanTanpaNul()));
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<JejakAudit>();

var kcAdmin = new KeycloakPentadbiranOptions();
builder.Configuration.GetSection("Keycloak").Bind(kcAdmin);
builder.Services.AddSingleton(kcAdmin);
builder.Services.AddSingleton<TokenPentadbirKeycloak>();
builder.Services.AddExceptionHandler<RalatPermintaanHandler>();
builder.Services.AddExceptionHandler<RalatKeycloakHandler>();
builder.Services.AddHttpClient<IPengurusanPengguna, KeycloakPengurusanPengguna>()
    .DenganKetahanan(cubaan: TimeSpan.FromSeconds(10), jumlah: TimeSpan.FromSeconds(25));

// Telematik Berpusat (SF-TB): REST pull from providers and MQTT ingestion run as background services.
builder.Services.AddHttpClient<PenarikTelematik>()
    .DenganKetahanan(cubaan: TimeSpan.FromSeconds(30), jumlah: TimeSpan.FromSeconds(75));
builder.Services.AddKerjaLatar<PerkhidmatanTarik>(perananProses, PerananProses.Pengambilan);
var mqtt = new TetapanMqtt();
builder.Configuration.GetSection("Mqtt").Bind(mqtt);
builder.Services.AddSingleton(mqtt);
builder.Services.AddSingleton<PelangganMqtt>();
builder.Services.AddKerjaLatarTunggal<PelangganMqtt>(perananProses, PerananProses.Pengambilan);

// Pangkalan Data Pemandu (SF-PDP) and agency connectors (SF-API). Only stubs exist until APAD obtains agency specs.
var integrasi = new TetapanIntegrasi();
builder.Configuration.GetSection("Integrasi").Bind(integrasi);
builder.Services.AddSingleton(integrasi);
builder.Services.AddSingleton<PencatatIntegrasi>();
builder.Services.AddSingleton<IMySikap, StubMySikap>();
builder.Services.AddSingleton<IPdrm, StubPdrm>();
builder.Services.AddSingleton<IAadk, StubAadk>();
builder.Services.AddSingleton<IGerbangBayaran, StubGerbangBayaran>();
builder.Services.AddSingleton<ISambunganAgensi>(sp => sp.GetRequiredService<IMySikap>());
builder.Services.AddSingleton<ISambunganAgensi>(sp => sp.GetRequiredService<IPdrm>());
builder.Services.AddSingleton<ISambunganAgensi>(sp => sp.GetRequiredService<IAadk>());
builder.Services.AddSingleton<ISambunganAgensi>(sp => sp.GetRequiredService<IGerbangBayaran>());
builder.Services.AddScoped<RepositoriPemandu>();

// Mod Bas (SF-BAS) and Mod Barangan (SF-BRG): trip generation and evaluation, delivery ETA, document checks.
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<PenilaiOperasi>();
builder.Services.AddKerjaLatar<PerkhidmatanOperasi>(perananProses, PerananProses.Kerja);
builder.Services.AddSingleton<IPuspakom, StubPuspakom>();
builder.Services.AddSingleton<ISambunganAgensi>(sp => sp.GetRequiredService<IPuspakom>());

// Mod Pelancongan (SF-PEL): MOTAC TOBTAB licence connector (STUB) and the daily licence refresh.
builder.Services.AddSingleton<IMotac, StubMotac>();
builder.Services.AddSingleton<ISambunganAgensi>(sp => sp.GetRequiredService<IMotac>());
builder.Services.AddSingleton<PenyemakTobtab>();
builder.Services.AddKerjaLatar<PerkhidmatanTobtab>(perananProses, PerananProses.Kerja);

// Driver app (SF-MOB): reward points and "trip without checklist" alerts.
builder.Services.AddSingleton<PenilaiAplikasi>();
builder.Services.AddKerjaLatar<PerkhidmatanAplikasi>(perananProses, PerananProses.Kerja);

// In-app notifications: events come from database triggers (V0011); this job adds expiry reminders and clears old rows.
builder.Services.AddSingleton<PenyemakLuput>();
builder.Services.AddKerjaLatar<PerkhidmatanNotifikasi>(perananProses, PerananProses.Kerja);
// E-mail channel for notification rules marked "E-mel" (SMTP in section Emel; off when Emel:Hos is empty).
var emel = new TetapanEmel();
builder.Configuration.GetSection("Emel").Bind(emel);
builder.Services.AddSingleton(emel);
builder.Services.AddSingleton<IPosEmel, PosEmelSmtp>();
builder.Services.AddScoped<PenghantarEmel>();
builder.Services.AddKerjaLatar<PerkhidmatanEmel>(perananProses, PerananProses.Kerja);

// Push notifications to the mobile apps through Firebase Cloud Messaging (section Push:Fcm; off when not set).
var push = new TetapanPush();
builder.Configuration.GetSection("Push:Fcm").Bind(push);
builder.Services.AddSingleton(push);
builder.Services.AddHttpClient<IPosPush, PosPushFcm>().DenganKetahanan(cubaan: TimeSpan.FromSeconds(10), jumlah: TimeSpan.FromSeconds(25));
builder.Services.AddScoped<PenghantarPush>();
builder.Services.AddKerjaLatar<PerkhidmatanPush>(perananProses, PerananProses.Kerja);

// Weekly summary for APAD and each operator (ringkasan.* parameters), delivered as notifications (bell + e-mail).
builder.Services.AddSingleton<PenjanaRingkasan>();
builder.Services.AddKerjaLatar<PerkhidmatanRingkasan>(perananProses, PerananProses.Kerja);

// Agency data for drivers never checked yet (bulk import / PMHS 1.0 migration), a few per cycle (import.* parameters).
builder.Services.AddScoped<PenyegarAgensiBaharu>();
builder.Services.AddKerjaLatar<PerkhidmatanSegarAgensi>(perananProses, PerananProses.Kerja);

// Driver-level fatigue across every vehicle a driver is assigned to (keletihan.* parameters).
builder.Services.AddScoped<PenyemakKeletihanPemandu>();
builder.Services.AddKerjaLatar<PerkhidmatanKeletihanPemandu>(perananProses, PerananProses.Kerja);

// Journey Planner for every mode: imported GTFS timetables (rail, Rapid bus, ferry), cached in memory, refreshed daily.
builder.Services.AddSingleton<RangkaianGtfs>();
builder.Services.AddHttpClient<PemuatGtfs>()
    .DenganKetahanan(cubaan: TimeSpan.FromMinutes(5), jumlah: TimeSpan.FromMinutes(11), ulangMaks: 1);
builder.Services.AddKerjaLatar<PerkhidmatanGtfs>(perananProses, PerananProses.Kerja);
// Peta Penjejakan Langsung: pushes new fixes and alerts to open live-map streams (SSE).
builder.Services.AddSingleton<PenyiarLangsung>();
builder.Services.AddKerjaLatarTunggal<PenyiarLangsung>(perananProses, PerananProses.Web);
// Pembantu AI: on-premise open-source LLM behind an OpenAI-compatible API (vLLM in production, Ollama in development).
// Per-call timeouts come from llm.tamat_masa_saat, so the HttpClient itself does not time out.
var llm = new TetapanLlm();
builder.Configuration.GetSection("Llm").Bind(llm);
builder.Services.AddSingleton(llm);
builder.Services.AddHttpClient<IKlienLlm, KlienLlm>(c => c.Timeout = Timeout.InfiniteTimeSpan);
builder.Services.AddSingleton<PengawalAi>();
builder.Services.AddSingleton<PengesahBukti>(); // proof-of-work anti-robot check on public forms (captcha.*)
builder.Services.AddSingleton<PengawalAwam>(); // public chatbot "Tanya APAD": visitor limits and concurrent answers
builder.Services.AddKerjaLatar<PerkhidmatanPembantuAi>(perananProses, PerananProses.Kerja);

// Pelepasan & kredit karbon: daily distance and emission per registered vehicle from the GPS fixes (V0016).
builder.Services.AddSingleton<PengiraKarbon>();
builder.Services.AddKerjaLatar<PerkhidmatanKarbon>(perananProses, PerananProses.Kerja);

// Retention settings (group "simpan"), applied every 6 hours.
builder.Services.AddSingleton<PengekalanData>();
builder.Services.AddKerjaLatar<PerkhidmatanPengekalan>(perananProses, PerananProses.Kerja);

var hadAwam = builder.Configuration.GetValue("Awam:HadPermintaanSeminit", 30);
var percayaIpPortal = builder.Configuration.GetValue("Awam:PercayaPengepalaIpPortal", false);
var hadJp = builder.Configuration.GetValue("Awam:HadJpSeminit", 120);
var hadLuaran = builder.Configuration.GetValue("Integrasi:HadLuaranSeminit", 120);
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    // Public portal: per client IP. Pmhs.Web passes the visitor's IP in X-Pmhs-Ip-Awam; it is trusted only when
    // Awam:PercayaPengepalaIpPortal is on, i.e. when the API is reachable from the portal (and Kong) only.
    o.AddPolicy(AwamEndpoints.PolisiHadKadar, ctx => RateLimitPartition.GetFixedWindowLimiter(
        (percayaIpPortal ? ctx.Request.Headers["X-Pmhs-Ip-Awam"].FirstOrDefault() : null) ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "tiada",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = hadAwam, Window = TimeSpan.FromMinutes(1) }));
    // Journey Planner open API: the public app refreshes departure boards, so it gets its own, larger budget per client IP.
    o.AddPolicy(JpEndpoints.PolisiHadKadar, ctx => RateLimitPartition.GetFixedWindowLimiter(
        (percayaIpPortal ? ctx.Request.Headers["X-Pmhs-Ip-Awam"].FirstOrDefault() : null) ?? ctx.Connection.RemoteIpAddress?.ToString() ?? "tiada",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = hadJp, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy(LuaranEndpoints.PolisiHadKadar, ctx => RateLimitPartition.GetFixedWindowLimiter(
        ctx.User.FindFirstValue("azp") ?? ctx.User.Identity?.Name ?? "tiada",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = hadLuaran, Window = TimeSpan.FromMinutes(1) }));
});
// The documents are read by partners' tools (operators, e-hailing platforms), so the format stays OpenAPI 3.1; .NET 11
// would otherwise switch them to 3.2, which many code generators do not read yet.
static void TetapanOpenApi(Microsoft.AspNetCore.OpenApi.OpenApiOptions o, string dokumen)
{
    o.OpenApiVersion = Microsoft.OpenApi.OpenApiSpecVersion.OpenApi3_1;
    o.ShouldInclude = d => d.GroupName == dokumen;
}
builder.Services.AddOpenApi(LuaranEndpoints.NamaDokumen, o => TetapanOpenApi(o, LuaranEndpoints.NamaDokumen));
builder.Services.AddOpenApi(JpEndpoints.NamaDokumen, o => TetapanOpenApi(o, JpEndpoints.NamaDokumen));
builder.Services.AddOpenApi(EhailingEndpoints.NamaDokumen, o => TetapanOpenApi(o, EhailingEndpoints.NamaDokumen));

var app = builder.Build();

if (app.Configuration.GetValue("Database:MigrateOnStartup", false))
{
    PenghijrahanPangkalanData.Jalankan(connectionString, app.Logger);
}

if (app.Configuration.GetValue("ProksiTerbalik:Aktif", false)) app.UseForwardedHeaders();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.GunaPengesahanInput();
app.Use((ctx, next) =>
{
    ctx.Response.Headers.XContentTypeOptions = "nosniff";
    ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
    return next(ctx);
});
app.UseAuthentication();
app.GunaKeselamatanBaris();
app.UseAuthorization();
app.UseRateLimiter();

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
pentadbiran.MapImportPukal();
// Send this week's summary now (admin "Hantar sekarang"); the weekly key still stops duplicates.
pentadbiran.MapPost("/ringkasan/hantar", async (PenjanaRingkasan p, TimeProvider masa, CancellationToken ct) =>
    TypedResults.Ok(new { dicipta = await p.JalankanAsync(masa.GetUtcNow(), true, ct) }));
pentadbiran.MapStatus();
pentadbiran.MapCutiUmum();
pentadbiran.MapPentadbiranTelematik();
pentadbiran.MapPentadbiranPdp();
pentadbiran.MapPentadbiranKawasan();
app.MapKodRujukan(pentadbiran);
app.MapMaklumatAwam(pentadbiran);
app.MapNotifikasi(pentadbiran);
pentadbiran.MapPentadbiranAi();
pentadbiran.MapPentadbiranChatbotAwam();

// Display settings every signed-in screen may need (e.g. how often to refresh itself).
app.MapGet("/api/rujukan/paparan", async (NpgsqlDataSource db, CancellationToken ct) =>
{
    await using var conn = await db.OpenConnectionAsync(ct);
    var p = await ParameterSistem.BacaAsync(conn, ct);
    return new { selangMuatSemulaSaat = p.GetValueOrDefault(KunciParameter.SelangMuatSemulaSaat, 30) };
}).WithTags("Rujukan");

// Permit categories (read-only) for the bus/goods screens that officers and operators use. Editing stays under /api/pentadbiran.
app.MapGet("/api/rujukan/kategori-permit", RujukanEndpoints.SenaraiKategoriPermit)
    .RequireAuthorization(Polisi.PemantauanTelematik).WithTags("Rujukan");

app.MapTelematik();
app.MapPapanPemuka();
app.MapPetaLangsung();
app.MapPemandu();
app.MapPengendali();
app.MapAduan();
app.MapAwam();
app.MapLuaran();
app.MapBas();
app.MapGtfs();
app.MapBarangan();
app.MapDana();
app.MapPelancongan();
app.MapTeksi();
app.MapEhailing();
app.MapJp();
app.MapRangkaianJp();
app.MapAplikasiPemandu();
app.MapPengurusanAplikasi();
app.MapPembantuAi();
app.MapChatbotAwam();
app.MapKarbon(pentadbiran);
app.MapPeranti();
app.MapEksport(pentadbiran);
app.MapKualitiData();
app.MapCarian();
app.MapOpenApi("/api/openapi/{documentName}.json").AllowAnonymous();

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

internal sealed class DateOnlyHandler : SqlMapper.TypeHandler<DateOnly>
{
    public override void SetValue(System.Data.IDbDataParameter parameter, DateOnly value)
    {
        parameter.DbType = System.Data.DbType.Date;
        parameter.Value = value;
    }

    public override DateOnly Parse(object value) => value switch
    {
        DateOnly d => d,
        DateTime dt => DateOnly.FromDateTime(dt),
        _ => throw new InvalidCastException($"Cannot convert {value.GetType()} to DateOnly"),
    };
}

internal sealed class TimeOnlyHandler : SqlMapper.TypeHandler<TimeOnly>
{
    public override void SetValue(System.Data.IDbDataParameter parameter, TimeOnly value)
    {
        parameter.DbType = System.Data.DbType.Time;
        parameter.Value = value;
    }

    public override TimeOnly Parse(object value) => value switch
    {
        TimeOnly t => t,
        TimeSpan ts => TimeOnly.FromTimeSpan(ts),
        _ => throw new InvalidCastException($"Cannot convert {value.GetType()} to TimeOnly"),
    };
}
