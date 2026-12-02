using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using ShipRight.Modules.Tailscale;
using ShipRight.Shared.Diagnostics;
using ShipRight.Shared.SshRunner;

namespace ShipRight.Modules.JitDeploy;

/// <summary>
/// Facts that tell a timeout apart: DNS, a direct TCP probe, this machine's port range and active connections, the
/// installed Tailscale state, and — when SSH works — the server's sshd limits, sockets, TIME_WAIT count, recent SSH log
/// and conntrack warnings. Every check is best effort and lands in the trace, so a failed probe never fails a deploy.
/// </summary>
public sealed class NetworkSnapshot(ISshRunner ssh)
{
    private const int ProbeTimeoutMs = 4_000;

    public async Task CaptureAsync(string host, string username, string keyPath, NetworkTrace trace, CancellationToken ct)
    {
        await DnsAsync(host, trace, ct);
        await TcpAsync(host, trace, ct);
        await BannerAsync(host, trace, ct);
        LocalFacts(host, trace);
        await TailscaleAsync(trace, ct);
        await ServerFactsAsync(host, username, keyPath, trace, ct);
    }

    private static async Task DnsAsync(string host, NetworkTrace trace, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        try
        {
            if (IPAddress.TryParse(host, out var ip))
            {
                trace.Add("CHECK", "dns", host, null, "ip", clock.ElapsedMilliseconds, ip.ToString());
                return;
            }
            var addresses = await Dns.GetHostAddressesAsync(host, ct);
            trace.Add("CHECK", "dns", host, null, addresses.Length > 0 ? "ok" : "empty",
                clock.ElapsedMilliseconds, string.Join(", ", addresses.Select(a => a.ToString())));
        }
        catch (Exception ex)
        {
            trace.Add("CHECK", "dns", host, null, "failed", clock.ElapsedMilliseconds, null, ex.ToString());
        }
    }

