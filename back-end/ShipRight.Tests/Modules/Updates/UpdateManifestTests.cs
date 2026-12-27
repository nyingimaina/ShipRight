using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Updates;

namespace ShipRight.Tests.Modules.Updates;

[TestClass]
public class UpdateManifestTests
{
    private const string Feed = "https://github.com/nyingimaina/ShipRight/releases/latest/download";

    private static (ECDsa Key, string PublicKey) NewKey()
    {
        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return (key, Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()));
    }

    private static string Manifest(string version = "4.35.0", string? url = null, string? sha = null, long size = 1234, string notes = "Notes") =>
        JsonSerializer.Serialize(new
        {
            version,
            notes,
            url = url ?? $"https://github.com/nyingimaina/ShipRight/releases/download/v{version}/ShipRight-Setup-{version}-win-x64.exe",
            sha256 = sha ?? new string('a', 64),
            size,
        });

    private static byte[] Sign(string json, ECDsa key) =>
        key.SignData(Encoding.UTF8.GetBytes(json), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);

    private static (UpdateInfo? Info, string? Error) Verify(string json, ECDsa signingKey, string publicKey) =>
        UpdateManifest.VerifyAndParse(Encoding.UTF8.GetBytes(json),
            Encoding.UTF8.GetBytes(Convert.ToBase64String(Sign(json, signingKey))), Feed, publicKey);

    [DataTestMethod]
    [DataRow("4.34.0", "4.35.0", true)]
    [DataRow("4.34.0", "4.34.1", true)]
    [DataRow("4.34.0", "5.0.0", true)]
    [DataRow("4.35.0", "4.34.9", false)]
    [DataRow("4.35.0", "4.35.0", false)]
    [DataRow("4.35.0", "v4.35.1", true)]
    [DataRow("4.35.0-rc.1", "4.35.0", true)]
    [DataRow("4.35.0", "4.35.1-rc.1", true)]
    [DataRow("4.35.0", "not-a-version", false)]
    public void IsNewer_ComparesSemanticVersions(string current, string candidate, bool expected)
    {
        Assert.AreEqual(expected, UpdateManifest.IsNewer(current, candidate));
    }

    [TestMethod]
    public void A_signed_manifest_verifies_and_parses()
    {
        var (signing, pub) = NewKey();
        var (info, error) = Verify(Manifest(size: 4321, notes: "Important fixes"), signing, pub);

        Assert.IsNull(error);
        Assert.AreEqual("4.35.0", info!.Version);
        Assert.AreEqual("Important fixes", info.Notes);
        Assert.AreEqual(4321, info.Size);
        Assert.AreEqual(new string('a', 64), info.Sha256);
    }

    [TestMethod]
    public void A_tampered_manifest_is_refused()
    {
        var (signing, pub) = NewKey();
        var json = Manifest();
        var tampered = Encoding.UTF8.GetBytes(json.Replace("4.35.0", "9.9.9"));

        var (info, error) = UpdateManifest.VerifyAndParse(tampered,
            Encoding.UTF8.GetBytes(Convert.ToBase64String(Sign(json, signing))), Feed, pub);

        Assert.IsNull(info);
        StringAssert.Contains(error, "signature is not valid");
    }

    [DataTestMethod]
    [DataRow("https://evil.example/ShipRight-Setup.exe")]
    [DataRow("http://github.com/nyingimaina/ShipRight/releases/download/v4.35.0/ShipRight-Setup.exe")]
    [DataRow("https://github.com/nyingimaina/ShipRight/releases/download/../other/ShipRight-Setup.exe")]
    [DataRow("https://github.com/nyingimaina/ShipRight/releases/download/v4.35.0/ShipRight-Setup.zip")]
    public void An_installer_url_outside_the_projects_releases_is_refused(string url)
    {
        var (signing, pub) = NewKey();
        var (info, error) = Verify(Manifest(url: url), signing, pub);

        Assert.IsNull(info);
        StringAssert.Contains(error, "outside this project's releases");
    }

    [TestMethod]
    public void Bad_checksum_size_or_version_are_refused()
    {
        var (signing, pub) = NewKey();

        Assert.IsNull(Verify(Manifest(), signing, pub).Error);
        StringAssert.Contains(Verify(Manifest(sha: "abc"), signing, pub).Error, "checksum");
        StringAssert.Contains(Verify(Manifest(size: 0), signing, pub).Error, "size");
        StringAssert.Contains(Verify(Manifest(version: "banana"), signing, pub).Error, "invalid version");
    }
}
