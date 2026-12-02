using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.ServerNetwork;
using ShipRight.Shared.Diagnostics;
using ShipRight.Shared.SshRunner;

namespace ShipRight.Tests.Modules.Diagnostics;

// The trace is what a person sends from another machine. It must name the exact operation and raw failure, and it must
// never carry a credential.
[TestClass]
public class NetworkTraceTests
{
    [TestMethod]
    public void Render_NamesTheRouteOutcomeAndRawReason()
    {
        var trace = new NetworkTrace();
        trace.Add("SSH", "route", "ubuntu@100.121.70.4:22", "system-tailscale", "ok", 12);
        trace.Add("SSH", "exec", "ubuntu@100.121.70.4:22", "system-tailscale", "failed", 20431,
            "git fetch origin", "SshConnectionException: Session operation has timed out\nSocketException: timed out");

        var text = trace.Render();

        StringAssert.Contains(text, "ubuntu@100.121.70.4:22");
        StringAssert.Contains(text, "route=system-tailscale");
        StringAssert.Contains(text, "FAILED 20431ms");
        StringAssert.Contains(text, "SshConnectionException: Session operation has timed out");
        StringAssert.Contains(text, "SocketException: timed out");
    }

    [TestMethod]
    public void Render_RemovesCredentialsFromCommandsAndBodies()
    {
        var trace = new NetworkTrace();
        trace.Add("HTTP", "GET", "https://user:ghp_secret@github.com/o/r.git", null, "failed", 10,
            "Authorization: Bearer abc.def.ghi\npassword=hunter2\ntoken=ghp_1234567890");

        var text = trace.Render();

        Assert.IsFalse(text.Contains("user:ghp_secret"));
        Assert.IsFalse(text.Contains("abc.def.ghi"));
        Assert.IsFalse(text.Contains("hunter2"));
        Assert.IsFalse(text.Contains("ghp_1234567890"));
        StringAssert.Contains(text, "https://***@github.com/o/r.git");
    }

    [TestMethod]
    public void Environment_RecordsWhetherTheProcessIsElevated()
    {
        var trace = new NetworkTrace();
        trace.AddEnvironment();

        StringAssert.Contains(trace.Render(), "os=");
        StringAssert.Contains(trace.Render(), "admin=");
    }

    [TestCleanup]
    public void ClearTrace() => NetworkTraceContext.Current = null;

    private sealed class Resolver : IServerNetworkResolver
    {
        public Task<ServerRoute> ResolveAsync(ShipRight.Modules.Projects.ServerConfig server, CancellationToken ct = default) =>
            Task.FromResult(new ServerRoute(server.Host, 22));
        public Task<ServerRoute> ResolveForHostAsync(string host, CancellationToken ct = default) =>
            Task.FromResult(new ServerRoute(host, 22));
    }

    private sealed class FailingSsh : ISshRunner
    {
        public Task<int> RunAsync(string host, string username, string keyPath, string command,
            Func<string, Task>? onOutput = null, Func<string, Task>? onStderr = null, CancellationToken ct = default) =>
            throw new TimeoutException("Session operation has timed out");
    }

    private sealed class UnusedRouted : IServerRoutedSshRunner
    {
        public Task<int> RunAsync(ServerRoute route, string username, string keyPath, string command,
            Func<string, Task>? onOutput = null, Func<string, Task>? onStderr = null, CancellationToken ct = default) =>
            throw new InvalidOperationException("not used");
    }

    [TestMethod]
    public async Task SshFailure_RecordsTheRouteAndTheRawReason()
    {
        var trace = new NetworkTrace();
        NetworkTraceContext.Current = trace;
        var runner = new NetworkAwareSshRunner(new FailingSsh(), new Resolver(), new UnusedRouted());

        await Assert.ThrowsExceptionAsync<TimeoutException>(() =>
            runner.RunAsync("100.121.70.4", "ubuntu", "key", "git fetch origin", null, null));

        var text = trace.Render();
        StringAssert.Contains(text, "ubuntu@100.121.70.4:22");
        StringAssert.Contains(text, "route=direct");
        StringAssert.Contains(text, "FAILED");
        StringAssert.Contains(text, "TimeoutException: Session operation has timed out");
    }
}
