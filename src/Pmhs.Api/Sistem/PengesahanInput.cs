using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace Pmhs.Api.Sistem;

/// <summary>
/// Input checks that apply to every endpoint, so a malformed value is answered with 400 instead of reaching the
/// database and coming back as 500 (found by fuzzing every endpoint, 2026-12-21):
/// <list type="bullet">
/// <item>NUL characters: PostgreSQL text cannot hold U+0000 (error 22021), so any query value or JSON string with one
/// failed the query.</item>
/// <item>Dates far outside any real use (year 0001 or 9999): date arithmetic in the handlers (month steps, adding a
/// day, converting to Malaysia time) overflowed.</item>
/// </list>
/// </summary>
public static partial class PengesahanInput
{
    /// <summary>Earliest and latest year accepted in a date query value.</summary>
    public const int TahunMin = 1900, TahunMaks = 2199;

    [GeneratedRegex(@"^\s*(\d{4})-\d{2}(-\d{2})?([T ].*)?$")]
    private static partial Regex CorakTarikh();

    /// <summary>Why the request's path or query is unusable, or null when it is fine.</summary>
    public static string? SemakQuery(HttpRequest req)
    {
        if (req.Path.Value?.Contains('\0') == true) return "Laluan mengandungi aksara NUL.";
        foreach (var (kunci, nilai) in req.Query)
        {
            foreach (var v in nilai)
            {
                if (v is null) continue;
                if (v.Contains('\0') || kunci.Contains('\0')) return $"Parameter '{kunci}' mengandungi aksara NUL.";
                var m = CorakTarikh().Match(v);
                if (m.Success && int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) is < TahunMin or > TahunMaks)
                {
                    return $"Parameter '{kunci}': tahun mesti antara {TahunMin} dan {TahunMaks}.";
                }
            }
        }
        return null;
    }

    public static IApplicationBuilder GunaPengesahanInput(this IApplicationBuilder app) => app.Use(async (ctx, next) =>
    {
        if (SemakQuery(ctx.Request) is { } ralat)
        {
            await TypedResults.Problem(title: "Permintaan tidak sah.", detail: ralat, statusCode: StatusCodes.Status400BadRequest).ExecuteAsync(ctx);
            return;
        }
        await next(ctx);
    });

    /// <summary>Reads JSON strings as usual but refuses U+0000, which the request binder turns into a 400.</summary>
    public sealed class RentetanTanpaNul : JsonConverter<string>
    {
        public override bool HandleNull => false;

        public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            var s = reader.GetString();
            if (s is not null && s.Contains('\0')) throw new JsonException("Rentetan mengandungi aksara NUL.");
            return s;
        }

        public override void Write(Utf8JsonWriter writer, string value, JsonSerializerOptions options) => writer.WriteStringValue(value);
    }
}
