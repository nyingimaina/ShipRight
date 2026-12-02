using System.Diagnostics;
using ShipRight.Shared.Diagnostics;
using ShipRight.Shared.SshRunner;

namespace ShipRight.Modules.ServerNetwork;

/// <summary>
/// Keeps every existing ISshRunner caller unchanged while allowing a route resolver to switch the transport.
/// Direct routes pass straight through to the original runner.
/// </summary>
public sealed class NetworkAwareSshRunner(
    ISshRunner inner,
    IServerNetworkResolver resolver,
    IServerRoutedSshRunner routed) : ISshRunner
{
    public async Task<int> RunAsync(
        string host, string username, string keyPath, string command,
        Func<string, Task>? onOutput = null, Func<string, Task>? onStderr = null,
        CancellationToken ct = default)
    {
        var trace = NetworkTraceContext.Current;
        var endpoint = $"{username}@{host}:22";
        var clock = Stopwatch.StartNew();

        ServerRoute route;
        try
        {
            route = await resolver.ResolveForHostAsync(host, ct);
        }
        catch (Exception ex)
        {
            trace?.Add("SSH", "route", endpoint, null, "failed", clock.ElapsedMilliseconds, "Choosing a route failed.", ex.ToString());
            throw;
        }

        var routeText = route.Proxy is null ? "direct" : $"socks5 {route.Proxy.Host}:{route.Proxy.Port}";
        trace?.Add("SSH", "route", endpoint, routeText, "ok", clock.ElapsedMilliseconds);

        clock.Restart();
        try
        {
            var exit = route.Proxy is null
                ? await inner.RunAsync(host, username, keyPath, command, onOutput, onStderr, ct)
                : await routed.RunAsync(route, username, keyPath, command, onOutput, onStderr, ct);
            trace?.Add("SSH", "exec", endpoint, routeText, exit == 0 ? "ok" : "exit",
                clock.ElapsedMilliseconds, command, null, exit);
            return exit;
        }
        catch (Exception ex)
        {
            var raw = ex.ToString();
            var detail = command;
            if (raw.Contains("NoneAuthenticationMethod", StringComparison.Ordinal))
                detail += "\nHint: TCP and SSH connected, but authentication did not answer. " +
                          "If the server runs Tailscale SSH, turn it off or set its SSH ACL rule to accept.";
            trace?.Add("SSH", "exec", endpoint, routeText, "failed", clock.ElapsedMilliseconds, detail, raw);
            throw;
        }
    }
}