    private static async Task TcpAsync(string host, NetworkTrace trace, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ProbeTimeoutMs);
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(host, 22, timeout.Token);
            trace.Add("CHECK", "tcp22", $"{host}:22", null, "ok", clock.ElapsedMilliseconds,
                $"connected from {client.Client.LocalEndPoint}");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            trace.Add("CHECK", "tcp22", $"{host}:22", null, "timeout", clock.ElapsedMilliseconds,
                $"No TCP connection within {ProbeTimeoutMs}ms.");
        }
        catch (Exception ex)
        {
            trace.Add("CHECK", "tcp22", $"{host}:22", null, "failed", clock.ElapsedMilliseconds, null, ex.ToString());
        }
    }

    private static async Task BannerAsync(string host, NetworkTrace trace, CancellationToken ct)
    {
        var clock = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(ProbeTimeoutMs);
        try
        {
            using var client = new TcpClient();
            await client.ConnectAsync(host, 22, timeout.Token);
            await using var stream = client.GetStream();
            var buffer = new byte[256];
            var read = await stream.ReadAsync(buffer, timeout.Token);
            var banner = Encoding.ASCII.GetString(buffer, 0, read).Trim();
            var tailscale = banner.Contains("Tailscale", StringComparison.OrdinalIgnoreCase);
            trace.Add("CHECK", "banner", $"{host}:22", tailscale ? "tailscale-ssh" : null,
                tailscale ? "tailscale-ssh" : "ok", clock.ElapsedMilliseconds,
                tailscale
                    ? "Tailscale SSH is answering. Regular SSH keys are not used; turn Tailscale SSH off on the server or set its SSH ACL rule to accept."
                    : banner);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            trace.Add("CHECK", "banner", $"{host}:22", null, "timeout", clock.ElapsedMilliseconds,
                "TCP connected but no SSH banner came back within the probe timeout.");
        }
        catch (Exception ex)
        {
            trace.Add("CHECK", "banner", $"{host}:22", null, "failed", clock.ElapsedMilliseconds, null, ex.ToString());
        }
    }

    private static void LocalFacts(string host, NetworkTrace trace)
    {
        try
        {
            var target = host;
            if (!IPAddress.TryParse(host, out _))
            {
                try { target = Dns.GetHostAddresses(host).FirstOrDefault()?.ToString() ?? host; }
                catch (Exception) { /* the DNS event already carries the failure */ }
            }

            var connections = IPGlobalProperties.GetIPGlobalProperties().GetActiveTcpConnections();
            var toTarget = connections.Count(c => string.Equals(c.RemoteEndPoint.Address.ToString(), target, StringComparison.OrdinalIgnoreCase));
            trace.Add("CHECK", "connections", $"{host}:22", null, "ok", 0,
                $"{toTarget} active TCP connection(s) to the target; {connections.Length} active in total.");

            var range = OperatingSystem.IsWindows() ? Run("netsh", ["int", "ipv4", "show", "dynamicport", "tcp"]) : File.ReadAllText("/proc/sys/net/ipv4/ip_local_port_range").Trim();
            trace.Add("CHECK", "local-ports", Environment.MachineName, null, "ok", 0, range);
        }
        catch (Exception ex)
        {
            trace.Add("CHECK", "local-facts", Environment.MachineName, null, "failed", 0, null, ex.ToString());
        }
    }

    private static async Task TailscaleAsync(NetworkTrace trace, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return;
        var clock = Stopwatch.StartNew();
        var status = await SystemTailscale.ReadAsync(ct);
        trace.Add("CHECK", "tailscale", "local", status.Online ? "system-tailscale" : null,
            status.Online ? "ok" : "offline", clock.ElapsedMilliseconds,
            $"available={status.Available}; tailnet={status.Tailnet ?? "(unknown)"}; {status.Error}".Trim());
    }

    private async Task ServerFactsAsync(string host, string username, string keyPath, NetworkTrace trace, CancellationToken ct)
    {
        const string script =
            "printf '%s\\n' '--- sshd ---'; " +
            "(sudo -n sshd -T 2>/dev/null || sshd -T 2>/dev/null) | grep -Ei 'maxstartups|maxsessions' || echo 'sshd -T unavailable (needs root)'; " +
            "printf '%s\\n' '--- sockets ---'; ss -s; " +
            "printf '%s\\n' '--- timewait ---'; ss -tan state time-wait 2>/dev/null | wc -l; " +
            "printf '%s\\n' '--- ports ---'; cat /proc/sys/net/ipv4/ip_local_port_range 2>/dev/null; " +
            "printf '%s\\n' '--- ssh log ---'; (journalctl -u ssh --since '15 min ago' --no-pager 2>/dev/null || tail -n 80 /var/log/auth.log 2>/dev/null) | tail -n 60; " +
            "printf '%s\\n' '--- conntrack ---'; (dmesg 2>/dev/null | grep -i conntrack | tail -n 20 || true)";

        var lines = new List<string>();
        var clock = Stopwatch.StartNew();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            var exit = await ssh.RunAsync(host, username, keyPath, script,
                line => { lock (lines) lines.Add(line); return Task.CompletedTask; },
                line => { lock (lines) lines.Add(line); return Task.CompletedTask; },
                timeout.Token);
            trace.Add("CHECK", "server", $"{username}@{host}:22", null, exit == 0 ? "ok" : "exit",
                clock.ElapsedMilliseconds, "sshd, sockets, time-wait, ports, ssh log, conntrack",
                string.Join("\n", lines.TakeLast(100)), exit);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            trace.Add("CHECK", "server", $"{username}@{host}:22", null, "timeout", clock.ElapsedMilliseconds,
                "Server facts did not return within 20s.", string.Join("\n", lines.TakeLast(40)));
        }
        catch (Exception ex)
        {
            trace.Add("CHECK", "server", $"{username}@{host}:22", null, "failed", clock.ElapsedMilliseconds,
                null, ex.ToString());
        }
    }

    private static string Run(string file, string[] args)
    {
        var start = new ProcessStartInfo(file)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);
        using var process = Process.Start(start);
        if (process is null) return "(could not start)";
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit(5_000);
        return (output + process.StandardError.ReadToEnd()).Trim();
    }
}
