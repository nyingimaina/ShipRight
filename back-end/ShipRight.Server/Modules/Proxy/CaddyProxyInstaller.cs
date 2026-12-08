using System.Text;
using Serilog;
using ShipRight.Modules.Projects;
using ShipRight.Modules.Servers;
using ShipRight.Shared.SshRunner;

namespace ShipRight.Modules.Proxy;

public sealed record ProxyApplyResult(bool Ok, string Message);

/// <summary>
/// Installs or reloads the one Caddy that serves every public app on a server. It binds 80/443 on the host network and
/// forwards to loopback ports that the deploys publish; each app keeps its own compose file and its own TLS entry is
/// just a host block. When another service already owns 80/443, ShipRight refuses to fight it and says so.
/// </summary>
public sealed class CaddyProxyInstaller(ISshRunner ssh)
{
    public const string ContainerName = "shipright-proxy";
    public const string Image = "caddy:2.11.9-alpine";

    public async Task<ProxyApplyResult> ApplyAsync(
        ServerConfig server, string caddyfile, CancellationToken ct = default)
    {
        var b64 = Convert.ToBase64String(Encoding.UTF8.GetBytes(caddyfile));
        const string runningFormat = "{{.State.Running}}";
        var script = $$"""
            set -e
            d="$HOME/.shipright/proxy"
            mkdir -p "$d/data" "$d/config"
            echo '{{b64}}' | base64 -d > "$d/Caddyfile.tmp"
            running=$(docker inspect -f '{{runningFormat}}' {{ContainerName}} 2>/dev/null || true)
            if [ "$running" = "true" ]; then
              cp "$d/Caddyfile" "$d/Caddyfile.prev" 2>/dev/null || true
              mv "$d/Caddyfile.tmp" "$d/Caddyfile"
              if ! docker exec {{ContainerName}} caddy validate --config /etc/caddy/Caddyfile --adapter caddyfile >/dev/null; then
                if [ -f "$d/Caddyfile.prev" ]; then mv "$d/Caddyfile.prev" "$d/Caddyfile"; fi
                echo "The new proxy configuration was not valid; the previous one is still serving."
                exit 4
              fi
              docker exec {{ContainerName}} caddy reload --config /etc/caddy/Caddyfile --adapter caddyfile >/dev/null
              rm -f "$d/Caddyfile.prev"
              echo "Proxy reloaded for $(grep -c 'reverse_proxy' "$d/Caddyfile" 2>/dev/null || echo 0) public site(s)."
            else
              if ss -tln 2>/dev/null | grep -Eq ':(80|443)[[:space:]]'; then
                echo "Another service already listens on port 80 or 443. ShipRight left the proxy and the existing front door alone."
                exit 3
              fi
              docker run --rm -v "$d/Caddyfile.tmp:/etc/caddy/Caddyfile:ro" {{Image}} caddy validate --config /etc/caddy/Caddyfile --adapter caddyfile >/dev/null
              mv "$d/Caddyfile.tmp" "$d/Caddyfile"
              docker rm -f {{ContainerName}} >/dev/null 2>&1 || true
              docker run -d --name {{ContainerName}} --restart unless-stopped --network host \
                -v "$d:/etc/caddy:ro" \
                -v "$d/data:/data" \
                -v "$d/config:/config" \
                {{Image}} >/dev/null
              echo "Proxy started for $(grep -c 'reverse_proxy' "$d/Caddyfile" 2>/dev/null || echo 0) public site(s)."
            fi
            """;

        var lines = new List<string>();
        var exit = await ssh.RunAsync(server.Host, server.Username, server.SshKeyPath, script,
            line => { lock (lines) lines.Add(line); return Task.CompletedTask; },
            line => { lock (lines) lines.Add(line); return Task.CompletedTask; }, ct);

        var message = string.Join(" ", lines.Where(line => !string.IsNullOrWhiteSpace(line))).Trim();
        if (exit == 0) return new ProxyApplyResult(true, message);

        Log.Warning("Caddy proxy on {Host} did not update (exit {Exit}): {Message}", server.Host, exit, message);
        return new ProxyApplyResult(false, string.IsNullOrWhiteSpace(message)
            ? "The shared HTTPS proxy did not update. Check the server's Docker service and its port 80/443."
            : message);
    }
}

/// <summary>
/// Builds the full public-site list for a server from the projects that point at it and asks the installer to apply it.
/// The site list is the source of truth: a project that turns networking off disappears on the next deploy.
/// </summary>
public sealed class CaddyProxyService(
    IProjectStore projects, IServerStore servers, CaddyProxyInstaller installer)
{
    public async Task<ProxyApplyResult> SyncAsync(string projectId, CancellationToken ct = default)
    {
        var project = await projects.GetByIdAsync(projectId);
        if (project is null) return new(false, $"Project '{projectId}' not found.");

        var serverId = ServerId(project);
        if (string.IsNullOrWhiteSpace(serverId)) return new(true, "This project has no server to publish from.");
        var server = await servers.GetByIdAsync(serverId);
        if (server is null) return new(true, "The project's server record was not found.");

        var sites = new List<CaddySite>();
        foreach (var candidate in await projects.GetAllAsync())
        {
            var networking = candidate.Networking;
            if (networking is null || !networking.Enabled || string.IsNullOrWhiteSpace(networking.Hostname)) continue;
            if (!string.Equals(ServerId(candidate), serverId, StringComparison.OrdinalIgnoreCase)) continue;
            if (CaddyConfig.Problem(new CaddySite(networking.Hostname, networking.HostPort)) is not null) continue;
            sites.Add(new CaddySite(networking.Hostname, networking.HostPort));
        }

        if (sites.Count == 0)
            return new(true, "No public sites on this server; the proxy was left as it is.");

        var shared = sites.GroupBy(site => site.HostPort).FirstOrDefault(group => group.Count() > 1);
        if (shared is not null)
            return new(false, $"Two projects were given the same loopback port ({shared.Key}). Deploy one of them again to pick a new one.");

        var sameName = sites.GroupBy(site => site.Hostname, StringComparer.OrdinalIgnoreCase).FirstOrDefault(group => group.Count() > 1);
        if (sameName is not null)
            return new(false, $"Two projects were given the same public address ({sameName.Key}). Give one of them a different host name.");

        var result = await installer.ApplyAsync(server, CaddyConfig.Render(sites), ct);
        return result;
    }

    private static string ServerId(ProjectConfig project) =>
        string.IsNullOrWhiteSpace(project.Server.Id) ? project.ServerId : project.Server.Id;
}
