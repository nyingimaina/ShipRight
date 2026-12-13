using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.JitDeploy;
using ShipRight.Shared.SshRunner;

namespace ShipRight.Tests.Modules.JitDeploy;

[TestClass]
public class JitLegacyTests
{
    private static readonly JitTarget Target = new("server", "ubuntu", "/key", "/home/ubuntu/app");

    [TestMethod]
    public async Task ListsRunningContainersThatAreNotThisProjectsOwn()
    {
        var ssh = new ScriptedSsh(command => command.StartsWith("docker ps")
            ?
            [
                """{"Names":"lucent-nginx","Image":"nginx:1.16.0","State":"running","Labels":"","Ports":"0.0.0.0:80->80/tcp, :::80->80/tcp"}""",
                """{"Names":"own","Image":"app:r1","State":"running","Labels":"com.docker.compose.project=lucent-ledger-app","Ports":""}""",
                """{"Names":"gone","Image":"x","State":"exited","Labels":"","Ports":""}""",
                """{"Names":"lucent-ledger-backend","Image":"x","State":"restarting","Labels":"","Ports":"0.0.0.0:5136->5136/tcp"}""",
            ]
            : []);

        var found = await JitLegacy.ListAsync(ssh, Target, "lucent-ledger-app", default);

        CollectionAssert.AreEquivalent(
            new[] { "lucent-nginx", "lucent-ledger-backend" },
            found.Select(container => container.Name).ToList());
        CollectionAssert.AreEquivalent(
            new[] { 80 },
            found.Single(container => container.Name == "lucent-nginx").PublishedPorts.ToList());
    }

    [TestMethod]
    public async Task StopQuotesNamesAndDropsAnythingThatIsNotAContainerName()
    {
        var ssh = new ScriptedSsh(_ => []);

        await JitLegacy.StopAsync(ssh, Target, ["ok-name", "bad; rm -rf /"], default);

        var command = ssh.Commands.Last();
        StringAssert.Contains(command, "docker stop 'ok-name'");
        Assert.IsFalse(command.Contains("rm -rf", StringComparison.Ordinal), "only plain container names reach the shell");
    }

    private sealed class ScriptedSsh(Func<string, string[]> output) : ISshRunner
    {
        public List<string> Commands { get; } = [];

        public Task<int> RunAsync(string host, string username, string keyPath, string command,
            Func<string, Task>? onOutput = null, Func<string, Task>? onStderr = null, CancellationToken ct = default)
        {
            Commands.Add(command);
            foreach (var line in output(command)) onOutput?.Invoke(line);
            return Task.FromResult(0);
        }
    }
}
