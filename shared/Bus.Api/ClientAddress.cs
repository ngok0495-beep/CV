using System.Net;
using Microsoft.AspNetCore.Http;

namespace Bus.Api;

public static class ClientAddress
{
    // X-Client-IP is overwritten by the local Nginx ingress, never accepted from a public request.
    public static string FromTrustedProxy(HttpContext context)
    {
        var supplied = context.Request.Headers["X-Client-IP"].ToString();
        return IPAddress.TryParse(supplied, out var address)
            ? address.ToString() : context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
    }
}
