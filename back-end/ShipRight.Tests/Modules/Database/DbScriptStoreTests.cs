using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Database;

namespace ShipRight.Tests.Modules.Database;

[TestClass]
public class DbScriptStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sr-dbscripts-" + Guid.NewGuid().ToString("N"));
    private static readonly Guid CompanyA = Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa");
    private static readonly Guid CompanyB = Guid.Parse("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb");

    public void Dispose()
    {
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch { /* best-effort */ }
    }

    private DbScriptStore Store(DateTime? now = null, long? maxBytes = null, long? maxPreview = null) =>
        new(_root, () => now ?? new DateTime(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc), maxBytes, maxPreview);

    private static MemoryStream Body(string text) => new(Encoding.UTF8.GetBytes(text));

    private static string Scope() => DbScriptStore.Scope(CompanyA);

    [TestMethod]
    public void Scope_IsTheCompanyOrLocalWhenThereIsNoCompany()
    {
        Assert.AreEqual(CompanyA.ToString("N"), DbScriptStore.Scope(CompanyA));
        Assert.AreEqual("local", DbScriptStore.Scope(null));
    }

    [TestMethod]
    public async Task Save_then_Resolve_and_Preview_give_back_the_script_and_its_name()
    {
        var store = Store();
        var result = await store.SaveAsync(Scope(), @"C:\Users\me\migrate.sql", Body("SELECT 1;"));

        Assert.IsNull(result.Problem, result.Problem?.Message);
        Assert.AreEqual("migrate.sql", result.Saved!.FileName);
        Assert.AreEqual(9, result.Saved.SizeBytes);
        Assert.AreEqual(32, result.Saved.Token.Length);

        var path = store.Resolve(Scope(), result.Saved.Token);
        Assert.IsNotNull(path);
        Assert.AreEqual("SELECT 1;", File.ReadAllText(path!));

        var preview = await store.PreviewAsync(Scope(), result.Saved.Token);
        Assert.IsTrue(preview.Found);
        Assert.IsFalse(preview.TooLarge);
        Assert.AreEqual("SELECT 1;", preview.Text);
    }

    [DataTestMethod]
    [DataRow("run.sh")]
    [DataRow("")]
    [DataRow(null)]
    [DataRow("..")]
    [DataRow("folder/")]
    public async Task Save_refuses_a_name_that_is_not_a_sql_file(string? name)
    {
        var result = await Store().SaveAsync(Scope(), name, Body("SELECT 1;"));

        Assert.IsNull(result.Saved);
        Assert.IsNotNull(result.Problem);
        Assert.AreEqual(400, result.Problem!.Status);
    }

    [TestMethod]
    public async Task Save_refuses_an_empty_file()
    {
        var result = await Store().SaveAsync(Scope(), "empty.sql", Body(""));

        Assert.IsNull(result.Saved);
        StringAssert.Contains(result.Problem!.Message, "empty");
    }

    [TestMethod]
    public async Task Save_stops_at_the_size_limit_and_leaves_nothing_behind()
    {
        var store = Store(maxBytes: 32);
        var result = await store.SaveAsync(Scope(), "big.sql", Body(new string('x', 33)));

        Assert.IsNull(result.Saved);
        Assert.AreEqual(413, result.Problem!.Status);
        var scopeDir = Path.Combine(_root, Scope());
        Assert.IsFalse(Directory.Exists(scopeDir) && Directory.EnumerateDirectories(scopeDir).Any(),
            "the refused upload leaves no script folder behind");
    }

    [TestMethod]
    public async Task Preview_when_the_script_is_above_the_preview_limit_reports_its_size()
    {
        var store = Store(maxPreview: 16);
        var saved = (await store.SaveAsync(Scope(), "big.sql", Body("SELECT 123456789;"))).Saved!;

        var preview = await store.PreviewAsync(Scope(), saved.Token);

        Assert.IsTrue(preview.Found);
        Assert.IsTrue(preview.TooLarge);
        Assert.IsNull(preview.Text);
        Assert.AreEqual(17, preview.SizeBytes);
        Assert.IsNotNull(store.Resolve(Scope(), saved.Token), "a script too big to preview can still be run");
    }

    [TestMethod]
    public async Task A_script_belongs_to_the_company_that_uploaded_it()
    {
        var store = Store();
        var saved = (await store.SaveAsync(Scope(), "migrate.sql", Body("SELECT 1;"))).Saved!;

        Assert.IsNull(store.Resolve(DbScriptStore.Scope(CompanyB), saved.Token));
        Assert.IsFalse((await store.PreviewAsync(DbScriptStore.Scope(CompanyB), saved.Token)).Found);
        Assert.IsFalse(store.Delete(DbScriptStore.Scope(CompanyB), saved.Token));
        Assert.IsNotNull(store.Resolve(Scope(), saved.Token));
    }

    [TestMethod]
    public async Task An_expired_script_is_refused_and_removed()
    {
        var time = new DateTime(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc);
        var store = Store(now: time);
        var saved = (await store.SaveAsync(Scope(), "migrate.sql", Body("SELECT 1;"))).Saved!;

        var later = Store(now: time + DbScriptStore.Lifetime + TimeSpan.FromSeconds(1));
        Assert.IsNull(later.Resolve(Scope(), saved.Token));
        Assert.IsFalse((await later.PreviewAsync(Scope(), saved.Token)).Found);
    }

    [TestMethod]
    public async Task Delete_removes_the_script()
    {
        var store = Store();
        var saved = (await store.SaveAsync(Scope(), "migrate.sql", Body("SELECT 1;"))).Saved!;

        Assert.IsTrue(store.Delete(Scope(), saved.Token));
        Assert.IsNull(store.Resolve(Scope(), saved.Token));
        Assert.IsFalse(store.Delete(Scope(), saved.Token));
    }

    [DataTestMethod]
    [DataRow("")]
    [DataRow("not-a-token")]
    [DataRow("../aaaabbbbccccddddeeeeffff00001111")]
    [DataRow("AAAABBBBCCCCDDDDEEEEFFFF00001111")]
    public void Resolve_refuses_a_token_that_is_not_a_32_hex_token(string token)
    {
        Assert.IsNull(Store().Resolve(Scope(), token));
    }
}
