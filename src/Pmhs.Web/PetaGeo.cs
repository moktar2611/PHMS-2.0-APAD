using System.Text.Json;
using System.Text.Json.Nodes;

namespace Pmhs.Web;

/// <summary>Builds the GeoJSON FeatureCollection that wwwroot/js/peta-bas.js draws.</summary>
public sealed class PetaGeo
{
    private readonly JsonArray ciri = [];

    public PetaGeo Titik(double lat, double lon, string nama, string kelas, string? info = null)
    {
        ciri.Add(new JsonObject
        {
            ["type"] = "Feature",
            ["properties"] = new JsonObject { ["nama"] = nama, ["kelas"] = kelas, ["info"] = info },
            ["geometry"] = new JsonObject { ["type"] = "Point", ["coordinates"] = new JsonArray(lon, lat) },
        });
        return this;
    }

    public PetaGeo Garis(IEnumerable<(double Lat, double Lon)> titik, string kelas)
    {
        var koord = new JsonArray();
        foreach (var (lat, lon) in titik) koord.Add(new JsonArray(lon, lat));
        if (koord.Count < 2) return this;
        ciri.Add(new JsonObject
        {
            ["type"] = "Feature",
            ["properties"] = new JsonObject { ["kelas"] = kelas },
            ["geometry"] = new JsonObject { ["type"] = "LineString", ["coordinates"] = koord },
        });
        return this;
    }

    /// <summary>Adds a GeoJSON LineString geometry (a route shape from the API) as the route line.</summary>
    public PetaGeo GarisGeoJson(string? geoJson, string kelas)
    {
        if (string.IsNullOrWhiteSpace(geoJson)) return this;
        try
        {
            if (JsonNode.Parse(geoJson) is JsonObject g && g["type"]?.GetValue<string>() == "LineString")
            {
                ciri.Add(new JsonObject { ["type"] = "Feature", ["properties"] = new JsonObject { ["kelas"] = kelas }, ["geometry"] = g });
            }
        }
        catch (JsonException)
        {
            // ignore a malformed shape; the stops still draw
        }
        return this;
    }

    public override string ToString() => new JsonObject { ["type"] = "FeatureCollection", ["features"] = ciri }.ToJsonString();
}
