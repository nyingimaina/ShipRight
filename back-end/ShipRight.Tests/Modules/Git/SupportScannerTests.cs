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
}
