using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Caching.Memory;
using Pmhs.Web;
using Pmhs.Web.Components;

var builder = WebApplication.CreateBuilder(args);
builder.AddTelemetriPmhs();

// Outside Development, refuse the repository's dev-only values (see Pmhs.Api KonfigurasiSelamat for the same rule).
if (!builder.Environment.IsDevelopment() && !builder.Configuration.GetValue("Keselamatan:BenarkanNilaiDev", false))
{
    var masalah = builder.Configuration.AsEnumerable()
        .Where(kv => kv.Value is { } v && (v.Contains("dev-secret", StringComparison.OrdinalIgnoreCase) || v.Contains("dev-only", StringComparison.OrdinalIgnoreCase)))
        .Select(kv => $"{kv.Key} masih nilai pembangunan.").ToList();
    if (!builder.Configuration.GetValue("Keycloak:RequireHttpsMetadata", true)) masalah.Add("Keycloak:RequireHttpsMetadata mesti true.");
    if (masalah.Count > 0) throw new InvalidOperationException("Konfigurasi tidak selamat:\n - " + string.Join("\n - ", masalah));
}

// Behind the MyGovCloud load balancer / Kong, TLS ends before the portal: trust X-Forwarded-Proto/For from the configured proxies
// so OIDC redirect URIs are https and audit sees the visitor's IP. Off unless ProksiTerbalik:Aktif.
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.ForwardLimit = 1;
    foreach (var ip in builder.Configuration.GetSection("ProksiTerbalik:AlamatDipercayai").Get<string[]>() ?? [])
    {
        o.KnownProxies.Add(System.Net.IPAddress.Parse(ip));
    }
    // CIDR ranges, e.g. the Kubernetes pod network where the ingress controller runs.
    foreach (var cidr in builder.Configuration.GetSection("ProksiTerbalik:RangkaianDipercayai").Get<string[]>() ?? [])
    {
        o.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(cidr));
    }
});

builder.Services.AddRazorComponents();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddHttpContextAccessor();

builder.Services
    .AddAuthentication(o =>
    {
        o.DefaultScheme = CookieAuthenticationDefaults.AuthenticationScheme;
        o.DefaultChallengeScheme = OpenIdConnectDefaults.AuthenticationScheme;
    })
    .AddCookie(o =>
    {
        o.Cookie.Name = "pmhs.auth";
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.Cookie.HttpOnly = true;
        // Signed in but without the role: 403 at the same address (see NotFound.razor), not a redirect to a page that does not exist.
        o.Events.OnRedirectToAccessDenied = ctx =>
        {
            ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            return Task.CompletedTask;
        };
        o.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
        o.ExpireTimeSpan = TimeSpan.FromMinutes(30); // matches Keycloak ssoSessionIdleTimeout
        o.SlidingExpiration = true;
        // Renews the 5-minute API token with the refresh token and signs out idle sessions (see PembaharuiSesi).
        o.Events.OnValidatePrincipal = PembaharuiSesi.SemakAsync;
    })
    .AddOpenIdConnect(o =>
    {
        var kc = builder.Configuration.GetSection("Keycloak");
        o.Authority = kc["Authority"];
        o.ClientId = kc["ClientId"];
        o.ClientSecret = kc["ClientSecret"];
        o.RequireHttpsMetadata = kc.GetValue("RequireHttpsMetadata", true);
        o.ResponseType = "code";
        o.UsePkce = true;
        o.SaveTokens = true;
        o.GetClaimsFromUserInfoEndpoint = false;
        o.MapInboundClaims = false;
        o.Scope.Clear();
        o.Scope.Add("openid");
        o.Scope.Add("profile");
        o.Scope.Add("email");
        o.TokenValidationParameters.NameClaimType = "preferred_username";
        o.TokenValidationParameters.RoleClaimType = "roles";
    });
builder.Services.AddAuthorization();

