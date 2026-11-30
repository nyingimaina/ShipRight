using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rocket.Libraries.DatabaseIntegrator;
using ShipRight.Database;
using ShipRight.Modules.Platform;
using ShipRight.Shared.Tenancy;
using ShipRight.Tests.Modules.Identity;

namespace ShipRight.Tests.Modules.Platform;

// The spine must survive a restart and stay inside one company. Runs against a real MariaDB; without
// SHIPRIGHT_TEST_DB_CONNECTION every test is inconclusive.
[TestClass]
public class PlatformStoreTests
{
    private static MariaDbTestDatabase? _database;
    private static IDatabaseHelper<Guid> _db = null!;

    [ClassInitialize]
    public static void Start(TestContext _)
    {
        _database = MariaDbTestDatabase.CreateOrSkip();

        var services = new ServiceCollection();
        services.AddLogging();
        services.Configure<DatabaseConnectionSettings>(o => o.ConnectionString = _database.ConnectionString);
        services.AddSingleton<IConnectionProvider, DatabaseConnectionProvider>();
        services.AddSingleton<IDatabaseHelper<Guid>>(sp =>
            new SerializedDatabaseHelper<Guid>(() => ActivatorUtilities.CreateInstance<DatabaseHelper<Guid>>(sp)));

        _db = services.BuildServiceProvider().GetRequiredService<IDatabaseHelper<Guid>>();
    }

    [ClassCleanup]
    public static void Stop() => _database?.Dispose();

    private sealed class FixedContext(Guid company) : ICompanyContext
    {
        public Guid? CompanyId => company;
        public bool IsSystem => false;
        public Guid RequireCompanyId() => company;
        public IDisposable BeginSystemScope() => new NoScope();

        private sealed class NoScope : IDisposable
        {
            public void Dispose() { }
        }
    }

    private static Guid NewCompany(string name)
    {
        var id = Guid.NewGuid();
        _database!.Execute(
            "INSERT INTO Company (Id, Name, Slug) VALUES (@id, @name, @slug)", true,
            ("id", id.ToString()), ("name", name), ("slug", $"{name}-{id:N}"));
        return id;
    }

    private static (MariaDbFeatureFlagStore Flags, MariaDbShadowProposalStore Proposals) StoresFor(Guid company)
    {
        var scope = new CompanyScope(new FixedContext(company), _db);
        return (new MariaDbFeatureFlagStore(_db, scope), new MariaDbShadowProposalStore(_db, scope));
    }

    private static FlagContext ContextFor(Guid company, string? project = null) =>
        new(CompanyId: company.ToString(), ProjectId: project);

    // ── Flags ────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task AFlagSurvivesANewStoreInstance()
    {
        var company = NewCompany("flags");
        var first = StoresFor(company).Flags;

        await first.SetAsync(new FeatureFlag("advisor.shadow", true));

        // A different instance, as if the server restarted.
        var second = StoresFor(company).Flags;
        Assert.IsTrue(await second.IsEnabledAsync("advisor.shadow", ContextFor(company)));
        Assert.AreEqual(1, (await second.GetAllAsync()).Count);
    }

    [TestMethod]
    public async Task SettingTheSameFlagTwice_UpdatesOneRow()
    {
        var company = NewCompany("flags-twice");
        var flags = StoresFor(company).Flags;

        await flags.SetAsync(new FeatureFlag("advisor.shadow", true, FlagScope.Project, "p1"));
        await flags.SetAsync(new FeatureFlag("advisor.shadow", false, FlagScope.Project, "p1"));

        Assert.AreEqual(1, (await flags.GetAllAsync()).Count);
        Assert.IsFalse(await flags.IsEnabledAsync("advisor.shadow", ContextFor(company, "p1")));
    }

    [TestMethod]
    public async Task TheMostSpecificScopeWins_FromTheDatabase()
    {
        var company = NewCompany("flags-precedence");
        var flags = StoresFor(company).Flags;

        await flags.SetAsync(new FeatureFlag("advisor.shadow", false));
        await flags.SetAsync(new FeatureFlag("advisor.shadow", true, FlagScope.Project, "p1"));

        Assert.IsTrue(await flags.IsEnabledAsync("advisor.shadow", ContextFor(company, "p1")));
        Assert.IsFalse(await flags.IsEnabledAsync("advisor.shadow", ContextFor(company, "p2")));
    }

    [TestMethod]
    public async Task AnotherCompanysFlags_AreInvisible()
    {
        var a = NewCompany("flags-a");
        var b = NewCompany("flags-b");
        await StoresFor(a).Flags.SetAsync(new FeatureFlag("advisor.shadow", true));

        Assert.IsTrue(await StoresFor(a).Flags.IsEnabledAsync("advisor.shadow", ContextFor(a)));
        Assert.IsFalse(await StoresFor(b).Flags.IsEnabledAsync("advisor.shadow", ContextFor(b)));
        Assert.AreEqual(0, (await StoresFor(b).Flags.GetAllAsync()).Count);
    }

    // ── Shadow proposals ─────────────────────────────────────────────────────

    private static DeploymentProposal Proposal(string projectId, string note, DateTimeOffset at) =>
        new(projectId, "jit", ["web"], [note], "deterministic", at);

    [TestMethod]
    public async Task Proposals_AreSavedAndReadBack_MostRecentFirst()
    {
        var company = NewCompany("proposals");
        var (_, proposals) = StoresFor(company);
        var now = DateTimeOffset.UtcNow;

        await proposals.SaveAsync(Proposal(Guid.NewGuid().ToString(), "first", now.AddMinutes(-2)));
        await proposals.SaveAsync(Proposal(Guid.NewGuid().ToString(), "second", now));

        var all = await proposals.GetAllAsync();

        Assert.AreEqual(2, all.Count);
        CollectionAssert.AreEqual(new[] { "second" }, all[0].Notes.ToArray());
        CollectionAssert.AreEqual(new[] { "web" }, all[0].Services.ToArray());
        Assert.AreEqual("jit", all[0].MethodId);
        Assert.AreEqual("first", all[1].Notes.Single());
    }

    [TestMethod]
    public async Task AnotherCompanysProposals_AreInvisible()
    {
        var a = NewCompany("proposals-a");
        var b = NewCompany("proposals-b");
        await StoresFor(a).Proposals.SaveAsync(Proposal(Guid.NewGuid().ToString(), "secret", DateTimeOffset.UtcNow));

        Assert.AreEqual(1, (await StoresFor(a).Proposals.GetAllAsync()).Count);
        Assert.AreEqual(0, (await StoresFor(b).Proposals.GetAllAsync()).Count);
    }
}
