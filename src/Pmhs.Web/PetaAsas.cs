using System.Text.Json.Nodes;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.FileProviders;

namespace Pmhs.Web;

/// <summary>
/// Self-hosted basemap. Every portal map loads its style from <c>/peta/gaya.json</c>:
/// <list type="bullet">
/// <item>When the vector tiles exist (by default the PMTiles file built by scripts/bina_peta_asas.py,
/// served by the portal itself under <c>/peta-asas/</c> with HTTP range requests), the style is
/// wwwroot/peta/gaya-pmhs.json with the tile URL, this site's address and the attribution filled in.</item>
/// <item>Otherwise it falls back to a raster style on <c>Peta:UrlJubin</c>, so a fresh checkout still shows a map.</item>
/// </list>
/// Settings (appsettings or environment, e.g. <c>Peta__Jubin</c>):
/// <c>Peta:Jubin</c> vector source: <c>pmtiles:///peta-asas/malaysia.pmtiles</c> (default), a TileJSON URL,
/// or a tile server template such as <c>https://jubin.example.gov.my/malaysia/{z}/{x}/{y}</c>;
/// <c>Peta:FolderPetaAsas</c> folder holding the .pmtiles files; <c>Peta:AtribusiVektor</c>;
/// <c>Peta:UrlJubin</c> and <c>Peta:Atribusi</c> for the raster fallback.
/// </summary>
public static class PetaAsas
{
    public const string LaluanFail = "/peta-asas";
    public const string LaluanGaya = "/peta/gaya.json";
    private const string JubinLalai = "pmtiles:///peta-asas/malaysia.pmtiles";
    private const string AtribusiVektorLalai = "© OpenStreetMap contributors, Overture Maps Foundation";

    public static string? FolderPetaAsas(IConfiguration config, IWebHostEnvironment env)
    {
        var folder = config["Peta:FolderPetaAsas"];
        if (string.IsNullOrWhiteSpace(folder))
        {
            folder = Path.Combine(env.ContentRootPath, "..", "..", "data", "peta");
        }
        folder = Path.GetFullPath(Path.IsPathRooted(folder) ? folder : Path.Combine(env.ContentRootPath, folder));
        return Directory.Exists(folder) ? folder : null;
    }

    public static WebApplication MapPetaAsas(this WebApplication app)
    {
        var folder = FolderPetaAsas(app.Configuration, app.Environment);
        if (folder is not null)
        {
            // Only .pmtiles files are served; the static file middleware answers Range requests,
            // which is all MapLibre's pmtiles protocol needs (no tile server process).
            var jenis = new FileExtensionContentTypeProvider(new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                [".pmtiles"] = "application/vnd.pmtiles",
            });
            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = new PhysicalFileProvider(folder),
                RequestPath = LaluanFail,
                ContentTypeProvider = jenis,
                ServeUnknownFileTypes = false,
                OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = "public, max-age=86400",
            });
        }

        app.MapGet(LaluanGaya, (HttpContext ctx, IConfiguration config, IWebHostEnvironment env) =>
        {
            var gaya = BinaGaya(ctx, config, env);
            ctx.Response.Headers.CacheControl = "public, max-age=300";
            return Results.Content(gaya.ToJsonString(), "application/json");
        }).AllowAnonymous();

        return app;
    }

    /// <summary>The style for this request: vector when its tiles are available, otherwise raster.</summary>
    public static JsonNode BinaGaya(HttpContext ctx, IConfiguration config, IWebHostEnvironment env)
    {
        var asal = $"{ctx.Request.Scheme}://{ctx.Request.Host}{ctx.Request.PathBase}";
        var jubin = config["Peta:Jubin"];
        if (string.IsNullOrWhiteSpace(jubin)) jubin = JubinLalai;

        var templat = env.WebRootFileProvider.GetFileInfo("peta/gaya-pmhs.json");
        if (!jubin.Equals("raster", StringComparison.OrdinalIgnoreCase) && templat.Exists && JubinTersedia(jubin, config, env))
        {
            using var s = templat.CreateReadStream();
            var gaya = JsonNode.Parse(s)!;
            gaya["glyphs"] = gaya["glyphs"]!.GetValue<string>().Replace("{ASAL}", asal);
            var sumber = gaya["sources"]!["pmhs"]!;
            sumber["attribution"] = config["Peta:AtribusiVektor"] is { Length: > 0 } a ? a : AtribusiVektorLalai;
            var url = Mutlak(jubin, asal);
            if (url.Contains("{z}"))
            {
                sumber.AsObject().Remove("url");
                sumber["tiles"] = new JsonArray(url);
                sumber["minzoom"] = 3;
                sumber["maxzoom"] = 14;
            }
            else
            {
                sumber["url"] = url;
            }
            return gaya;
        }

        var raster = config["Peta:UrlJubin"] is { Length: > 0 } r ? r : "https://tile.openstreetmap.org/{z}/{x}/{y}.png";
        return new JsonObject
        {
            ["version"] = 8,
            ["name"] = "PMHS peta raster",
            ["glyphs"] = asal + "/peta/fon/{fontstack}/{range}.pbf",
            ["sources"] = new JsonObject
            {
                ["osm"] = new JsonObject
                {
                    ["type"] = "raster",
                    ["tiles"] = new JsonArray(Mutlak(raster, asal)),
                    ["tileSize"] = 256,
                    ["maxzoom"] = 19,
                    ["attribution"] = config["Peta:Atribusi"] ?? "© OpenStreetMap contributors",
                },
            },
            ["layers"] = new JsonArray(new JsonObject { ["id"] = "osm", ["type"] = "raster", ["source"] = "osm" }),
        };
    }

    /// <summary>A local pmtiles:///peta-asas/x.pmtiles source counts only if the file is there; remote sources are trusted.</summary>
    private static bool JubinTersedia(string jubin, IConfiguration config, IWebHostEnvironment env)
    {
        const string awalan = "pmtiles://" + LaluanFail + "/";
        if (!jubin.StartsWith(awalan, StringComparison.OrdinalIgnoreCase)) return true;
        var folder = FolderPetaAsas(config, env);
        var nama = jubin[awalan.Length..];
        return folder is not null && !nama.Contains("..") && File.Exists(Path.Combine(folder, nama));
    }

    /// <summary>MapLibre fetches tiles from a web worker, so site-relative URLs are made absolute.</summary>
    private static string Mutlak(string url, string asal)
    {
        if (url.StartsWith("pmtiles:///", StringComparison.OrdinalIgnoreCase)) return "pmtiles://" + asal + url["pmtiles://".Length..];
        if (url.StartsWith('/')) return asal + url;
        return url;
    }
}
