using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Shared.Security;

namespace ShipRight.Tests.Modules.Security;

[TestClass]
public class CloudPathTests
{
    private static readonly string Data = Path.Combine(Path.GetTempPath(), "sr-data");
    private static string Key(string name) => Path.Combine(Data, "ssh", name + ".pem");

    private static async Task<string?> Refusal(object body, string[]? owned = null, string[]? saved = null)
    {
        var policy = new CloudPathPolicy(Data, Path.Combine(Path.GetTempPath(), "sr-app"));
        return await policy.RefusalAsync(JsonSerializer.SerializeToElement(body),
            id => Task.FromResult((owned ?? []).Contains(id)),
            () => Task.FromResult<IReadOnlyCollection<string>>(saved ?? []));
    }

    [TestMethod]
    public async Task AKeyShipRightMadeForThisCompany_IsAccepted()
    {
        Assert.IsNull(await Refusal(new { sshKeyPath = Key("p1") }, owned: ["p1"]));
        Assert.IsNull(await Refusal(new { server = new { SshKeyPath = Key("server-s1") } }, owned: ["server-s1"]));
        Assert.IsNull(await Refusal(new { sshKeyPath = "" }));
    }

    [TestMethod]
    public async Task AnotherCompanysKey_IsRefused() =>
        Assert.IsNotNull(await Refusal(new { sshKeyPath = Key("p2") }, owned: ["p1"]));

    [TestMethod]
    public async Task AnyOtherFile_IsRefused_EvenWhenNested()
    {
        Assert.IsNotNull(await Refusal(new { sshKeyPath = "/etc/shadow" }));
        Assert.IsNotNull(await Refusal(new { items = new[] { new { keyPath = Path.Combine(Data, "master.key") } } }));
        Assert.IsNotNull(await Refusal(new { sshKeyPath = Path.Combine(Data, "ssh", "..", "master.key") }, owned: ["p1"]));
    }

    [TestMethod]
    public async Task AKeyPathAlreadySaved_StaysEditable() =>
        Assert.IsNull(await Refusal(new { sshKeyPath = "/keys/mine.pem" }, saved: ["/keys/mine.pem"]));

    [TestMethod]
    public async Task ASqlFileOnTheShipRightServer_IsRefused() =>
        Assert.IsNotNull(await Refusal(new { localSqlPath = "/tmp/x.sql" }));

    [TestMethod]
    public async Task BuildPaths_MayNotPointAtShipRightsOwnFiles()
    {
        Assert.IsNotNull(await Refusal(new { versionFilePath = Path.Combine(Data, "master.key") }));
        Assert.IsNotNull(await Refusal(new { repoPath = Data }));
        Assert.IsNull(await Refusal(new { repoPath = Path.Combine(Path.GetTempPath(), "somewhere-else") }));
    }

    [DataTestMethod]
    [DataRow("shop", false)]
    [DataRow("../../x", true)]
    [DataRow("a\\b", true)]
    public void ADatabaseNameInTheAddress_CannotClimbFolders(string value, bool refused) =>
        Assert.AreEqual(refused, ContainerNameGuard.IsTraversal(value));
}
