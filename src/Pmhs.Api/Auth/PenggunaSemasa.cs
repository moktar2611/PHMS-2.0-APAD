using System.Security.Claims;

namespace Pmhs.Api.Auth;

/// <summary>Reads the PMHS-specific claims Keycloak issues (see the protocol mappers in the realm export).</summary>
public static class PenggunaSemasa
{
    public const string SyarikatIdClaim = "syarikat_id";

    public static string? SyarikatId(this ClaimsPrincipal user) => user.FindFirstValue(SyarikatIdClaim);

    public static bool BolehLihatSemuaSyarikat(this ClaimsPrincipal user) =>
        Peranan.CapaianSemuaSyarikat.Any(user.IsInRole);

    public static IReadOnlyList<string> SenaraiPeranan(this ClaimsPrincipal user) =>
        user.FindAll("roles").Select(c => c.Value).Order(StringComparer.Ordinal).ToList();
}
