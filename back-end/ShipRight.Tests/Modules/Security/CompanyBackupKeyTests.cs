using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Database;
using ShipRight.Shared.Tenancy;

namespace ShipRight.Tests.Modules.Security;

[TestClass]
public class CompanyBackupKeyTests
{
    private sealed class Context : ICompanyContext
    {
        public Guid? CompanyId { get; set; }
        public bool IsSystem => CompanyId is null;
        public Guid RequireCompanyId() => CompanyId ?? throw new CompanyScopeException("none");
        public IDisposable BeginSystemScope() => throw new NotSupportedException();
    }

    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private readonly Context _context = new();
    private readonly Guid _a = Guid.NewGuid();
    private readonly Guid _b = Guid.NewGuid();

    private CompanyBackupKeyring Ring() => new(_dir, _context,
        project => Task.FromResult(_context.CompanyId ?? (project == "project-of-b" ? _b : _a)));

    [TestCleanup]
    public void Cleanup() => Directory.Delete(_dir, true);

    [TestMethod]
    public async Task EachCompany_HasItsOwnKey_AndExportsOnlyThat()
    {
        var ring = Ring();
        _context.CompanyId = _a;
        var a = await ring.GetActiveForProjectAsync("x");
        var exportA = await ring.ExportAsync();
        _context.CompanyId = _b;
        var b = await ring.GetActiveForProjectAsync("y");

        Assert.AreNotEqual(a.Id, b.Id);
        CollectionAssert.AreEqual(new[] { a.Id }, exportA.Keys.Select(k => k.Id).ToArray());
        Assert.IsNull(await ring.FindKeyAsync(a.Id), "Company B must not be able to use company A's key");
    }

    [TestMethod]
    public async Task AScheduledBackup_UsesTheKeyOfTheCompanyThatOwnsTheProject()
    {
        var ring = Ring();
        var scheduled = await ring.GetActiveForProjectAsync("project-of-b");

        _context.CompanyId = _b;
        Assert.IsNotNull(await ring.FindKeyAsync(scheduled.Id));
    }

    [TestMethod]
    public async Task BackupsMadeWithTheOldSharedKey_StayReadable_ButItIsNeverExported()
    {
        var old = await new BackupKeyring(_dir).GetActiveAsync();
        var ring = Ring();
        _context.CompanyId = _a;

        Assert.IsNotNull(await ring.FindKeyAsync(old.Id));
        Assert.IsFalse((await ring.ExportAsync()).Keys.Any(k => k.Id == old.Id));
        Assert.IsFalse((await ring.ListAsync()).Any(k => k.Id == old.Id));
    }

    [TestMethod]
    public async Task Rotation_AffectsOnlyTheCompanyThatAskedForIt()
    {
        var ring = Ring();
        _context.CompanyId = _b;
        var before = await ring.GetActiveAsync();
        _context.CompanyId = _a;
        await ring.RotateAsync();
        _context.CompanyId = _b;

        Assert.AreEqual(before.Id, (await ring.GetActiveAsync()).Id);
    }
}
