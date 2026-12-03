using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Filesystem;

namespace ShipRight.Tests.Modules.Filesystem;

/// <summary>
/// The cloud app can only see its own filesystem, so a script that lives on the person's computer has to be uploaded
/// before anything can run it. These tests pin what the upload accepts and what it refuses.
/// </summary>
[TestClass]
public class FsUploadTests : IDisposable
{
    private readonly string _dir;

    public FsUploadTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"sr_upload_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_dir);
    }

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static Stream Text(string value) => new MemoryStream(Encoding.UTF8.GetBytes(value));

    [TestMethod]
    public void SavesTheFileIntoTheChosenFolderAndReturnsItsPath()
    {
        var result = FsUpload.Save(_dir, "002_sync.sql", Text("SELECT 1;"), 9);

        Assert.IsNull(result.Error);
        Assert.AreEqual(Path.Combine(_dir, "002_sync.sql"), result.Path);
        Assert.AreEqual("SELECT 1;", File.ReadAllText(result.Path!));
    }

    [TestMethod]
    public void KeepsOnlyTheFileNameSoAnUploadCannotEscapeTheFolder()
    {
        var result = FsUpload.Save(_dir, "../../etc/passwd", Text("x"), 1);

        Assert.IsNull(result.Error);
        Assert.AreEqual(Path.Combine(_dir, "passwd"), result.Path);
        Assert.IsFalse(File.Exists("/etc/passwd-shipright-test"));
    }

    [TestMethod]
    public void RefusesAFolderThatDoesNotExist()
    {
        var result = FsUpload.Save(Path.Combine(_dir, "missing"), "a.sql", Text("x"), 1);

        Assert.IsNotNull(result.Error);
        Assert.AreEqual(404, result.Status);
    }

    [TestMethod]
    public void RefusesAPathThatTriesToClimbOut()
    {
        var result = FsUpload.Save(_dir + "/..", "a.sql", Text("x"), 1);

        Assert.IsNotNull(result.Error);
        Assert.AreEqual(400, result.Status);
    }

    [TestMethod]
    public void RefusesAFileOverTheLimit()
    {
        var result = FsUpload.Save(_dir, "big.sql", Text("x"), FsUpload.MaxBytes + 1);

        Assert.IsNotNull(result.Error);
        Assert.AreEqual(413, result.Status);
        StringAssert.Contains(result.Error, "MB");
    }

    [TestMethod]
    public void RefusesAnEmptyName()
    {
        var result = FsUpload.Save(_dir, "   ", Text("x"), 1);

        Assert.IsNotNull(result.Error);
        Assert.AreEqual(400, result.Status);
    }
}
