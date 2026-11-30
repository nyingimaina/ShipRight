using Microsoft.Extensions.DependencyInjection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Rocket.Libraries.DatabaseIntegrator;
using ShipRight.Database;
using ShipRight.Modules.Ai;
using ShipRight.Modules.Platform;
using ShipRight.Shared.Tenancy;
using ShipRight.Tests.Modules.Identity;

namespace ShipRight.Tests.Modules.Ai;

// Keys are encrypted before they reach the database, scoped to a company, and resolved per caller.
// Runs against a real MariaDB; without SHIPRIGHT_TEST_DB_CONNECTION every test is inconclusive.
[TestClass]
public class AiProviderKeyStoreTests
{
    private const string Secret = "sk-test-1234567890-abcdef";

    private static readonly byte[] Kek = Enumerable.Range(1, 32).Select(i => (byte)i).ToArray();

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
        _database!.Execute("INSERT INTO Company (Id, Name, Slug) VALUES (@id, @name, @slug)", true,
            ("id", id.ToString()), ("name", name), ("slug", $"{name}-{id:N}"));
        return id;
    }

    private static (MariaDbAiProviderKeyStore Store, AiKeyResolver Resolver) For(Guid company, byte[]? kek = null)
    {
        var scope = new CompanyScope(new FixedContext(company), _db);
        var store = new MariaDbAiProviderKeyStore(_db, scope,
            new SecretProtectorProvider(Convert.ToBase64String(kek ?? Kek)));
        return (store, new AiKeyResolver(store));
    }

    private static AiKeyWrite CompanyKey(Guid company, string label = "company key") =>
        new(FlagScope.Company, company.ToString(), "openai-compatible", label, "https://api.openai.com/v1", "gpt-4o-mini", Secret);

    [TestMethod]
    public async Task ASavedKey_RoundTrips_AndReturnsMetadataOnly()
    {
        var company = NewCompany("ai-keys");
        var (store, _) = For(company);

        var saved = await store.SaveAsync(CompanyKey(company), Guid.NewGuid().ToString());

        Assert.AreEqual(FlagScope.Company, saved.Scope);
        Assert.AreEqual("openai-compatible", saved.Provider);
        Assert.AreEqual("…cdef", saved.KeyPrefix);
        Assert.IsFalse(saved.Disabled);
        Assert.AreEqual(Secret, await store.GetSecretAsync(saved.Id));

        var listed = await store.ListAsync();
        Assert.AreEqual(1, listed.Count);
        Assert.IsFalse(System.Text.Json.JsonSerializer.Serialize(listed).Contains(Secret), "metadata never carries the secret");
    }

    [TestMethod]
    public async Task TheStoredBytes_DoNotContainThePlaintext()
    {
        var company = NewCompany("ai-encrypted");
        var (store, _) = For(company);
        await store.SaveAsync(CompanyKey(company), Guid.NewGuid().ToString());

        var hits = _database!.Scalar<long>("SELECT COUNT(*) FROM AiProviderKey WHERE LOCATE(@needle, Ciphertext) > 0",
            ("needle", Secret));

        Assert.AreEqual(0L, hits);
    }

    [TestMethod]
    public async Task Rotation_ReplacesTheSecret()
    {
        var company = NewCompany("ai-rotate");
        var (store, _) = For(company);
        var saved = await store.SaveAsync(CompanyKey(company), Guid.NewGuid().ToString());

        var rotated = await store.RotateAsync(saved.Id, "sk-new-9999");

        Assert.IsNotNull(rotated);
        Assert.AreEqual("…9999", rotated.KeyPrefix);
        Assert.AreEqual("sk-new-9999", await store.GetSecretAsync(saved.Id));
    }

    [TestMethod]
    public async Task ADisabledKey_IsSkipped_AndTheNextScopeIsUsed()
    {
        var company = NewCompany("ai-disable");
        var user = Guid.NewGuid();
        var (store, resolver) = For(company);
        var context = new AiKeyContext(company.ToString(), user.ToString());

        await store.SaveAsync(CompanyKey(company), Guid.NewGuid().ToString());
        var userKey = await store.SaveAsync(CompanyKey(company, "user key") with
        {
            Scope = FlagScope.User,
            ScopeId = user.ToString(),
        }, Guid.NewGuid().ToString());

        Assert.AreEqual(userKey.Id, (await resolver.ResolveAsync(context))!.Key.Id);

        await store.DisableAsync(userKey.Id);

        Assert.AreEqual(FlagScope.Company, (await resolver.ResolveAsync(context))!.Key.Scope);
    }

    [TestMethod]
    public async Task TheResolver_PrefersUser_ThenProject_ThenCompany()
    {
        var company = NewCompany("ai-order");
        var user = Guid.NewGuid();
        var project = Guid.NewGuid();
        var (store, resolver) = For(company);
        var context = new AiKeyContext(company.ToString(), user.ToString(), project.ToString());

        var companyKey = await store.SaveAsync(CompanyKey(company, "c"), Guid.NewGuid().ToString());
        var projectKey = await store.SaveAsync(CompanyKey(company, "p") with
        {
            Scope = FlagScope.Project,
            ScopeId = project.ToString(),
        }, Guid.NewGuid().ToString());
        var userKey = await store.SaveAsync(CompanyKey(company, "u") with
        {
            Scope = FlagScope.User,
            ScopeId = user.ToString(),
        }, Guid.NewGuid().ToString());

        Assert.AreEqual(userKey.Id, (await resolver.ResolveAsync(context))!.Key.Id);

        await store.DisableAsync(userKey.Id);
        Assert.AreEqual(projectKey.Id, (await resolver.ResolveAsync(context))!.Key.Id);

        await store.DisableAsync(projectKey.Id);
        Assert.AreEqual(companyKey.Id, (await resolver.ResolveAsync(context))!.Key.Id);
    }

    [TestMethod]
    public async Task AnotherCompany_SeesNothing_AndCannotReadIt()
    {
        var a = NewCompany("ai-a");
        var b = NewCompany("ai-b");
        var savedA = await For(a).Store.SaveAsync(CompanyKey(a), Guid.NewGuid().ToString());

        var (storeB, resolverB) = For(b);
        Assert.AreEqual(0, (await storeB.ListAsync()).Count);
        Assert.IsNull(await storeB.GetSecretAsync(savedA.Id));
        Assert.IsNull(await resolverB.ResolveAsync(new AiKeyContext(b.ToString())));
    }

    [TestMethod]
    public async Task WithoutAnEncryptionKey_SavingIsRefusedWithAPlainMessage()
    {
        var company = NewCompany("ai-nokey");
        var scope = new CompanyScope(new FixedContext(company), _db);
        var store = new MariaDbAiProviderKeyStore(_db, scope, new SecretProtectorProvider(null));

        var error = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() =>
            store.SaveAsync(CompanyKey(company), Guid.NewGuid().ToString()));

        StringAssert.Contains(error.Message, "encryption key");
    }

    [TestMethod]
    public async Task ExplainSettings_AreStoredPerCompany()
    {
        var a = NewCompany("ai-explain-a");
        var b = NewCompany("ai-explain-b");
        var forA = new MariaDbAiSettings(_db, new FixedContext(a), new ExplainSettings(null));
        var forB = new MariaDbAiSettings(_db, new FixedContext(b), new ExplainSettings(null));

        Assert.IsFalse(await forA.ExplainEnabledAsync(), "off until someone turns it on");
        await forA.SetExplainAsync(true);

        Assert.IsTrue(await forA.ExplainEnabledAsync());
        Assert.IsFalse(await forB.ExplainEnabledAsync(), "one company's switch never changes another's");

        await forA.SetExplainAsync(false);
        Assert.IsFalse(await forA.ExplainEnabledAsync());
    }

    [TestMethod]
    public async Task AKeySavedWithAnotherSecretKey_CannotBeRead_ButSaysSoPlainly()
    {
        var company = NewCompany("ai-wrongkey");
        var saved = await For(company).Store.SaveAsync(CompanyKey(company), Guid.NewGuid().ToString());

        var (store, _) = For(company, Enumerable.Repeat((byte)9, 32).ToArray());

        var error = await Assert.ThrowsExceptionAsync<InvalidOperationException>(() => store.GetSecretAsync(saved.Id));
        StringAssert.Contains(error.Message, "could not be read");
        Assert.IsFalse(error.Message.Contains(Secret));
    }
}
