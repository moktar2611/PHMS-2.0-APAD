using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Pmhs.Api.Auth;

namespace Pmhs.Api.Tests;

/// <summary>
/// Malformed input is the caller's fault and must be answered with 4xx, never 500 (audit 2026-12-21: 898 server errors
/// from fuzzing every endpoint, now none).
/// </summary>
public sealed partial class PengesahanInputTests(ApiFactory factory) : IClassFixture<ApiFactory>
{
    private HttpClient Admin() => factory.ClientAs("pentadbir",
        [Peranan.PentadbirSistem, Peranan.PegawaiBppp, Peranan.PegawaiBat, Peranan.PegawaiUppl], azp: "pmhs-web");

    [Fact]
    public async Task Json_rosak_atau_tiada_badan_ialah_400()
    {
        var c = Admin();
        var rosak = await c.PostAsync("/api/pentadbiran/syarikat", new StringContent("{bad", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, rosak.StatusCode);
        Assert.Contains("Permintaan tidak sah", await rosak.Content.ReadAsStringAsync());
        var kosong = await c.PostAsync("/api/pentadbiran/syarikat", null);
        Assert.True(kosong.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.UnsupportedMediaType, kosong.StatusCode.ToString());
    }

    [Fact]
    public async Task Aksara_nul_dalam_query_atau_json_ialah_400()
    {
        var c = Admin();
        Assert.Equal(HttpStatusCode.BadRequest, (await c.GetAsync("/api/pemandu?carian=a%00b")).StatusCode);
        var badan = new StringContent("""{"id":"SYK9","nama":"a\u0000b","noLesen":"L1","aktif":true}""", Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.BadRequest, (await c.PostAsync("/api/pentadbiran/syarikat", badan)).StatusCode);
    }

    [Theory]
    [InlineData("/api/teksi/perjalanan?dari=0001-01-01&hingga=0001-01-01")]
    [InlineData("/api/ehailing/laluan.geojson?dari=9999-12-31&hingga=9999-12-31")]
    [InlineData("/api/aplikasi-pemandu/urus/ganjaran?bulan=9999-12-31")]
    public async Task Tarikh_di_luar_julat_ialah_400(string url) =>
        Assert.Equal(HttpStatusCode.BadRequest, (await Admin().GetAsync(url)).StatusCode);

    [Theory]
    [InlineData("/api/pentadbiran/log-eksport?halaman=2147483647")]
    [InlineData("/api/pentadbiran/audit?halaman=2147483647")]
    [InlineData("/api/pemandu?halaman=2147483647")]
    [InlineData("/api/aduan?halaman=2147483647")]
    [InlineData("/api/pentadbiran/audit?dari=2026-01-01T00:00:00-12:00&hingga=2026-12-31T00:00:00%2B14:00")]
    public async Task Halaman_besar_dan_zon_waktu_bukan_utc_berjaya(string url) =>
        Assert.Equal(HttpStatusCode.OK, (await Admin().GetAsync(url)).StatusCode);

    [GeneratedRegex(@"/strim|/sse|/acara|/ai/sembang|/chatbot")]
    private static partial Regex Langkau();

    /// <summary>
    /// Every endpoint, as an administrator and as an operator, with a broken body, a body whose strings hold NUL and
    /// whose numbers and dates are at their limits, and query values of the same kind. None may answer 500.
    /// </summary>
    [Fact]
    public async Task Tiada_titik_akhir_memulangkan_500_untuk_input_rosak()
    {
        _ = factory.CreateClient();
        var titik = factory.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.Metadata.GetMetadata<IHttpMethodMetadata>() is { } && !Langkau().IsMatch(e.RoutePattern.RawText ?? ""))
            .ToList();
        Assert.True(titik.Count > 200);
        var klien = new[] { Admin(), factory.ClientAs("operator1", [Peranan.PengendaliSyarikat], "SYK001", azp: "pmhs-web") };
        var gagal = new List<string>();
        foreach (var e in titik)
        {
            var laluan = Regex.Replace(e.RoutePattern.RawText!, @"\{[^}]+\}", m => m.Value.Contains("guid") ? Guid.NewGuid().ToString() : "1");
            var mi = e.Metadata.GetMetadata<MethodInfo>();
            var query = mi?.GetParameters()
                .Where(p => p.ParameterType == typeof(string) || Nullable.GetUnderlyingType(p.ParameterType) is { } || p.ParameterType.IsPrimitive)
                .Where(p => e.RoutePattern.Parameters.All(r => r.Name != p.Name))
                .Select(p => p.Name!).ToList() ?? [];
            var jenisBadan = e.Metadata.GetMetadata<IAcceptsMetadata>()?.RequestType;
            foreach (var kaedah in e.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods)
            {
                var cubaan = new List<(string Url, string? Badan)>();
                foreach (var nilai in new[] { "a%00b", "0001-01-01", "9999-12-31", "2147483647", "-1" })
                {
                    cubaan.Add((laluan + (query.Count == 0 ? "" : "?" + string.Join("&", query.Select(q => $"{q}={nilai}"))), null));
                }
                if (kaedah != "GET")
                {
                    cubaan.Add((laluan, "{bad"));
                    if (jenisBadan is not null)
                    {
                        cubaan.Add((laluan, JsonSerializer.Serialize(Contoh(jenisBadan, nul: true, 0))));
                        cubaan.Add((laluan, JsonSerializer.Serialize(Contoh(jenisBadan, nul: false, 0))));
                    }
                }
                foreach (var c in klien)
                {
                    foreach (var (url, badan) in cubaan)
                    {
                        using var req = new HttpRequestMessage(new HttpMethod(kaedah), url);
                        if (badan is not null) req.Content = new StringContent(badan, Encoding.UTF8, "application/json");
                        using var res = await c.SendAsync(req);
                        if (res.StatusCode == HttpStatusCode.InternalServerError) gagal.Add($"{kaedah} {url} {badan?[..Math.Min(80, badan.Length)]}");
                    }
                }
            }
        }
        Assert.True(gagal.Count == 0, string.Join("\n", gagal.Distinct().Take(40)));
    }

