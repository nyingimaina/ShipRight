using System.Net;
using System.Net.Sockets;

namespace ShipRight.Modules.Ai;

/// <summary>
/// Decides whether a provider address is safe to call from the server. A company admin typing the base URL is an
/// SSRF primitive otherwise: cloud metadata, localhost services and private ranges must be refused. HTTPS is
/// required, with a narrow exception for a local Ollama on the same container host.
/// </summary>
public static class AiEndpointGuard
{
    public const string Message =
        "That address is not allowed. Use an https address for a public provider.";

    public static Uri Validate(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) throw new InvalidOperationException("A provider address is required.");

        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
            throw new InvalidOperationException(Message);

        var local = IsLocalHost(uri.Host) || uri.Host.Equals("host.docker.internal", StringComparison.OrdinalIgnoreCase);
        if (uri.Scheme == Uri.UriSchemeHttp && local) return uri;   // a local model, on this machine
        if (uri.Scheme != Uri.UriSchemeHttps) throw new InvalidOperationException(Message);
        if (local) throw new InvalidOperationException(Message);

        if (IPAddress.TryParse(uri.Host.Trim('[', ']'), out var literal))
        {
            if (!IsPublic(literal)) throw new InvalidOperationException(Message);
            return uri;
        }

        if (uri.Host.EndsWith(".local", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(Message);

        return uri;
    }

    /// <summary>
    /// Re-checks the address a name resolves to right before connecting, so DNS cannot be pointed at a private
    /// address between saving the key and using it.
    /// </summary>
    public static async Task ValidateResolvedAsync(string host, CancellationToken ct)
    {
        if (IPAddress.TryParse(host.Trim('[', ']'), out var literal))
        {
            if (!IsPublic(literal)) throw new InvalidOperationException(Message);
            return;
        }

        IPAddress[] addresses;
        try
        {
            addresses = await Dns.GetHostAddressesAsync(host, ct);
        }
        catch (SocketException)
        {
            throw new InvalidOperationException("That provider address could not be resolved.");
        }

        if (addresses.Length == 0 || addresses.Any(address => !IsPublic(address)))
            throw new InvalidOperationException(Message);
    }

    public static bool IsLocalHost(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase)
        || host.Equals("127.0.0.1", StringComparison.Ordinal)
        || host.Equals("::1", StringComparison.Ordinal);

    public static bool IsPublic(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
        if (IPAddress.IsLoopback(address)) return false;

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var b = address.GetAddressBytes();
            return b[0] switch
            {
                0 => false,                                  // "this" network
                10 => false,                                 // private
                100 when b[1] is >= 64 and <= 127 => false,  // carrier-grade NAT
                127 => false,                                // loopback
                169 when b[1] == 254 => false,               // link-local + cloud metadata
                172 when b[1] is >= 16 and <= 31 => false,   // private
                192 when b[1] == 168 => false,               // private
                192 when b[1] == 0 && b[2] == 0 => false,    // IETF protocol assignments
                198 when b[1] is 18 or 19 => false,          // benchmarking
                224 or >= 240 => false,                      // multicast / reserved
                _ => true,
            };
        }

        if (address.AddressFamily == AddressFamily.InterNetworkV6)
        {
            if (address.Equals(IPAddress.IPv6Any)) return false;
            if (address.IsIPv6LinkLocal || address.IsIPv6SiteLocal) return false;
            var b = address.GetAddressBytes();
            if ((b[0] & 0xFE) == 0xFC) return false;         // unique local fc00::/7
            if (b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0D && b[3] == 0xB8) return false; // documentation
            return true;
        }

        return false;
    }
}
