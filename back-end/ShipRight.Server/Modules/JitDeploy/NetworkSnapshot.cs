using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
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
        var tailscaleSsh = await BannerAsync(host, trace, ct);
        var checkRequired = tailscaleSsh && await TailscaleSshAsync(host, username, trace, ct);
        LocalFacts(host, trace);
        await TailscaleAsync(trace, ct);
        if (!checkRequired) await ServerFactsAsync(host, username, keyPath, trace, ct);
        else trace.Add("CHECK", "server", $"{username}@{host}:22", null, "skipped", 0,
            "Server facts were skipped because Tailscale SSH needs a browser approval first.");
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

    private static async Task<bool> BannerAsync(string host, NetworkTrace trace, CancellationToken ct)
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
            return tailscale;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            trace.Add("CHECK", "banner", $"{host}:22", null, "timeout", clock.ElapsedMilliseconds,
                "TCP connected but no SSH banner came back within the probe timeout.");
            return false;
        }
        catch (Exception ex)
        {
            trace.Add("CHECK", "banner", $"{host}:22", null, "failed", clock.ElapsedMilliseconds, null, ex.ToString());
            return false;
        }
    }

    /// <summary>
    /// Tailscale SSH check mode prints a browser URL before it waits. Run its own CLI briefly, capture that URL and
    /// stop; the person can approve it once and the check period then lets the deploy through.
    /// </summary>
    private sealed class SshProbe(Process process)
    {
        public Process Process { get; } = process;
        public StringBuilder Output { get; } = new();
        public string? Url { get; set; }
        public DateTimeOffset Started { get; } = DateTimeOffset.UtcNow;
    }

    private static readonly ConcurrentDictionary<string, SshProbe> TailscaleProbes = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Returns true when Tailscale SSH needs a browser approval. The probe process is deliberately left running for a
    /// few minutes: the approval page belongs to that session, so killing it immediately can invalidate the check the
    /// person is about to approve. If they approve, the probe's remote `true` completes and the next check sees accept.
    /// </summary>
    private static async Task<bool> TailscaleSshAsync(string host, string username, NetworkTrace trace, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) return false;

        var key = $"{username}@{host}";
        var clock = Stopwatch.StartNew();

        if (TailscaleProbes.TryGetValue(key, out var existing) && !existing.Process.HasExited)
        {
            if (existing.Url is not null)
            {
                trace.Add("CHECK", "tailscale-ssh", $"{key}:22", "tailscale-ssh", "check-required",
                    clock.ElapsedMilliseconds, $"Tailscale SSH needs approval. Open in a browser: {existing.Url}",
                    Raw(existing));
                return true;
            }

            trace.Add("CHECK", "tailscale-ssh", $"{key}:22", "tailscale-ssh", "waiting",
                clock.ElapsedMilliseconds, "A Tailscale SSH approval is already pending.", Raw(existing));
            return true;
        }

        var start = new ProcessStartInfo(SystemTailscale.ResolveCli())
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        start.ArgumentList.Add("ssh");
        start.ArgumentList.Add(key);
        start.ArgumentList.Add("true");

        var probe = new SshProbe(new Process { StartInfo = start });
        probe.Process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (probe.Output) probe.Output.AppendLine(e.Data); };
        probe.Process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (probe.Output) probe.Output.AppendLine(e.Data); };
        TailscaleProbes[key] = probe;

        try
        {
            probe.Process.Start();
            probe.Process.BeginOutputReadLine();
            probe.Process.BeginErrorReadLine();

            for (var i = 0; i < 15 && probe.Url is null; i++)
            {
                await Task.Delay(200, ct);
                probe.Url = FindUrl(Raw(probe));
                if (probe.Process.HasExited) break;
            }

            // Leave a pending check alive long enough for the person to approve it in the browser.
            _ = Task.Run(async () =>
            {
                await Task.Delay(TimeSpan.FromMinutes(10));
                try { if (!probe.Process.HasExited) probe.Process.Kill(entireProcessTree: true); } catch (Exception) { /* best effort */ }
                TailscaleProbes.TryRemove(key, out _);
            });

            if (probe.Url is not null)
            {
                trace.Add("CHECK", "tailscale-ssh", $"{key}:22", "tailscale-ssh", "check-required",
                    clock.ElapsedMilliseconds, $"Tailscale SSH needs approval. Open in a browser: {probe.Url}", Raw(probe));
                return true;
            }

            if (probe.Process.HasExited && probe.Process.ExitCode == 0)
            {
                trace.Add("CHECK", "tailscale-ssh", $"{key}:22", "tailscale-ssh", "ok",
                    clock.ElapsedMilliseconds, "Tailscale SSH accepted the connection.");
                return false;
            }

            trace.Add("CHECK", "tailscale-ssh", $"{key}:22", "tailscale-ssh", "waiting",
                clock.ElapsedMilliseconds, "Tailscale SSH did not return a check URL yet.", Raw(probe));
            return true;
        }
        catch (Exception ex)
        {
            trace.Add("CHECK", "tailscale-ssh", $"{key}:22", "tailscale-ssh", "failed",
                clock.ElapsedMilliseconds, null, ex.ToString());
            TailscaleProbes.TryRemove(key, out _);
            return false;
        }
    }

    private static string Raw(SshProbe probe)
    {
        lock (probe.Output) return probe.Output.ToString().Trim();
    }

    private static string? FindUrl(string text)
    {
        var match = Regex.Match(text, @"https://login\.tailscale\.com/a/[A-Za-z0-9_-]+");
        return match.Success ? match.Value : null;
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