builder.Services.AddMemoryCache();
builder.Services.AddScoped<LabelKod>();
builder.Services.AddScoped<Bahasa>();
builder.Services.AddScoped<MaklumatAwamCache>();
builder.Services.AddScoped<RujukanJpCache>();
builder.Services.AddTransient<AccessTokenHandler>();
builder.Services.AddHttpClient(nameof(PembaharuiSesi), c => c.Timeout = TimeSpan.FromSeconds(10));
builder.Services.AddHttpClient<PmhsApiClient>(c =>
        c.BaseAddress = new Uri(builder.Configuration["PmhsApi:BaseUrl"] ?? throw new InvalidOperationException("PmhsApi:BaseUrl is not set.")))
    .AddHttpMessageHandler<AccessTokenHandler>();
// Live map stream (Server-Sent Events) relayed from the API: no overall timeout, the API ends it when the token expires.
builder.Services.AddHttpClient(PetaLangsungProksi.NamaKlien, c =>
    {
        c.BaseAddress = new Uri(builder.Configuration["PmhsApi:BaseUrl"]!);
        c.Timeout = Timeout.InfiniteTimeSpan;
    })
    .AddHttpMessageHandler<AccessTokenHandler>();
// Pembantu AI: model calls may run past the usual 100 s on CPU-only servers; the API's llm.tamat_masa_saat limits them instead.
builder.Services.AddHttpClient<PmhsAiClient>(c =>
    {
        c.BaseAddress = new Uri(builder.Configuration["PmhsApi:BaseUrl"]!);
        c.Timeout = Timeout.InfiniteTimeSpan;
    })
    .AddHttpMessageHandler<AccessTokenHandler>();

var app = builder.Build();

// The user's language for static helpers; first, so error pages rendered by the exception handler get it as well.
app.Use((ctx, next) =>
{
    Bahasa.Tetapkan(ctx);
    return next(ctx);
});

if (app.Configuration.GetValue("ProksiTerbalik:Aktif", false))
{
    app.UseForwardedHeaders();
}

// Browser hardening, including a full Content-Security-Policy (DasarKandungan).
var csp = DasarKandungan.Bina(app.Configuration);
var cspNamaPengepala = app.Configuration.GetValue("Keselamatan:CspLaporSahaja", false) ? "Content-Security-Policy-Report-Only" : "Content-Security-Policy";
app.Use((ctx, next) =>
{
    var h = ctx.Response.Headers;
    h.XContentTypeOptions = "nosniff";
    h.XFrameOptions = "DENY";
    h["Referrer-Policy"] = "strict-origin-when-cross-origin";
    h["Permissions-Policy"] = "camera=(), microphone=(), payment=(), usb=()";
    h[cspNamaPengepala] = csp;
    return next(ctx);
});

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler(new ExceptionHandlerOptions
    {
        ExceptionHandlingPath = "/Error",
        CreateScopeForErrors = true,
        // An API refusal the page did not handle keeps its meaning (busy, invalid value, gone) instead of a bare 500,
        // so /Error can tell the visitor what to do.
        StatusCodeSelector = KodStatusRalat.Pilih,
    });
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);
// Drop query values a page could not parse (e.g. ?halaman=abc) instead of failing the page.
app.GunaSemakanPertanyaan();

app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets();
// Self-hosted basemap: style at /peta/gaya.json, vector tiles under /peta-asas/ (see PetaAsas.cs).
app.MapPetaAsas();
app.MapRazorComponents<App>();

app.MapGet("/log-masuk", (string? returnUrl) =>
    TypedResults.Challenge(new AuthenticationProperties { RedirectUri = SafeLocal(returnUrl) }));

// JSON for the dashboard map script. Proxies the API with the signed-in user's token, so the same
// company filter applies; the browser never sees the access token.
app.MapGet("/papan-pemuka/data", async (string? syarikat, PmhsApiClient api, CancellationToken ct) =>
{
    var (status, body) = await api.PapanPemukaMentahAsync(syarikat, ct);
    return Results.Content(TerjemahanJson.Kini(body), "application/json", statusCode: (int)status);
}).RequireAuthorization();

// Telematik Berpusat map scripts: playback track, history track and geofence zones, same proxy rule as above.
app.MapGet("/telematik/data/rakaman/{id:long}", async (long id, PmhsApiClient api, CancellationToken ct) =>
{
    var (status, body) = await api.MentahAsync($"api/telematik/rakaman/{id}", ct);
    return Results.Content(TerjemahanJson.Kini(body), "application/json", statusCode: (int)status);
}).RequireAuthorization();