    /// <summary>A JSON-shaped sample of <paramref name="t"/>: strings with NUL, or numbers and dates at their limits.</summary>
    private static object? Contoh(Type t, bool nul, int dalam)
    {
        t = Nullable.GetUnderlyingType(t) ?? t;
        if (t == typeof(string)) return nul ? "a\0b" : new string('Z', 5000);
        if (t == typeof(bool)) return true;
        if (t.IsEnum) return Enum.GetNames(t).Last();
        if (t == typeof(int) || t == typeof(short) || t == typeof(byte)) return nul ? -1 : int.MaxValue;
        if (t == typeof(long)) return nul ? -1 : long.MaxValue;
        if (t == typeof(double) || t == typeof(float)) return nul ? -1e30 : 1e30;
        if (t == typeof(decimal)) return nul ? -1m : 1e20m;
        if (t == typeof(Guid)) return Guid.NewGuid();
        if (t == typeof(DateOnly)) return nul ? "0001-01-01" : "9999-12-31";
        if (t == typeof(DateTime) || t == typeof(DateTimeOffset)) return nul ? "0001-01-01T00:00:00Z" : "9999-12-31T23:59:59-12:00";
        if (t == typeof(TimeOnly)) return "23:59:59";
        if (t == typeof(TimeSpan)) return "-00:10:00";
        if (t.IsArray) return new[] { Contoh(t.GetElementType()!, nul, dalam + 1) };
        if (t.IsGenericType && typeof(System.Collections.IEnumerable).IsAssignableFrom(t)) return new[] { Contoh(t.GetGenericArguments().Last(), nul, dalam + 1) };
        if (dalam > 3 || t == typeof(object) || t == typeof(JsonElement)) return null;
        return t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
            .ToDictionary(p => JsonNamingPolicy.CamelCase.ConvertName(p.Name), p => Contoh(p.PropertyType, nul, dalam + 1));
    }
}
