using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.JitDeploy;
using ShipRight.Modules.Projects;

namespace ShipRight.Tests.Modules.JitDeploy;

[TestClass]
public class JitRegistryModeTests
{
    private static readonly JitTarget Target = new("h", "u", "/k", "/home/deploy/shop");
    private const string EcrApi = "123456789012.dkr.ecr.us-east-1.amazonaws.com/shop/api";
    private const string EcrWeb = "123456789012.dkr.ecr.us-east-1.amazonaws.com/shop/web";

    private static JitDeployConfig RegistryConfig(bool enabled = true) => new()
    {
        Enabled = enabled,
        RepoUrl = "git@github.com:o/r.git",
        Branch = "master",
        ImageSource = JitImageSource.Registry,
        RegistryTag = "latest",
        ComposeFile = "docker-compose.yml",
        EnvFile = "/home/deploy/shop/.env",
        ComposeServices =
        [
            new JitConfiguredService("api", EcrApi, "API_TAG"),
            new JitConfiguredService("web", EcrWeb, "WEB_TAG"),
        ],
    };

    private static ProjectConfig RegistryProject() => new()
    {
        Id = "p1",
        Name = "Shop",
        Server = new ServerConfig
        {
            Host = "10.0.0.5", Username = "deploy", SshKeyPath = "/keys/k", RemoteWorkingDir = "/home/deploy/shop",
        },
    };

    private static JitDeployRequest Req() => new()
    {
        Target = Target,
        Project = "shop",
        RepoUrl = "git@github.com:o/r.git",
        Branch = "master",
        ImageSource = JitImageSource.Registry,
        RegistryTag = "latest",
        ComposeFile = "docker-compose.yml",
        Services = [new JitService("api", "API_TAG", EcrApi), new JitService("web", "WEB_TAG", EcrWeb)],
    };

    [TestMethod]
    public void Config_RegistryMode_DoesNotRequireADockerfile()
    {
        var problems = JitDeployConfigValidator.Validate(RegistryConfig());
        Assert.AreEqual(0, problems.Count, string.Join(" | ", problems.Select(p => p.Message)));
    }

    [TestMethod]
    public void Config_RegistryMode_StillValidatesTheRegistryTag()
    {
        var problems = JitDeployConfigValidator.Validate(RegistryConfig() with { RegistryTag = "bad tag" });
        Assert.IsTrue(problems.Any(p => p.Field == "registryTag"));
    }

    [TestMethod]
    public void Map_CarriesTheImageSourceAndRegistryTagToTheDeployRequest()
    {
        var map = JitDeployMapper.Map(RegistryProject(), RegistryConfig());
        Assert.IsTrue(map.Ok, string.Join(" | ", map.Problems));
        Assert.AreEqual(JitImageSource.Registry, map.Request!.ImageSource);
        Assert.AreEqual("latest", map.Request.RegistryTag);
        Assert.IsTrue(map.Request.Services.All(s => s.Recipe is null));
    }

    [TestMethod]
    public void EcrLogin_UsesTheInstanceRoleAndNeverContainsASecret()
    {
        var cmd = JitCommands.EcrLogin("123456789012.dkr.ecr.us-east-1.amazonaws.com", "us-east-1");
        StringAssert.Contains(cmd, "aws ecr get-login-password --region us-east-1");
        StringAssert.Contains(cmd, "docker login --username AWS --password-stdin 123456789012.dkr.ecr.us-east-1.amazonaws.com");
        Assert.IsFalse(cmd.Contains("password=", StringComparison.OrdinalIgnoreCase));
    }