app.MapGet("/telematik/data/jejak", async (string no, string? dari, string? hingga, PmhsApiClient api, CancellationToken ct) =>
{
    var (status, body) = await api.MentahAsync("api/telematik/jejak" + PmhsApiClient.Pertanyaan(("no", no), ("dari", dari), ("hingga", hingga)), ct);
    return Results.Content(TerjemahanJson.Kini(body), "application/json", statusCode: (int)status);
}).RequireAuthorization();

app.MapGet("/telematik/data/zon", async (PmhsApiClient api, CancellationToken ct) =>
{
    var (status, body) = await api.MentahAsync("api/telematik/zon", ct);
    return Results.Content(body, "application/geo+json", statusCode: (int)status);
}).RequireAuthorization();

// Driver QR card image (SF-PDP). The API decides who may see it (APAD roles, or the driver's own operator).
app.MapGet("/pemandu/data/{id:guid}/kad-qr.svg", async (Guid id, PmhsApiClient api, CancellationToken ct) =>
{
    var (status, body) = await api.MentahAsync($"api/pemandu/{id}/kad-qr.svg", ct);
    return Results.Content(body, status == System.Net.HttpStatusCode.OK ? "image/svg+xml" : "text/plain", statusCode: (int)status);
}).RequireAuthorization();

// Mod Bas GTFS feeds, passed through with the signed-in user's token (the API serves them to anyone, rate-limited).
app.MapGet("/bas/data/gtfs.zip", async (string? syarikat, PmhsApiClient api, CancellationToken ct) =>
{
    var (status, body, _) = await api.BaitAsync("api/bas/gtfs.zip" + PmhsApiClient.Pertanyaan(("syarikat", syarikat)), ct);
    return status == System.Net.HttpStatusCode.OK
        ? Results.File(body, "application/zip", "pmhs-gtfs.zip")
        : Results.StatusCode((int)status);
}).RequireAuthorization();

app.MapGet("/bas/data/gtfs-rt/{suapan:regex(^(kedudukan-kenderaan|kemas-kini-perjalanan)$)}",
    async (string suapan, string? syarikat, string? format, PmhsApiClient api, CancellationToken ct) =>
{
    var (status, body, jenis) = await api.BaitAsync($"api/bas/gtfs-rt/{suapan}" + PmhsApiClient.Pertanyaan(("syarikat", syarikat), ("format", format)), ct);
    return status == System.Net.HttpStatusCode.OK
        ? Results.Bytes(body, jenis ?? "application/octet-stream")
        : Results.Content(System.Text.Encoding.UTF8.GetString(body), "text/plain", statusCode: (int)status);
}).RequireAuthorization();

// Carbon emission per vehicle as CSV, passed through with the signed-in user's token (operators get their own company only).
app.MapGet("/karbon/data/kenderaan.csv", async (string? bulan, string? syarikat, string? mod, string? tenaga, PmhsApiClient api, CancellationToken ct) =>
{
    var (status, body, _) = await api.BaitAsync("api/karbon/kenderaan.csv" + PmhsApiClient.Pertanyaan(("bulan", bulan), ("syarikat", syarikat), ("mod", mod), ("tenaga", tenaga)), ct);
    return status == System.Net.HttpStatusCode.OK
        ? Results.File(body, "text/csv; charset=utf-8", $"pelepasan-karbon-{bulan ?? "semasa"}.csv")
        : Results.StatusCode((int)status);
}).RequireAuthorization();

