using ShipRight.Modules.Filesystem;
using ShipRight.Shared.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ShipRight.Tests.Modules.Security;

[TestClass]
public class CrossSiteRequestTests
{
    private static readonly string[] Allowed = ["http://localhost:5200", "http://127.0.0.1:5200"];

    [DataTestMethod]
    [DataRow("/api/fs/upload", "https://evil.example", "cross-site", true)]
    [DataRow("/api/projects/import", "https://evil.example", null, true)]
    [DataRow("/api/servers/s/db/databases", null, "cross-site", true)]
    [DataRow("/api/health", "http://localhost:9999", "same-site", true)]
    [DataRow("/api/fs/upload", "null", null, true)]
    [DataRow("/api/fs/upload", "http://127.0.0.1:5200", "same-origin", false)]
    [DataRow("/api/fs/upload", "http://localhost:5200", "cross-site", false)]
    [DataRow("/api/projects", null, "none", false)]
    [DataRow("/api/projects", null, null, false)]
    [DataRow("/index.html", null, "cross-site", false)]
    public void OnlyShipRightItself_MayCallTheApi(string path, string? origin, string? fetchSite, bool refused) =>
        Assert.AreEqual(refused, CrossSiteRequestGuard.IsRefused(path, "127.0.0.1:5200", origin, fetchSite, Allowed));

    [DataTestMethod]
    [DataRow("db-1", false)]
    [DataRow("x;id", true)]
    [DataRow("a b", true)]
    [DataRow(null, false)]
    public void AContainerInTheAddress_MustBeAPlainName(string? container, bool refused) =>
        Assert.AreEqual(refused, ContainerNameGuard.IsRefused(container));

    [DataTestMethod]
    [DataRow("wwwroot")]
    [DataRow(".")]
    public void AnUpload_IntoARelativeFolder_IsRefused(string folder)
    {
        var result = FsUpload.SaveToFullPath(folder, "a.txt", new MemoryStream([1]), 1);
        Assert.AreEqual(400, result.Status);
        Assert.IsNull(result.Path);
    }

    [TestMethod]
    public void AnUpload_IntoAFullPath_Works()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try { Assert.AreEqual(200, FsUpload.SaveToFullPath(dir, "a.txt", new MemoryStream([1]), 1).Status); }
        finally { Directory.Delete(dir, true); }
    }
}
