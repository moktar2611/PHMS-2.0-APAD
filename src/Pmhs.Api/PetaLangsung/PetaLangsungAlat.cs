using System.Globalization;
using System.Security;
using System.Security.Claims;
using System.Text;
using Dapper;
using Npgsql;
using Pmhs.Api.PapanPemuka;
using Pmhs.Api.Pentadbiran;
using Pmhs.Api.Telematik;

namespace Pmhs.Api.PetaLangsung;

/// <summary>Keys of the tadbir.parameter rows seeded by V0013.</summary>
public static class KunciAlatPeta
{
    public const string HabaJam = "peta_langsung.haba_jam";
    public const string HabaTitikMaks = "peta_langsung.haba_titik_maks";
    public const string HabaRadiusPx = "peta_langsung.haba_radius_px";
    public const string KioskSelangSaat = "peta_langsung.kiosk_selang_saat";
    public const string KioskKekalAktif = "peta_langsung.kiosk_kekal_aktif";
}

/// <summary>One alert type in the heatmap, with its count in the window.</summary>
public sealed record JenisHaba(string Kod, string Nama, int Bilangan);

/// <summary>
/// Incident heatmap: where alerts happened in the last <see cref="Jam"/> hours. <see cref="Titik"/> holds
/// [longitude, latitude, index into <see cref="Jenis"/>] triples, newest first, to keep the payload small.
/// </summary>
public sealed record DataHaba(int Jam, DateTimeOffset Dari, int Had, bool Terpotong, IReadOnlyList<JenisHaba> Jenis, IReadOnlyList<double[]> Titik);

/// <summary>Heatmap and track export for the live tracking map. Same company scope as the rest of /api/peta-langsung.</summary>
public static class PetaLangsungAlat
{
    public static RouteGroupBuilder MapAlatPeta(this RouteGroupBuilder g)
    {
        g.MapGet("/haba", Haba);
        g.MapGet("/eksport", Eksport);
        return g;
    }