// Shared report export (CSV / Excel) for any list page: <EksportJadual Sumber="api/..."/>. Runs the same API query with the user's
// own token, so nobody can export more than they can see, and records the export in the export log.
app.MapGet("/eksport", async (string sumber, string? format, string? tajuk, HttpContext ctx, PmhsApiClient api, CancellationToken ct) =>
{
    if (!EksportJadual.SumberSah(sumber)) return Results.BadRequest();
    var f = string.Equals(format, "xlsx", StringComparison.OrdinalIgnoreCase) ? "XLSX" : "CSV";
    var t = string.IsNullOrWhiteSpace(tajuk) ? Bahasa.Kini("Laporan PMHS") : tajuk.Trim()[..Math.Min(tajuk.Trim().Length, 200)];
    var (status, jadual) = await EksportJadual.BacaAsync(api, sumber, await api.BarisMaksEksportAsync(ct), ct);
    if (jadual is null) return Results.StatusCode((int)status);
    await api.LogEksportAsync(t, sumber, f, jadual.Baris.Count, ct);
    return f == "XLSX"
        ? Results.File(EksportJadual.Xlsx(jadual, t, ctx.User.Identity?.Name ?? ""), "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", EksportJadual.NamaFail(t, "xlsx"))
        : Results.File(EksportJadual.Csv(jadual), "text/csv; charset=utf-8", EksportJadual.NamaFail(t, "csv"));
}).RequireAuthorization();

// Fund claim lines as CSV (SF-DANA), passed through with the signed-in user's token.
app.MapGet("/dana/data/tuntutan/{id:long}.csv", async (long id, PmhsApiClient api, CancellationToken ct) =>
{
    var (status, body, _) = await api.BaitAsync($"api/dana/tuntutan/{id}/csv", ct);
    return status == System.Net.HttpStatusCode.OK
        ? Results.File(body, "text/csv; charset=utf-8", $"tuntutan-{id}.csv")
        : Results.StatusCode((int)status);
}).RequireAuthorization();

// GTFS import form on /bas/gtfs (multipart, antiforgery-checked). Redirects back with the result in the query string.
app.MapPost("/bas/data/gtfs/import", async (IFormFile fail, [Microsoft.AspNetCore.Mvc.FromForm] string? syarikat,
    [Microsoft.AspNetCore.Mvc.FromForm] string? kategori, PmhsApiClient api, CancellationToken ct) =>
{
    await using var aliran = fail.OpenReadStream();
    var h = await api.ImportGtfsAsync(aliran, fail.FileName, syarikat, kategori, ct);
    if (!h.Berjaya || h.Nilai is null)
    {
        return Results.Redirect("/bas/gtfs?mesej=" + Uri.EscapeDataString(Bahasa.KiniF("Import gagal: {0}", string.Join(" ", h.Ralat))));
    }
    var r = h.Nilai;
    var mesej = Bahasa.KiniF("Import selesai: {0} laluan, {1} jadual BOP, {2} hentian baharu ({3} sedia ada).", r.Laluan, r.Jadual, r.HentianBaharu, r.HentianSedia);
    var dilangkau = string.Join('|', r.Dilangkau.Take(20).Select(d => Bahasa.KiniD(d)));
    return Results.Redirect("/bas/gtfs" + PmhsApiClient.Pertanyaan(("mesej", mesej), ("dilangkau", dilangkau == "" ? null : dilangkau)));
}).RequireAuthorization(p => p.RequireRole(Label.UrusOperasi.Split(',')));

// Journey Planner GTFS feed import on /perancang/rangkaian: an uploaded zip, or (no file) a download from the feed's URL.
app.MapPost("/perancang/data/rangkaian/{id:int}/import", async (int id, HttpRequest req, PmhsApiClient api, CancellationToken ct) =>
{
    var borang = await req.ReadFormAsync(ct);
    var fail = borang.Files.GetFile("fail");
    HasilImportRangkaian h;
    if (fail is { Length: > 0 })
    {
        await using var aliran = fail.OpenReadStream();
        h = await api.ImportSuapanAsync(id, aliran, fail.FileName, ct);
    }
    else
    {
        h = await api.ImportSuapanAsync(id, null, null, ct);
    }
    var mesej = h.Berjaya
        ? (h.TiadaPerubahan ? Bahasa.KiniD(h.Mesej) : Bahasa.KiniF("Import berjaya: {0} hentian, {1} laluan, {2} perjalanan. {3}", h.Hentian, h.Laluan, h.Perjalanan, Bahasa.KiniD(h.Mesej)))
        : Bahasa.KiniF("Import gagal: {0}", Bahasa.KiniD(h.Mesej));
    return Results.Redirect("/perancang/rangkaian?mesej=" + Uri.EscapeDataString(mesej));
}).RequireAuthorization(p => p.RequireRole(Label.UrusHentian.Split(',')))
  .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(1L << 30))
  .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestFormLimitsAttribute { MultipartBodyLengthLimit = 1L << 30 });

