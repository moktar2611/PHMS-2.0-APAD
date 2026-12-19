using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Pmhs.Web;
using Pmhs.Web.Components;

var builder = WebApplication.CreateBuilder(args);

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
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        o.ExpireTimeSpan = TimeSpan.FromMinutes(30); // matches Keycloak ssoSessionIdleTimeout
        o.SlidingExpiration = true;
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
builder.Services.AddTransient<AccessTokenHandler>();
builder.Services.AddHttpClient<PmhsApiClient>(c =>
        c.BaseAddress = new Uri(builder.Configuration["PmhsApi:BaseUrl"] ?? throw new InvalidOperationException("PmhsApi:BaseUrl is not set.")))
    .AddHttpMessageHandler<AccessTokenHandler>();

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}
app.UseStatusCodePagesWithReExecute("/not-found", createScopeForStatusCodePages: true);

app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();

app.MapStaticAssets();
app.MapRazorComponents<App>();

app.MapGet("/log-masuk", (string? returnUrl) =>
    TypedResults.Challenge(new AuthenticationProperties { RedirectUri = SafeLocal(returnUrl) }));

// JSON for the dashboard map script. Proxies the API with the signed-in user's token, so the same
// company filter applies; the browser never sees the access token.
app.MapGet("/papan-pemuka/data", async (string? syarikat, PmhsApiClient api, CancellationToken ct) =>
{
    var (status, body) = await api.PapanPemukaMentahAsync(syarikat, ct);
    return Results.Content(body, "application/json", statusCode: (int)status);
}).RequireAuthorization();

// Telematik Berpusat map scripts: playback track, history track and geofence zones, same proxy rule as above.
app.MapGet("/telematik/data/rakaman/{id:long}", async (long id, PmhsApiClient api, CancellationToken ct) =>
{
    var (status, body) = await api.MentahAsync($"api/telematik/rakaman/{id}", ct);
    return Results.Content(body, "application/json", statusCode: (int)status);
}).RequireAuthorization();

app.MapGet("/telematik/data/jejak", async (string no, string? dari, string? hingga, PmhsApiClient api, CancellationToken ct) =>
{
    var (status, body) = await api.MentahAsync("api/telematik/jejak" + PmhsApiClient.Pertanyaan(("no", no), ("dari", dari), ("hingga", hingga)), ct);
    return Results.Content(body, "application/json", statusCode: (int)status);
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

app.MapPost("/log-keluar", () => TypedResults.SignOut(
    new AuthenticationProperties { RedirectUri = "/" },
    [CookieAuthenticationDefaults.AuthenticationScheme, OpenIdConnectDefaults.AuthenticationScheme]))
    .RequireAuthorization();

app.Run();

static string SafeLocal(string? url) =>
    !string.IsNullOrEmpty(url) && url.StartsWith('/') && !url.StartsWith("//", StringComparison.Ordinal) && !url.StartsWith("/\\", StringComparison.Ordinal)
        ? url
        : "/";