    /// <summary>Alerts with a location in the window (by default <c>peta_langsung.haba_jam</c>), optionally one type only.</summary>
    private static async Task<IResult> Haba(int? jam, string? jenis, ClaimsPrincipal user, NpgsqlDataSource db, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, null, out var skop)) return TypedResults.Forbid();
        await using var conn = await db.OpenConnectionAsync(ct);
        var p = await ParameterSistem.BacaAsync(conn, ct);
        var lalai = p.GetValueOrDefault(KunciAlatPeta.HabaJam, 24);
        var j = Math.Clamp(jam ?? lalai, 1, 720);
        var had = p.GetValueOrDefault(KunciAlatPeta.HabaTitikMaks, 20000);
        var dari = DateTimeOffset.UtcNow.AddHours(-j);
        var tapis = string.IsNullOrWhiteSpace(jenis) ? null : jenis.Trim().ToUpperInvariant();

        var rows = (await conn.QueryAsync<(string Jenis, double Lon, double Lat)>(new CommandDefinition("""
            SELECT jenis, ST_X(lokasi::geometry), ST_Y(lokasi::geometry)
            FROM telematik.amaran
            WHERE masa >= @Dari AND lokasi IS NOT NULL
              AND (@Syarikat::text IS NULL OR syarikat_id = @Syarikat)
              AND (@Jenis::text IS NULL OR jenis = @Jenis)
            ORDER BY masa DESC
            LIMIT @Had
            """, new { Dari = dari.UtcDateTime, Syarikat = skop, Jenis = tapis, Had = had + 1 }, cancellationToken: ct))).ToList();
        var terpotong = rows.Count > had;
        if (terpotong) rows.RemoveAt(rows.Count - 1);

        // Counts per type over the whole window (not only the drawn points), labelled from Senarai kod.
        var kiraan = (await conn.QueryAsync<(string Kod, string? Nama, int Bilangan)>(new CommandDefinition("""
            SELECT a.jenis, k.nama, count(*)::int
            FROM telematik.amaran a
            LEFT JOIN tadbir.senarai_kod k ON k.kategori = 'jenis_amaran' AND k.kod = a.jenis
            WHERE a.masa >= @Dari AND a.lokasi IS NOT NULL AND (@Syarikat::text IS NULL OR a.syarikat_id = @Syarikat)
            GROUP BY a.jenis, k.nama
            ORDER BY count(*) DESC, a.jenis
            """, new { Dari = dari.UtcDateTime, Syarikat = skop }, cancellationToken: ct))).ToList();
        var senarai = kiraan.Select(k => new JenisHaba(k.Kod, k.Nama ?? k.Kod, k.Bilangan)).ToList();
        var indeks = senarai.Select((k, i) => (k.Kod, i)).ToDictionary(x => x.Kod, x => x.i);

        var titik = rows.Select(r => new[] { Math.Round(r.Lon, 6), Math.Round(r.Lat, 6), indeks.GetValueOrDefault(r.Jenis, -1) }).ToList();
        return TypedResults.Ok(new DataHaba(j, dari, had, terpotong, senarai, titik));
    }

    /// <summary>
    /// A vehicle's GPS track as a GPX 1.1 or KML 2.2 file for Google Earth, QGIS or a court bundle. Same range limit and
    /// company rule as playback; every export is written to the audit log because it hands location data out of PMHS.
    /// </summary>
    private static async Task<IResult> Eksport(string no, DateTimeOffset? dari, DateTimeOffset? hingga, string? format,
        ClaimsPrincipal user, HttpContext http, NpgsqlDataSource db, JejakAudit audit, CancellationToken ct)
    {
        if (!PapanPemukaEndpoints.SkopSyarikat(user, null, out var skop)) return TypedResults.Forbid();
        var f = (format ?? "gpx").Trim().ToLowerInvariant();
        if (f is not ("gpx" or "kml"))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["format"] = ["Format mesti gpx atau kml."] });
        }
        no = RujukanEndpoints.NormalkanNoPendaftaran(no);
        var h = hingga ?? DateTimeOffset.UtcNow;
        var d = dari ?? h.AddHours(-1);

        await using var conn = await db.OpenConnectionAsync(ct);
        var maksJam = (await ParameterSistem.BacaAsync(conn, ct)).GetValueOrDefault(KunciPetaLangsung.JulatMainSemulaMaksJam, 24);
        if (d >= h || h - d > TimeSpan.FromHours(maksJam))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["dari"] = [$"Julat masa mesti antara 1 saat dan {maksJam} jam."] });
        }

        var (sampel, syarikat) = await TelematikEndpoints.SampelGpsAsync(conn, no, skop, d, h, ct);
        if (syarikat is null) return TypedResults.NotFound();

        await audit.RekodAsync("EKSPORT_JEJAK", no, new { format = f, dari = d, hingga = h, titik = sampel.Count, syarikat }, ct, conn);
        await Sistem.EksportEndpoints.RekodAsync(conn, null, user, http, $"Jejak GPS {no}", "api/peta-langsung/eksport" + http.Request.QueryString,
            f.ToUpperInvariant(), sampel.Count, ct);
        var nama = $"jejak-{no}-{d.ToOffset(TimeSpan.FromHours(8)):yyyyMMdd-HHmm}.{f}";
        var badan = f == "gpx" ? Gpx(no, syarikat, sampel) : Kml(no, syarikat, d, h, sampel);
        return TypedResults.File(Encoding.UTF8.GetBytes(badan),
            f == "gpx" ? "application/gpx+xml" : "application/vnd.google-earth.kml+xml", nama);
    }

    private static string N(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
    private static string X(string s) => SecurityElement.Escape(s) ?? "";

    internal static string Gpx(string no, string syarikat, IReadOnlyList<Sampel> sampel)
    {
        var sb = new StringBuilder();
        sb.Append("""<?xml version="1.0" encoding="UTF-8"?>""").Append('\n')
          .Append("""<gpx version="1.1" creator="PMHS 2.0 (APAD)" xmlns="http://www.topografix.com/GPX/1/1">""").Append('\n')
          .Append("  <trk><name>").Append(X(no)).Append("</name><desc>").Append(X($"Syarikat {syarikat}. Data PMHS 2.0, APAD.")).Append("</desc><trkseg>\n");
        foreach (var s in sampel)
        {
            sb.Append("    <trkpt lat=\"").Append(N(s.Latitud)).Append("\" lon=\"").Append(N(s.Longitud)).Append("\"><time>")
              .Append(s.Masa.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)).Append("</time>");
            if (s.KelajuanKmj is { } v) sb.Append("<extensions><kelajuan_kmj>").Append(N(v)).Append("</kelajuan_kmj></extensions>");
            sb.Append("</trkpt>\n");
        }
        return sb.Append("  </trkseg></trk>\n</gpx>\n").ToString();
    }

    internal static string Kml(string no, string syarikat, DateTimeOffset dari, DateTimeOffset hingga, IReadOnlyList<Sampel> sampel)
    {
        var myt = TimeSpan.FromHours(8);
        var sb = new StringBuilder();
        sb.Append("""<?xml version="1.0" encoding="UTF-8"?>""").Append('\n')
          .Append("""<kml xmlns="http://www.opengis.net/kml/2.2" xmlns:gx="http://www.google.com/kml/ext/2.2">""").Append('\n')
          .Append("<Document><name>").Append(X($"Jejak {no}")).Append("</name>\n")
          .Append("<description>").Append(X($"Syarikat {syarikat}, {dari.ToOffset(myt):yyyy-MM-dd HH:mm} hingga {hingga.ToOffset(myt):yyyy-MM-dd HH:mm} MYT. Data PMHS 2.0, APAD."))
          .Append("</description>\n")
          .Append("<Style id=\"jejak\"><LineStyle><color>ffb34515</color><width>4</width></LineStyle></Style>\n")
          .Append("<Placemark><name>").Append(X(no)).Append("</name><styleUrl>#jejak</styleUrl><gx:Track>\n");
        foreach (var s in sampel)
        {
            sb.Append("<when>").Append(s.Masa.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)).Append("</when>\n");
        }
        foreach (var s in sampel)
        {
            sb.Append("<gx:coord>").Append(N(s.Longitud)).Append(' ').Append(N(s.Latitud)).Append(" 0</gx:coord>\n");
        }
        return sb.Append("</gx:Track></Placemark></Document></kml>\n").ToString();
    }
}