// States/districts GeoJSON import on /teksi/kawasan (multipart, antiforgery-checked), passed to the API as JSON.
app.MapPost("/teksi/data/kawasan/import", async (IFormFile fail, [Microsoft.AspNetCore.Mvc.FromForm] string? sumber, PmhsApiClient api, CancellationToken ct) =>
{
    await using var aliran = fail.OpenReadStream();
    var h = await api.ImportKawasanAsync(aliran, string.IsNullOrWhiteSpace(sumber) ? null : sumber.Trim(), ct);
    var mesej = h.Berjaya && h.Nilai is { } r ? Bahasa.KiniF("Import selesai: {0} negeri, {1} daerah.", r.Negeri, r.Daerah) : Bahasa.KiniF("Import gagal: {0}", string.Join(" ", h.Ralat));
    return Results.Redirect("/teksi/kawasan?mesej=" + Uri.EscapeDataString(mesej));
}).RequireAuthorization(p => p.RequireRole(Label.PentadbirSistem));

// E-hailing trip routes as GeoJSON (Journey Planner export), passed through with the signed-in user's token.
app.MapGet("/ehailing/data/laluan.geojson", async (string? dari, string? hingga, PmhsApiClient api, CancellationToken ct) =>
{
    var (status, body, _) = await api.BaitAsync("api/ehailing/laluan.geojson" + PmhsApiClient.Pertanyaan(("dari", dari), ("hingga", hingga)), ct);
    return status == System.Net.HttpStatusCode.OK
        ? Results.File(body, "application/geo+json", $"laluan-ehailing-{dari ?? "hari-ini"}.geojson")
        : Results.StatusCode((int)status);
}).RequireAuthorization();

// Journey Planner location autofill for the public pages (anonymous; the API rate-limits per visitor IP).
app.MapGet("/perancang/data/cari", async (string? q, PmhsApiClient api, CancellationToken ct) =>
{
    var (status, body) = await api.MentahAsync("api/jp/v1/cari" + PmhsApiClient.Pertanyaan(("q", q)), ct);
    return Results.Content(TerjemahanJson.Kini(body), "application/json", statusCode: (int)status);
}).AllowAnonymous();

// Driver checklist signature image (driver app). The API limits company users to their own drivers.
app.MapGet("/aplikasi-pemandu/data/semakan/{id:long}/tandatangan.png", async (long id, PmhsApiClient api, CancellationToken ct) =>
{
    var (status, body, _) = await api.BaitAsync($"api/aplikasi-pemandu/urus/semakan/{id}/tandatangan.png", ct);
    return status == System.Net.HttpStatusCode.OK ? Results.File(body, "image/png") : Results.StatusCode((int)status);
}).RequireAuthorization();

// Peta penjejakan langsung: snapshot (also the polling fallback), live stream and vehicle details, with the user's token.
app.MapGet("/peta-langsung/data", async (PmhsApiClient api, CancellationToken ct) =>
{
    var (status, body) = await api.MentahAsync("api/peta-langsung", ct);
    return Results.Content(TerjemahanJson.Kini(body), "application/json", statusCode: (int)status);
}).RequireAuthorization();

app.MapGet("/peta-langsung/strim", PetaLangsungProksi.StrimAsync).RequireAuthorization();

app.MapGet("/peta-langsung/kenderaan/{no}", async (string no, PmhsApiClient api, CancellationToken ct) =>
{
    var (status, body) = await api.MentahAsync("api/peta-langsung/kenderaan/" + Uri.EscapeDataString(no), ct);
    return Results.Content(TerjemahanJson.Kini(body), "application/json", statusCode: (int)status);
}).RequireAuthorization();

