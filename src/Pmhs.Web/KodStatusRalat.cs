using System.Net;

namespace Pmhs.Web;

/// <summary>Response status for an unhandled exception on a portal page (see /Error).</summary>
public static class KodStatusRalat
{
    public static int Pilih(Exception ex) => ex switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } => StatusCodes.Status429TooManyRequests,
        HttpRequestException { StatusCode: HttpStatusCode.BadRequest } => StatusCodes.Status400BadRequest,
        HttpRequestException { StatusCode: HttpStatusCode.NotFound } => StatusCodes.Status404NotFound,
        HttpRequestException { StatusCode: HttpStatusCode.Forbidden } => StatusCodes.Status403Forbidden,
        // The API answered with a server error, or could not be reached at all.
        HttpRequestException => StatusCodes.Status502BadGateway,
        TaskCanceledException or TimeoutException => StatusCodes.Status504GatewayTimeout,
        _ => StatusCodes.Status500InternalServerError,
    };
}
