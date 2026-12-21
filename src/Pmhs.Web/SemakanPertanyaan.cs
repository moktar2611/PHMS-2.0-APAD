using System.Globalization;
using System.Reflection;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Routing.Template;

namespace Pmhs.Web;

/// <summary>
/// Blazor throws (and the visitor got an error page) when a page's [SupplyParameterFromQuery] value cannot be parsed,
/// e.g. <c>/pemandu?halaman=abc</c> or <c>/dana/laporan?tahun=x</c> from an edited or truncated link. This runs before
/// the pages: a value that would not parse, holds a NUL character, or is a date outside 1900-2199 (the API refuses
/// those) is dropped and the browser is sent to the same page without it, so the page opens with its defaults.
/// The page list and parameter types are read once from the components' attributes, so new pages are covered.
/// </summary>
public static class SemakanPertanyaan
{
    private sealed record Halaman(TemplateMatcher Pemadan, IReadOnlyDictionary<string, Type> Parameter);

    private static readonly Lazy<IReadOnlyList<Halaman>> Senarai = new(Bina);

    private static IReadOnlyList<Halaman> Bina()
    {
        var hasil = new List<Halaman>();
        foreach (var jenis in typeof(SemakanPertanyaan).Assembly.GetTypes().Where(t => typeof(IComponent).IsAssignableFrom(t)))
        {
            var laluan = jenis.GetCustomAttributes<RouteAttribute>().Select(r => r.Template).ToList();
            if (laluan.Count == 0) continue;
            var p = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);
            foreach (var prop in jenis.GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                if (prop.GetCustomAttribute<SupplyParameterFromQueryAttribute>() is not { } a) continue;
                p[a.Name ?? prop.Name] = prop.PropertyType;
            }
            if (p.Count == 0) continue;
            foreach (var t in laluan)
            {
                // Route constraints (":long") are not checked by TemplateMatcher; a non-matching id is the page's 404 anyway.
                var templat = TemplateParser.Parse(t.TrimStart('/'));
                hasil.Add(new Halaman(new TemplateMatcher(templat, new RouteValueDictionary()), p));
            }
        }
        return hasil;
    }

    /// <summary>True when <paramref name="nilai"/> can be given to a query parameter of type <paramref name="jenis"/>.</summary>
    public static bool Sah(Type jenis, string nilai)
    {
        if (nilai.Contains('\0')) return false;
        var t = Nullable.GetUnderlyingType(jenis) ?? jenis;
        if (t.IsArray) t = t.GetElementType()!;
        if (t == typeof(string)) return true;
        // An empty value is what Blazor gives a nullable parameter as null; for bool it means false.
        if (nilai.Length == 0) return Nullable.GetUnderlyingType(jenis) is not null || t == typeof(bool);
        var c = CultureInfo.InvariantCulture;
        return t switch
        {
            _ when t == typeof(bool) => bool.TryParse(nilai, out _),
            _ when t == typeof(int) => int.TryParse(nilai, NumberStyles.Integer, c, out _),
            _ when t == typeof(long) => long.TryParse(nilai, NumberStyles.Integer, c, out _),
            _ when t == typeof(decimal) => decimal.TryParse(nilai, NumberStyles.Number, c, out _),
            _ when t == typeof(double) => double.TryParse(nilai, NumberStyles.Float, c, out var d) && double.IsFinite(d),
            _ when t == typeof(float) => float.TryParse(nilai, NumberStyles.Float, c, out var f) && float.IsFinite(f),
            _ when t == typeof(Guid) => Guid.TryParse(nilai, out _),
            _ when t == typeof(DateOnly) => DateOnly.TryParse(nilai, c, DateTimeStyles.None, out var d) && TahunMunasabah(d.Year),
            _ when t == typeof(DateTime) => DateTime.TryParse(nilai, c, DateTimeStyles.None, out var d) && TahunMunasabah(d.Year),
            _ when t == typeof(DateTimeOffset) => DateTimeOffset.TryParse(nilai, c, DateTimeStyles.None, out var d) && TahunMunasabah(d.Year),
            _ => true,
        };
    }

    private static bool TahunMunasabah(int tahun) => tahun is >= 1900 and <= 2199;

    /// <summary>The query without the values that would break the page, or null when every value is fine.</summary>
    public static QueryString? Bersihkan(PathString laluan, IQueryCollection query)
    {
        if (query.Count == 0) return null;
        var nilaiLaluan = new RouteValueDictionary();
        var halaman = Senarai.Value.FirstOrDefault(h => h.Pemadan.TryMatch(laluan, nilaiLaluan));
        var buang = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (kunci, nilai) in query)
        {
            if (kunci.Contains('\0')) { buang.Add(kunci); continue; }
            Type jenis = typeof(string);
            halaman?.Parameter.TryGetValue(kunci, out jenis!);
            if (nilai.Any(v => v is null || !Sah(jenis ?? typeof(string), v))) buang.Add(kunci);
        }
        if (buang.Count == 0) return null;
        return QueryString.Create(query.Where(q => !buang.Contains(q.Key)).SelectMany(q => q.Value.Select(v => new KeyValuePair<string, string?>(q.Key, v))));
    }

    public static IApplicationBuilder GunaSemakanPertanyaan(this IApplicationBuilder app) => app.Use((ctx, next) =>
    {
        if (HttpMethods.IsGet(ctx.Request.Method) && Bersihkan(ctx.Request.Path, ctx.Request.Query) is { } bersih)
        {
            ctx.Response.Redirect(ctx.Request.PathBase + ctx.Request.Path + bersih);
            return Task.CompletedTask;
        }
        return next(ctx);
    });
}
