using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace ShipRight.Modules.Proxy;

/// <summary>One public name and the loopback port the deploy publishes for it.</summary>
public sealed record CaddySite(string Hostname, int HostPort);

/// <summary>
/// The Caddyfile ShipRight manages for a server. Only host names and loopback ports ever reach it; no user input is
/// copied into a directive, so a project name cannot change the meaning of the file.
/// </summary>
public static class CaddyConfig
{
    private static readonly Regex Hostname = new(
        @"^(?=.{1,253}$)([a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    public static bool IsValidHostname(string? value) => Hostname.IsMatch((value ?? "").Trim());

    public static string? Problem(CaddySite site) =>
        IsValidHostname(site.Hostname) && site.HostPort is > 0 and <= 65535
            ? null
            : "A public address needs a real host name (for example shop.example.com) and a port inside the server.";

    public static string Render(IEnumerable<CaddySite> sites)
    {
        var clean = sites
            .Select(site => site with { Hostname = (site.Hostname ?? "").Trim().ToLowerInvariant() })
            .Where(site => Problem(site) is null)
            .GroupBy(site => site.Hostname, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.Last())
            .OrderBy(site => site.Hostname, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var sb = new StringBuilder();
        sb.Append("# Managed by ShipRight. Edits here are overwritten before every deploy.\n");
        if (clean.Count == 0)
        {
            sb.Append("# No public sites yet.\n");
            return sb.ToString();
        }

        foreach (var site in clean)
        {
            sb.Append('\n');
            sb.Append(site.Hostname).Append(" {\n");
            sb.Append("\tencode zstd gzip\n");
            sb.Append($"\treverse_proxy 127.0.0.1:{site.HostPort}\n");
            sb.Append("}\n");
        }

        return sb.ToString();
    }
}

/// <summary>
/// A stable loopback port for one project. The range is above the usual app ports and below the ephemeral range, so a
/// redeploy keeps the same port and the proxy rule does not change; a collision is reported by the install step.
/// </summary>
public static class ProxyPorts
{
    public const int First = 20_000;
    public const int Count = 9_000;

    public static int For(string key)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(key ?? string.Empty));
        var value = BitConverter.ToUInt32(bytes, 0);
        return First + (int)(value % Count);
    }
}