// Live map tools: incident heatmap and GPX/KML track export (the API audits every export).
app.MapGet("/peta-langsung/haba", async (int? jam, string? jenis, PmhsApiClient api, CancellationToken ct) =>
{
    var (status, body) = await api.MentahAsync("api/peta-langsung/haba" + PmhsApiClient.Pertanyaan(("jam", jam?.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("jenis", jenis)), ct);
    return Results.Content(TerjemahanJson.Kini(body), "application/json", statusCode: (int)status);
}).RequireAuthorization();

app.MapGet("/peta-langsung/eksport", async (string no, string? dari, string? hingga, string? format, PmhsApiClient api, CancellationToken ct) =>
{
    var f = format == "kml" ? "kml" : "gpx";
    var (status, body, jenis) = await api.BaitAsync("api/peta-langsung/eksport" + PmhsApiClient.Pertanyaan(("no", no), ("dari", dari), ("hingga", hingga), ("format", f)), ct);
    if (status != System.Net.HttpStatusCode.OK) return Results.Content(System.Text.Encoding.UTF8.GetString(body), "application/json", statusCode: (int)status);
    var selamat = new string(no.Where(char.IsLetterOrDigit).ToArray());
    return Results.File(body, jenis ?? "application/octet-stream", $"jejak-{selamat}.{f}");
}).RequireAuthorization();

// Wall-screen mode: when Parameter sistem allows it (peta_langsung.kiosk_kekal_aktif), the page calls this every few
// minutes without X-Pmhs-Tinjau, so it counts as activity and the wall screen is not signed out by the idle timeout.
// Keycloak's maximum session length still ends the session. The custom header blocks cross-site posts (no CORS).
app.MapPost("/peta-langsung/kiosk-nadi", (HttpRequest req) =>
    req.Headers.ContainsKey("X-Pmhs-Kiosk") ? Results.NoContent() : Results.BadRequest()).RequireAuthorization();

// In-app notifications: the bell script polls this with the signed-in user's token (X-Pmhs-Tinjau marks it as a background
// poll, so it does not count as activity for the idle timeout).
app.MapGet("/notifikasi/data", async (int? had, PmhsApiClient api, CancellationToken ct) =>
{
    var (status, body) = await api.MentahAsync("api/notifikasi" + PmhsApiClient.Pertanyaan(("had", (had ?? 8).ToString(System.Globalization.CultureInfo.InvariantCulture))), ct);
    return Results.Content(TerjemahanJson.Kini(body), "application/json", statusCode: (int)status);
}).RequireAuthorization();

// Mark read from the bell. The custom header cannot be sent cross-site without a CORS preflight, which the portal refuses.
app.MapPost("/notifikasi/data/dibaca-semua", async (HttpRequest req, PmhsApiClient api, CancellationToken ct) =>
{
    if (!req.Headers.ContainsKey("X-Pmhs-Notifikasi")) return Results.BadRequest();
    var h = await api.TandaSemuaNotifikasiDibacaAsync(ct);
    return h.Berjaya ? Results.NoContent() : Results.StatusCode(502);
}).RequireAuthorization();

// Open a notification: mark it read, then go to its page (local paths only).
app.MapGet("/notifikasi/buka/{id:long}", async (long id, string? ke, PmhsApiClient api, CancellationToken ct) =>
{
    await api.TandaNotifikasiDibacaAsync(id, ct);
    return Results.LocalRedirect(string.IsNullOrEmpty(ke) ? "/notifikasi" : SafeLocal(ke));
}).RequireAuthorization();

// Pembantu AI chat: relays the API's event stream with the signed-in user's token. The custom header cannot be sent
// cross-site without a CORS preflight, which the portal refuses, so another site cannot post questions as the user.
app.MapPost("/pembantu-ai/data/sembang", async (HttpContext ctx, PmhsAiClient ai, CancellationToken ct) =>
{
    if (!ctx.Request.Headers.ContainsKey("X-Pmhs-Ai")) return Results.BadRequest();
    using var res = await ai.SembangStrimAsync(ctx.Request.Body, ct);
    ctx.Response.StatusCode = (int)res.StatusCode;
    ctx.Response.ContentType = res.Content.Headers.ContentType?.ToString() ?? "application/json";
    ctx.Response.Headers.CacheControl = "no-cache";
    ctx.Response.Headers["X-Accel-Buffering"] = "no";
    await using var aliran = await res.Content.ReadAsStreamAsync(ct);
    var penimbal = new byte[4096];
    int n;
    while ((n = await aliran.ReadAsync(penimbal, ct)) > 0)
    {
        await ctx.Response.Body.WriteAsync(penimbal.AsMemory(0, n), ct);
        await ctx.Response.Body.FlushAsync(ct);
    }
    return Results.Empty;
}).RequireAuthorization();

// Anti-robot challenge for the public complaint and rating forms (solved in the browser by js/cabaran.js).
app.MapGet("/awam/cabaran", async (HttpContext ctx, PmhsApiClient api, CancellationToken ct) =>
{
    var (status, body, jenis) = await api.BaitAsync("api/awam/cabaran", ct);
    ctx.Response.Headers.CacheControl = "no-store";
    return status == System.Net.HttpStatusCode.OK ? Results.Bytes(body, jenis ?? "application/json") : Results.StatusCode((int)status);
}).AllowAnonymous();

// Public chatbot (Tanya APAD): anonymous relays to the API, which applies the per-visitor limits using the visitor's IP
// (sent by AccessTokenHandler). The custom header needs a CORS preflight, which the portal refuses, so other sites cannot
// spend a visitor's question budget from their pages.
app.MapPost("/awam/sembang/data", async (HttpContext ctx, PmhsAiClient ai, CancellationToken ct) =>
{
    if (!ctx.Request.Headers.ContainsKey("X-Pmhs-Sembang")) return Results.BadRequest();
    using var res = await ai.SembangAwamStrimAsync(ctx.Request.Body, ct);
    ctx.Response.StatusCode = (int)res.StatusCode;
    ctx.Response.ContentType = res.Content.Headers.ContentType?.ToString() ?? "application/json";
    ctx.Response.Headers.CacheControl = "no-cache";
    ctx.Response.Headers["X-Accel-Buffering"] = "no";
    await using var aliran = await res.Content.ReadAsStreamAsync(ct);
    var penimbal = new byte[4096];
    int n;
    while ((n = await aliran.ReadAsync(penimbal, ct)) > 0)
    {
        await ctx.Response.Body.WriteAsync(penimbal.AsMemory(0, n), ct);
        await ctx.Response.Body.FlushAsync(ct);
    }
    return Results.Empty;
}).AllowAnonymous().DisableAntiforgery();

app.MapPost("/awam/sembang/maklum-balas", async (HttpContext ctx, PmhsAiClient ai, CancellationToken ct) =>
{
    if (!ctx.Request.Headers.ContainsKey("X-Pmhs-Sembang")) return Results.BadRequest();
    using var res = await ai.MaklumBalasAwamAsync(ctx.Request.Body, ct);
    return Results.StatusCode((int)res.StatusCode);
}).AllowAnonymous().DisableAntiforgery();

// Bulk CSV import (Pentadbiran > Import data): check first, keep the checked file in memory for 15 minutes, then import.
app.MapGet("/pentadbiran/data/import/{jenis}/templat.csv", async (string jenis, PmhsApiClient api, CancellationToken ct) =>
{
    if (!PmhsApiClient.JenisImport.Contains(jenis)) return Results.NotFound();
    var (status, body, _) = await api.BaitAsync($"api/pentadbiran/import/{jenis}/templat.csv", ct);
    return status == System.Net.HttpStatusCode.OK ? Results.File(body, "text/csv; charset=utf-8", $"templat-{jenis}.csv") : Results.StatusCode((int)status);
}).RequireAuthorization(p => p.RequireRole(Label.PentadbirSistem));

app.MapPost("/pentadbiran/data/import", async (IFormFile fail, [Microsoft.AspNetCore.Mvc.FromForm] string jenis, [Microsoft.AspNetCore.Mvc.FromForm] string? sedia,
    HttpContext ctx, PmhsApiClient api, Microsoft.Extensions.Caching.Memory.IMemoryCache cache, CancellationToken ct) =>
{
    if (!PmhsApiClient.JenisImport.Contains(jenis)) return Results.Redirect("/pentadbiran/import?mesej=" + Uri.EscapeDataString(Bahasa.Kini("Jenis data tidak sah.")));
    if (fail.Length > 20 * 1024 * 1024) return Results.Redirect("/pentadbiran/import?mesej=" + Uri.EscapeDataString(Bahasa.KiniD("Fail melebihi 20 MB.")));
    string teks;
    using (var baca = new StreamReader(fail.OpenReadStream(), System.Text.Encoding.UTF8, detectEncodingFromByteOrderMarks: true))
        teks = await baca.ReadToEndAsync(ct);
    var pilihan = sedia == "KEMASKINI" ? "KEMASKINI" : "LANGKAU";
    var h = await api.ImportPukalAsync(jenis, teks, semak: true, pilihan, ct);
    if (h.Nilai is null) return Results.Redirect("/pentadbiran/import?mesej=" + Uri.EscapeDataString(Bahasa.KiniF("Semakan gagal: {0}", string.Join(" ", h.Ralat))));
    var token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));
    cache.Set("import:" + token, new ImportTertunda(ctx.User.Identity?.Name ?? "", jenis, pilihan, Path.GetFileName(fail.FileName), teks, h.Nilai), TimeSpan.FromMinutes(15));
    return Results.Redirect("/pentadbiran/import?t=" + token);
}).RequireAuthorization(p => p.RequireRole(Label.PentadbirSistem))
  .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(21L * 1024 * 1024))
  .WithMetadata(new Microsoft.AspNetCore.Mvc.RequestFormLimitsAttribute { MultipartBodyLengthLimit = 21L * 1024 * 1024 });

