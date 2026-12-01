using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.ServerNetwork;
using ShipRight.Modules.Tailscale;

namespace ShipRight.Tests.Modules.Tailscale;

[TestClass]
public class TailnetManagerCleanupTests
{
    private sealed class EmptyStore : ITailnetStore
    {
        public Task<List<TailnetConnection>> GetAllAsync() => Task.FromResult(new List<TailnetConnection>());
        public Task<TailnetConnection?> GetByIdAsync(string id) => Task.FromResult<TailnetConnection?>(null);
        public Task SaveAsync(TailnetConnection connection) => Task.CompletedTask;
        public Task DeleteAsync(string id) => Task.CompletedTask;
    }

    [TestMethod]
    public async Task RemoveAsync_DeletesTheStateKeptForThatNetworkOnly()
    {
        var dataDir = Path.Combine(Path.GetTempPath(), "shipright-tailnet-clean-" + Guid.NewGuid().ToString("N"));
        var company = Guid.NewGuid().ToString("N");
        var removed = Path.Combine(dataDir, "tailscale", company, "removed-network");
        var kept = Path.Combine(dataDir, "tailscale", company, "other-network");
        Directory.CreateDirectory(removed);
        Directory.CreateDirectory(kept);
        await File.WriteAllTextAsync(Path.Combine(removed, "ts.state"), "state");
        await File.WriteAllTextAsync(Path.Combine(kept, "ts.state"), "state");

        var manager = new TailnetManager(new EmptyStore(), new TailscaleOAuthKeyMinter(), dataDir: dataDir);

        await manager.RemoveAsync("removed-network");

        Assert.IsFalse(Directory.Exists(removed), "the removed network's state must not be left on disk");
        Assert.IsTrue(Directory.Exists(kept), "another network's state must be untouched");

        Directory.Delete(dataDir, recursive: true);
    }

    [TestMethod]
    public void SocketPath_IsANamedPipeOnWindows_AndAFileElsewhere()
    {
        var root = Path.Combine(Path.GetTempPath(), "shipright-tailnet-socket");
        var path = TailnetManager.SocketPathFor("abc-123", root);

        if (OperatingSystem.IsWindows())
            StringAssert.StartsWith(path, @"\\.\pipe\shipright-");
        else
            Assert.AreEqual(Path.Combine(root, "ts.sock"), path);
    }

    [TestMethod]
    public void SocketReady_IsFalseForAMissingSocket()
    {
        Assert.IsFalse(TailnetManager.SocketReady(Path.Combine(Path.GetTempPath(), "missing-" + Guid.NewGuid().ToString("N"))));
    }

    [TestMethod]
    public void AnOAuthClientSecret_IsNotAcceptedAsAnAuthKey()
    {
        var problem = TailnetRouter.SecretProblem("tskey-client-example", null, null);

        Assert.IsNotNull(problem);
        StringAssert.Contains(problem, "OAuth client secret");
        Assert.IsNull(TailnetRouter.SecretProblem("tskey-auth-example", null, null));
        Assert.IsNull(TailnetRouter.SecretProblem("", "client-id", "tskey-client-example"));
    }

    [TestMethod]
    public void ARefusedTag_SaysWhereToAllowIt()
    {
        var message = TailscaleOAuthKeyMinter.DescribeKeyFailure(
            System.Net.HttpStatusCode.BadRequest,
            "-",
            ["tag:shipright"],
            "{\"message\":\"requested tags [tag:shipright] are invalid or not permitted\"}");

        StringAssert.Contains(message, "tag:shipright");
        StringAssert.Contains(message, "tagOwners");
        StringAssert.Contains(message, "trust credential");
    }

    [TestMethod]
    public void AChangedTagOrSecret_StartsANewSession()
    {
        var original = new TailnetConnection
        {
            Id = "t1", Name = "Nyingi", Tailnet = "-", Tags = "tag:shipright",
            OAuthClientId = "client", OAuthClientSecret = "secret",
        };

        Assert.IsTrue(TailnetManager.SameConnection(original, original with { Name = "Renamed" }), "a label alone keeps the node");
        Assert.IsFalse(TailnetManager.SameConnection(original, original with { Tags = "tag:servers" }));
        Assert.IsFalse(TailnetManager.SameConnection(original, original with { OAuthClientSecret = "new-secret" }));
        Assert.IsFalse(TailnetManager.SameConnection(original, original with { Tailnet = "example.com" }));
    }

    [TestMethod]
    public void AStoredSecret_IsShownOnlyAsAPrefixAndSuffix()
    {
        const string key = "tskey-auth-1234567890wxyz";
        var masked = TailnetRouter.Mask(key);

        Assert.AreEqual("tskey-auth-1…wxyz", masked);
        Assert.IsFalse(masked!.Contains("234567890"));
        Assert.IsNull(TailnetRouter.Mask(""));
    }
}
