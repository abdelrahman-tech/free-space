using System.Net;

namespace FreeSpace.Web.Security;

internal static class ClientAddress
{
    /// <summary>
    /// The peer address after the forwarded-headers middleware (which only rewrites it when the operator trusts the proxy), so a client
    /// cannot choose its own bucket or log identity. IPv4-mapped IPv6 addresses are folded to IPv4 so one client never gets two buckets.
    /// </summary>
    public static string? Of(HttpContext http)
    {
        IPAddress? address = http.Connection.RemoteIpAddress;
        if (address is null) return null;
        return (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
    }
}
