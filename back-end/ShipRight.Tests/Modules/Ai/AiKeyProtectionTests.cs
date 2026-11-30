using System.Security.Cryptography;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Ai;

namespace ShipRight.Tests.Modules.Ai;

[TestClass]
public class AiKeyProtectionTests
{
    private static readonly byte[] Kek = Enumerable.Range(0, 32).Select(i => (byte)i).ToArray();

    private static SecretContext Context(string row = "row-1", string company = "company-a") =>
        new(row, company, "2", company, "openai-compatible");

    [TestMethod]
    public void ASecret_RoundTrips()
    {
        var protector = new SecretProtector(Kek);
        var context = Context();

        var sealedValue = protector.Protect("sk-super-secret", context);

        Assert.AreEqual("sk-super-secret", protector.Unprotect(sealedValue, context));
        Assert.AreNotEqual("sk-super-secret", Convert.ToBase64String(sealedValue.Ciphertext));
        Assert.AreEqual(12, sealedValue.Nonce.Length);
    }

    [TestMethod]
    public void AnotherCompany_CannotReadIt()
    {
        var protector = new SecretProtector(Kek);
        var sealedValue = protector.Protect("sk-super-secret", Context(company: "company-a"));

        Assert.ThrowsException<CryptographicException>(() =>
            protector.Unprotect(sealedValue, Context(company: "company-b")));
    }

    [TestMethod]
    public void ACopiedRow_CannotBeReadUnderAnotherId()
    {
        var protector = new SecretProtector(Kek);
        var sealedValue = protector.Protect("sk-super-secret", Context(row: "row-1"));

        // A database administrator moves the blob to another row: the bound context no longer matches.
        Assert.ThrowsException<CryptographicException>(() =>
            protector.Unprotect(sealedValue, Context(row: "row-2")));
    }

    [TestMethod]
    public void TamperedCiphertext_IsRefused()
    {
        var protector = new SecretProtector(Kek);
        var context = Context();
        var sealedValue = protector.Protect("sk-super-secret", context);
        sealedValue.Ciphertext[0] ^= 0xFF;

        Assert.ThrowsException<CryptographicException>(() => protector.Unprotect(sealedValue, context));
    }

    [TestMethod]
    public void AnotherKeyEncryptionKey_IsRefused()
    {
        var one = new SecretProtector(Kek);
        var other = new SecretProtector(Enumerable.Repeat((byte)7, 32).ToArray());
        var context = Context();

        Assert.ThrowsException<CryptographicException>(() =>
            other.Unprotect(one.Protect("sk-super-secret", context), context));
    }

    [DataTestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("not-base64")]
    [DataRow("c2hvcnQ=")] // "short"
    public void ABadKey_IsRefusedWithAPlainMessage(string? value)
    {
        var error = Assert.ThrowsException<InvalidOperationException>(() => SecretProtector.ParseKey(value));

        StringAssert.Contains(error.Message, "SHIPRIGHT__SECRETS__KEY");
    }

    [TestMethod]
    public void A32ByteBase64Key_IsAccepted()
    {
        var key = SecretProtector.ParseKey(Convert.ToBase64String(Kek));

        CollectionAssert.AreEqual(Kek, key);
    }
}

[TestClass]
public class AiEndpointGuardTests
{
    [DataTestMethod]
    [DataRow("https://api.openai.com/v1")]
    [DataRow("https://openrouter.ai/api/v1")]
    [DataRow("https://8.8.8.8/v1")]
    public void PublicHttpsAddresses_AreAllowed(string url)
    {
        Assert.AreEqual(url, AiEndpointGuard.Validate(url).ToString());
    }

    [DataTestMethod]
    [DataRow("http://api.openai.com/v1")]
    [DataRow("ftp://api.openai.com/v1")]
    [DataRow("https://127.0.0.1/v1")]
    [DataRow("https://10.0.0.5/v1")]
    [DataRow("https://192.168.1.10/v1")]
    [DataRow("https://172.16.0.1/v1")]
    [DataRow("https://169.254.169.254/latest/meta-data")]
    [DataRow("https://[::1]/v1")]
    [DataRow("https://[fd00::1]/v1")]
    [DataRow("https://something.internal/v1")]
    [DataRow("https://printer.local/v1")]
    [DataRow("not a url")]
    [DataRow("")]
    public void UnsafeAddresses_AreRefused(string url)
    {
        Assert.ThrowsException<InvalidOperationException>(() => AiEndpointGuard.Validate(url));
    }

    [DataTestMethod]
    [DataRow("http://localhost:11434/v1")]
    [DataRow("http://127.0.0.1:11434/v1")]
    [DataRow("http://host.docker.internal:11434/v1")]
    public void ALocalModel_OnThisMachine_IsAllowedOverPlainHttp(string url)
    {
        Assert.AreEqual(url, AiEndpointGuard.Validate(url).ToString());
    }

    [DataTestMethod]
    [DataRow("10.1.2.3", false)]
    [DataRow("127.0.0.1", false)]
    [DataRow("169.254.169.254", false)]
    [DataRow("192.168.0.1", false)]
    [DataRow("100.64.0.1", false)]
    [DataRow("224.0.0.1", false)]
    [DataRow("8.8.8.8", true)]
    [DataRow("1.1.1.1", true)]
    [DataRow("::1", false)]
    [DataRow("fd00::1", false)]
    [DataRow("2001:4860:4860::8888", true)]
    public void AddressClassification_IsSane(string address, bool expected)
    {
        Assert.AreEqual(expected, AiEndpointGuard.IsPublic(System.Net.IPAddress.Parse(address)));
    }
}
