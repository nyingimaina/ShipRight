using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Ai;

namespace ShipRight.Tests.Modules.Ai;

// A deployment without SHIPRIGHT__SECRETS__KEY must still be able to store keys: the server makes one on first use.
// The file is the root key; each company's data key is derived from it, so the root never has to be typed in.
[TestClass]
public class SecretProtectorProviderTests
{
    private string _dir = null!;

    [TestInitialize]
    public void CreateDirectory()
    {
        _dir = Path.Combine(Path.GetTempPath(), "shipright-secrets-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
    }

    [TestCleanup]
    public void RemoveDirectory()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (Exception) { }
    }

    private string KeyPath => Path.Combine(_dir, "secrets.key");

    [TestMethod]
    public void WithNoEnvironmentKey_TheServerMakesOneAndKeepsIt()
    {
        var first = new SecretProtectorProvider(null, KeyPath);

        Assert.IsTrue(first.IsConfigured);
        Assert.AreEqual("server", first.Source);
        Assert.IsTrue(File.Exists(KeyPath), "the key is kept for the next start");

        var second = new SecretProtectorProvider(null, KeyPath);
        var context = new SecretContext("row", "company-a", "0", "company-a", "openai-compatible");
        var sealedValue = first.Get().Protect("sk-secret", context);
        Assert.AreEqual("sk-secret", second.Get().Unprotect(sealedValue, context));
    }

    [TestMethod]
    public void AnEnvironmentKey_WinsOverTheServerFile()
    {
        var value = Convert.ToBase64String(Enumerable.Repeat((byte)9, 32).ToArray());
        var provider = new SecretProtectorProvider(value, KeyPath);

        Assert.IsTrue(provider.IsConfigured);
        Assert.AreEqual("environment", provider.Source);
        Assert.IsFalse(File.Exists(KeyPath), "an environment key is never copied to disk");
    }

    [TestMethod]
    public void EnsureManagedKey_IsIdempotent_AndNeverReplacesAKey()
    {
        var provider = new SecretProtectorProvider(null, KeyPath);
        var before = File.ReadAllText(KeyPath);

        Assert.IsFalse(provider.EnsureManagedKey());
        Assert.AreEqual(before, File.ReadAllText(KeyPath));
    }

    [TestMethod]
    public void AddCompanyIsolation_EachCompanyGetsItsOwnDataKey()
    {
        var provider = new SecretProtectorProvider(null, KeyPath);
        var protector = provider.Get();
        var a = new SecretContext("row", "company-a", "0", "company-a", "openai-compatible");
        var b = new SecretContext("row", "company-b", "0", "company-b", "openai-compatible");
        var sealedValue = protector.Protect("sk-secret", a);

        Assert.ThrowsException<System.Security.Cryptography.CryptographicException>(
            () => protector.Unprotect(sealedValue, b));
    }

    [TestMethod]
    public void ADamagedFile_IsReported_AndTheNextButtonCanReplaceIt()
    {
        File.WriteAllText(KeyPath, "not-a-key");
        var provider = new SecretProtectorProvider(null, KeyPath);

        Assert.IsFalse(provider.IsConfigured);
        StringAssert.Contains(provider.Problem, "32 bytes");

        Assert.IsTrue(provider.EnsureManagedKey());
        Assert.IsTrue(provider.IsConfigured);
        Assert.IsTrue(Directory.GetFiles(_dir, "secrets.key.damaged-*").Length == 1, "the old bytes are kept aside");
    }

    [TestMethod]
    public void ABadEnvironmentValue_IsNeverSilentlyReplaced()
    {
        var provider = new SecretProtectorProvider("not-a-key", KeyPath);

        Assert.IsFalse(provider.IsConfigured);
        Assert.IsFalse(provider.EnsureManagedKey());
        Assert.IsFalse(File.Exists(KeyPath), "only the operator can fix an environment value");
        StringAssert.Contains(provider.Problem, "32 bytes");
    }
}