    [TestMethod]
    public void RegistryPull_UsesTheRegistryTag_AndDigestPinsTheRunningImage()
    {
        var rig = new RegistryRig();
        var r = rig.Deploy(Req());

        Assert.AreEqual(JitOutcome.Deployed, r.Outcome, r.Message);
        Assert.IsTrue(rig.Remote.Events.Any(e => e == "ecr-login"), "ECR login happens before pulling");
        Assert.IsTrue(rig.Remote.Events.Contains("pull:api,web"), string.Join(" | ", rig.Remote.Events));
        Assert.IsFalse(rig.Remote.Events.Any(e => e.StartsWith("build:")), "no build runs in registry mode");
        Assert.IsFalse(rig.Remote.Events.Any(e => e.StartsWith("checkout:") is false && e.Contains("build:")));

        Assert.IsTrue(rig.Remote.Running["api"].Contains("@sha256:"), rig.Remote.Running["api"]);
        Assert.IsTrue(rig.Remote.Running["web"].Contains("@sha256:"), rig.Remote.Running["web"]);
        var state = rig.Remote.ReadState();
        var rel = state.Releases.Single();
        Assert.IsTrue(rel.Images.All(i => i.Contains("@sha256:")), string.Join(" | ", rel.Images));
        Assert.IsNotNull(rel.ImageBindings);
        Assert.AreEqual(2, rel.ImageBindings!.Count);
        Assert.IsTrue(rel.ImageBindings.All(b => !string.IsNullOrWhiteSpace(b.Revision)));
    }

    [TestMethod]
    public void RegistryPullFailure_LeavesTheRunningReleaseUntouched()
    {
        var rig = new RegistryRig();
        var first = rig.Deploy(Req());
        Assert.AreEqual(JitOutcome.Deployed, first.Outcome, first.Message);
        var before = rig.Remote.Running.ToDictionary(kv => kv.Key, kv => kv.Value);
        var current = rig.Remote.ReadState().CurrentTag;
        rig.Remote.Events.Clear(); rig.Remote.Writes.Clear(); rig.Remote.PullFails = true;
        rig.Remote.Branches["master"] = FakeRemote.Sha2;

        var r = rig.Deploy(Req());

        Assert.AreEqual(JitOutcome.FailedBeforeChange, r.Outcome, r.Message);
        Assert.IsFalse(rig.Remote.Events.Any(e => e.StartsWith("stop:") || e.StartsWith("start:")));
        CollectionAssert.AreEquivalent(before, rig.Remote.Running);
        var state = rig.Remote.ReadState();
        Assert.AreEqual(DeployPhase.Idle, state.Phase);
        Assert.AreEqual(current, state.CurrentTag);
    }

    [TestMethod]
    public async Task Rollback_ToARegistryReleaseWhoseImagesWerePruned_PullsTheRecordedDigestFirst()
    {
        var rig = new RegistryRig();
        var first = rig.Deploy(Req());
        Assert.AreEqual(JitOutcome.Deployed, first.Outcome, first.Message);
        rig.Remote.Branches["master"] = FakeRemote.Sha2;
        var second = rig.Deploy(Req());
        Assert.AreEqual(JitOutcome.Deployed, second.Outcome, second.Message);

        var state = rig.Remote.ReadState();
        var oldRelease = state.Releases.Single(r => r.Tag == "r1-aaaaaaa");
        foreach (var image in oldRelease.Images) rig.Remote.Images.Remove(image);
        rig.Remote.Events.Clear(); rig.Remote.Commands.Clear();

        var r = await rig.Deployer.RollbackToAsync(Req(), "r1-aaaaaaa", _ => Task.CompletedTask);

        Assert.AreEqual(JitOutcome.Deployed, r.Outcome, r.Message);
        Assert.IsTrue(rig.Remote.Events.Any(e => e.StartsWith("pull-exact:")), string.Join(" | ", rig.Remote.Events));
        foreach (var image in oldRelease.Images)
        {
            Assert.AreEqual(image, rig.Remote.Running.Single(kv => image.Contains("/" + kv.Key + "@") || image.Contains("/" + kv.Key + ":")).Value);
        }
        Assert.AreEqual("r1-aaaaaaa", rig.Remote.ReadState().CurrentTag);
    }

    private sealed class RegistryRig
    {
        public FakeRemote Remote { get; } = new();
        public FakeClock Clock { get; } = new();
        public JitDeployLock Lock { get; } = new();
        public JitDeployer Deployer => new(Remote, Clock, Lock);

        public JitDeployResult Deploy(JitDeployRequest req) =>
            Deployer.DeployAsync(req, _ => Task.CompletedTask).GetAwaiter().GetResult();
    }
}
