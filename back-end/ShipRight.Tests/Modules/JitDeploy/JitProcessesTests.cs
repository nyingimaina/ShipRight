using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.JitDeploy;
using ShipRight.Shared.SshRunner;

namespace ShipRight.Tests.Modules.JitDeploy;

[TestClass]
public class JitProcessesTests
{
    private const string Dir = "/home/ubuntu/lucent-ledgers.docker";
    private static readonly JitTarget Target = new("h", "u", "/k", Dir);

    private static readonly string[] PsLines =
    [
        $" 796289  796289 36:18 docker compose -p lucent-ledger-app -f {Dir}/repo/docker-compose.yml build --progress=plain",
        $" 802826  802803 12:34 /usr/libexec/docker/cli-plugins/docker-buildx bake --file - --allow fs.read={Dir}/repo/back-end",
        " 999  999 00:05 docker compose -p other -f /srv/other/docker-compose.yml build",
        " 1000 1000 01:02 bash -c ps -eo pid=,pgid=,etime=,args=",
        $" 4242  4242 1-02:03:04 docker compose -p lucent-ledger-app -f {Dir}/repo/docker-compose.yml build",
        "not a process line",
    ];

    [TestMethod]
    public void ListsOnlyBuildProcessesThatBelongToThisProject()
    {
        var found = JitProcesses.Parse(PsLines, Dir, "lucent-ledger-app");

        CollectionAssert.AreEquivalent(new[] { 796289, 802826, 4242 }, found.Select(p => p.Pid).ToList());
        Assert.AreEqual(36 * 60 + 18, found.Single(p => p.Pid == 796289).AgeSeconds);
        Assert.AreEqual((int)new TimeSpan(1, 2, 3, 4).TotalSeconds, found.Single(p => p.Pid == 4242).AgeSeconds);
    }

    [TestMethod]
    public async Task Stop_OnlyActsOnAProcessInAFreshListing()
    {
        var ssh = new ScriptedSsh();
        var (ok, _) = await JitProcesses.StopAsync(ssh, Target, "lucent-ledger-app", 796289, default);

        Assert.IsTrue(ok);
        var kill = ssh.Commands.Single(c => c.StartsWith("kill "));
        StringAssert.Contains(kill, "kill -TERM -796289");
        StringAssert.Contains(kill, "kill -KILL -796289");
    }

    [TestMethod]
    public async Task Stop_RefusesAProcessThatIsNotInTheListing()
    {
        var ssh = new ScriptedSsh();
        var (ok, message) = await JitProcesses.StopAsync(ssh, Target, "lucent-ledger-app", 1234, default);

        Assert.IsFalse(ok);
        StringAssert.Contains(message, "no longer running");
        Assert.IsFalse(ssh.Commands.Any(c => c.StartsWith("kill ")));
    }

    private sealed class ScriptedSsh : ISshRunner
    {
        public List<string> Commands { get; } = [];

        public Task<int> RunAsync(string host, string username, string keyPath, string command,
            Func<string, Task>? onOutput = null, Func<string, Task>? onStderr = null, CancellationToken ct = default)
        {
            Commands.Add(command);
            if (command.Contains("ps -eo"))
                foreach (var line in PsLines) onOutput?.Invoke(line);
            return Task.FromResult(0);
        }
    }
}