app.MapPost("/pentadbiran/data/import/{token}", async (string token, [Microsoft.AspNetCore.Mvc.FromForm] string? sahkan, HttpContext ctx, PmhsApiClient api,
    Microsoft.Extensions.Caching.Memory.IMemoryCache cache, CancellationToken ct) =>
{
    // [FromForm] makes the antiforgery middleware check the form's token.
    if (!cache.TryGetValue("import:" + token, out ImportTertunda? t) || t is null || t.Pengguna != (ctx.User.Identity?.Name ?? ""))
        return Results.Redirect("/pentadbiran/import?mesej=" + Uri.EscapeDataString(Bahasa.Kini("Semakan telah tamat tempoh. Pilih fail dan semak sekali lagi.")));
    cache.Remove("import:" + token);
    var h = await api.ImportPukalAsync(t.Jenis, t.Teks, semak: false, t.Sedia, ct);
    var mesej = h.Nilai is { Dijalankan: true } r
        ? Bahasa.KiniF("Import {0} selesai: {1} baharu, {2} dikemas kini, {3} dilangkau.", Bahasa.Kini(t.Jenis), r.Baharu, r.DiKemasKini, r.Dilangkau)
        : h.Nilai is { } g ? Bahasa.KiniF("Import tidak dijalankan: {0} ralat. Semak fail sekali lagi.", g.BilanganRalat) : Bahasa.KiniF("Import gagal: {0}", string.Join(" ", h.Ralat));
    return Results.Redirect("/pentadbiran/import?mesej=" + Uri.EscapeDataString(mesej));
}).RequireAuthorization(p => p.RequireRole(Label.PentadbirSistem));

// Language switch (BM | EN); returns to the same local page.
app.MapGet("/bahasa/{kod}", (string kod, string? kembali, HttpContext ctx) =>
{
    if (!Bahasa.Sah(kod)) return Results.NotFound();
    ctx.Response.Cookies.Append(Bahasa.NamaKuki, kod, new CookieOptions
    {
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Secure = ctx.Request.IsHttps,
        IsEssential = true,
        MaxAge = TimeSpan.FromDays(365),
    });
    return Results.LocalRedirect(SafeLocal(kembali));
}).AllowAnonymous();

app.MapPost("/log-keluar", () => TypedResults.SignOut(
    new AuthenticationProperties { RedirectUri = "/" },
    [CookieAuthenticationDefaults.AuthenticationScheme, OpenIdConnectDefaults.AuthenticationScheme]))
    .RequireAuthorization();

app.Run();

static string SafeLocal(string? url) =>
    !string.IsNullOrEmpty(url) && url.StartsWith('/') && !url.StartsWith("//", StringComparison.Ordinal) && !url.StartsWith("/\\", StringComparison.Ordinal)
        ? url
        : "/";
