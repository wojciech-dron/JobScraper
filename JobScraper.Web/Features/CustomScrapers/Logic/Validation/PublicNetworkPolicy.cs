using System.Net;
using System.Net.Sockets;

namespace JobScraper.Web.Features.CustomScrapers.Logic.Validation;

public static class PublicNetworkPolicy
{
    public static bool TryGetUri(string? value, out Uri uri)
    {
        uri = null!;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var candidate) ||
            candidate.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(candidate.UserInfo) ||
            candidate.Port is not (80 or 443) || string.IsNullOrEmpty(candidate.Host))
            return false;

        var host = candidate.IdnHost.TrimEnd('.');
        if (host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || !host.Contains('.') && !host.Contains(':') ||
            new[] { ".localhost", ".local", ".internal", ".home", ".lan", ".invalid", ".test" }
                .Any(x => host.EndsWith(x, StringComparison.OrdinalIgnoreCase)))
            return false;
        if (IPAddress.TryParse(host.Trim('[', ']'), out var address) && !IsPublic(address))
            return false;

        uri = candidate;
        return true;
    }

    public static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
            address = address.MapToIPv4();
        var bytes = address.GetAddressBytes();
        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            return bytes[0] is not (0 or 10 or 127) && bytes[0] < 224 &&
                !(bytes[0] == 100 && bytes[1] is >= 64 and <= 127) &&
                !(bytes[0] == 169 && bytes[1] == 254) &&
                !(bytes[0] == 172 && bytes[1] is >= 16 and <= 31) &&
                !(bytes[0] == 192 && (bytes[1] == 168 || bytes[1] == 0 || bytes[1] == 88 && bytes[2] == 99)) &&
                !(bytes[0] == 198 && (bytes[1] is 18 or 19 || bytes[1] == 51 && bytes[2] == 100)) &&
                !(bytes[0] == 203 && bytes[1] == 0 && bytes[2] == 113);
        }

        // Only ordinary global unicast IPv6; exclude transition, special-purpose and documentation ranges.
        return address.AddressFamily == AddressFamily.InterNetworkV6 && address.ScopeId == 0 &&
            (bytes[0] & 0xe0) == 0x20 &&
            !(bytes[0] == 0x20 && bytes[1] == 0x01 && (bytes[2] < 2 || bytes[2] == 0x0d && bytes[3] == 0xb8)) &&
            !(bytes[0] == 0x20 && bytes[1] == 0x02) &&
            !(bytes[0] == 0x3f && (bytes[1] & 0xf0) == 0xf0);
    }
}

public sealed class PageAccessException(string message) : Exception(message);

public interface IPublicAddressResolver
{
    Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct);
}

public sealed class PublicAddressResolver : IPublicAddressResolver
{
    public Task<IPAddress[]> ResolveAsync(string host, CancellationToken ct) => Dns.GetHostAddressesAsync(host, ct);
}