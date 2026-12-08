using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Git;

namespace ShipRight.Tests.Modules.Git;

[TestClass]
public class SupportScannerTests
{
    [TestMethod]
    public void DetectsPostgresFromAnExampleEnvironmentFile()
    {
        var found = SupportScanner.Detect(new Dictionary<string, string>
        {
            [".env.example"] = "DATABASE_URL=postgres://user:pass@db:5432/app\n",
        });

        var postgres = found.Single();
        Assert.AreEqual("postgres", postgres.Kind);
        Assert.AreEqual("db", postgres.Service);
        StringAssert.Contains(postgres.Evidence, ".env.example");
        StringAssert.Contains(postgres.Evidence, "DATABASE_URL");
        Assert.IsFalse(postgres.Evidence.Contains("pass", StringComparison.Ordinal), "a value is never evidence");
    }

    [TestMethod]
    public void DetectsCsharpAndNodeAndPythonDependencies()
    {
        Assert.AreEqual("mssql", SupportScanner.Detect(new Dictionary<string, string>
        {
            ["Shop.csproj"] = """<PackageReference Include="Microsoft.Data.SqlClient" Version="5" />""",
        }).Single().Kind);

        Assert.AreEqual("redis", SupportScanner.Detect(new Dictionary<string, string>
        {
            ["package.json"] = """{"dependencies":{"ioredis":"^5"}}""",
        }).Single().Kind);

        Assert.AreEqual("mongo", SupportScanner.Detect(new Dictionary<string, string>
        {
            ["requirements.txt"] = "pymongo==4.6\n",
        }).Single().Kind);

        Assert.AreEqual("mysql", SupportScanner.Detect(new Dictionary<string, string>
        {
            ["go.mod"] = "require github.com/go-sql-driver/mysql v1.8.0\n",
        }).Single().Kind);
    }

    [TestMethod]
    public void ReadsThePrismaProvider()
    {
        Assert.AreEqual("postgres", SupportScanner.Detect(new Dictionary<string, string>
        {
            ["prisma/schema.prisma"] = "datasource db {\n  provider = \"postgresql\"\n}\n",
        }).Single().Kind);
    }

    [TestMethod]
    public void IgnoresSourceCodeAndUnknownFiles()
    {
        var found = SupportScanner.Detect(new Dictionary<string, string>
        {
            ["src/db.ts"] = "import postgres from 'postgres'",
            ["README.md"] = "We use PostgreSQL and Redis",
        });

        Assert.AreEqual(0, found.Count);
    }

    [TestMethod]
    public void DoesNotListTheSameKindTwice()
    {
        var found = SupportScanner.Detect(new Dictionary<string, string>
        {
            ["package.json"] = """{"dependencies":{"pg":"^8"}}""",
            [".env.example"] = "DATABASE_URL=postgres://db/app\n",
        });

        Assert.AreEqual(1, found.Count);
    }

    [TestMethod]
    public void ABareServerAndDatabaseIsNotAssumedToBeSqlServer()
    {
        var found = SupportScanner.Detect(new Dictionary<string, string>
        {
            ["appsettings.json"] = """{ "ConnectionStrings": { "Default": "Server=localhost;Database=shop;User Id=sa;Password=Sup3rSecret;" } }""",
        });

        var database = found.Single();
        Assert.AreEqual(string.Empty, database.Kind, "no product is named by the string");
        CollectionAssert.AreEquivalent(
            new[] { "mssql", "mysql", "mariadb", "postgres" },
            database.Candidates!.Select(candidate => candidate.Kind).ToList());
        StringAssert.Contains(database.Evidence, "could be SQL Server, MySQL, MariaDB or PostgreSQL");
        Assert.IsFalse(database.Evidence.Contains("Sup3rSecret", StringComparison.Ordinal), "a value is never evidence");
    }

    [TestMethod]
    public void ReadsTheProductFromKeysOnlyThatProductUses()
    {
        static DetectedSupport From(string text) => SupportScanner.Detect(new Dictionary<string, string>
        {
            ["appsettings.json"] = $$"""{ "ConnectionStrings": { "Default": "{{text}}" } }""",
        }).Single();

        var sqlServer = From("Server=localhost;Database=shop;User Id=sa;Password=x;TrustServerCertificate=True");
        Assert.AreEqual("mssql", sqlServer.Kind);

        var postgres = From("Host=localhost;Port=5432;Database=shop;Username=postgres;Password=x");
        Assert.AreEqual("postgres", postgres.Kind);

        var mysql = From("Server=localhost;Database=shop;Uid=root;Pwd=x");
        Assert.AreEqual("mysql", mysql.Kind);
        CollectionAssert.AreEquivalent(
            new[] { "mysql", "mariadb" }, mysql.Candidates!.Select(candidate => candidate.Kind).ToList());
    }
}
