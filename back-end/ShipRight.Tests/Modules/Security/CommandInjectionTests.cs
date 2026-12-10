using ShipRight.Modules.Database.Providers;
using ShipRight.Modules.Identity;
using ShipRight.Modules.Projects;
using ShipRight.Shared.Security;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace ShipRight.Tests.Modules.Security;

[TestClass]
public class CommandInjectionTests
{
    private static IDbProvider Provider(DbProviderType type) =>
        new GuardedDbProviderResolver(new DbProviderResolver(new MariaDbProvider(), new SqlServerProvider())).Resolve(type);

    private static DatabaseConfig Config(string container = "db-1", string user = "root", string name = "shop", string password = "pw") =>
        new() { ContainerName = container, RootUser = user, DatabaseName = name, RootPassword = password };

    [DataTestMethod]
    [DataRow("x;id")]
    [DataRow("x$(id)")]
    [DataRow("x id")]
    [DataRow("--privileged")]
    [DataRow("")]
    public void AHostileContainerName_NeverReachesACommand(string container)
    {
        foreach (var type in new[] { DbProviderType.MariaDb, DbProviderType.SqlServer })
        {
            var provider = Provider(type);
            var cfg = Config(container: container);
            Assert.ThrowsException<ArgumentException>(() => provider.ListDatabasesCommand(cfg));
            Assert.ThrowsException<ArgumentException>(() => provider.BackupCommand(cfg));
            Assert.ThrowsException<ArgumentException>(() => provider.RestoreCommand(cfg, "/tmp/a.sql"));
            Assert.ThrowsException<ArgumentException>(() => provider.QueryCommand(cfg, "/tmp/a.sql"));
        }
    }

    [DataTestMethod]
    [DataRow("root;id")]
    [DataRow("root'")]
    public void AHostileDatabaseUser_IsRefused(string user) =>
        Assert.ThrowsException<ArgumentException>(() => Provider(DbProviderType.MariaDb).ListDatabasesCommand(Config(user: user)));

    [DataTestMethod]
    [DataRow("shop;id")]
    [DataRow("shop`id`")]
    [DataRow("shop]; DROP DATABASE x;--")]
    public void AHostileDatabaseName_IsRefused(string name)
    {
        Assert.ThrowsException<ArgumentException>(() => Provider(DbProviderType.MariaDb).BackupCommand(Config(name: name)));
        Assert.ThrowsException<ArgumentException>(() => Provider(DbProviderType.SqlServer).BackupCommand(Config(name: name)));
    }

    [TestMethod]
    public void AHostileRemoteFile_IsRefused() =>
        Assert.ThrowsException<ArgumentException>(() => Provider(DbProviderType.MariaDb).RestoreCommand(Config(), "/tmp/a.sql;id"));

    [TestMethod]
    public void OrdinaryValues_GiveTheSameCommandAsBefore()
    {
        var cfg = Config(name: "shop-live_2");
        Assert.AreEqual(new MariaDbProvider().BackupCommand(cfg), Provider(DbProviderType.MariaDb).BackupCommand(cfg));
        Assert.AreEqual(new SqlServerProvider().ListDatabasesCommand(cfg), Provider(DbProviderType.SqlServer).ListDatabasesCommand(cfg));
    }

    [TestMethod]
    public void APasswordWithShellCharacters_IsEscaped_NotExecuted()
    {
        var command = Provider(DbProviderType.MariaDb).ListDatabasesCommand(Config(password: "a'$(id)\"`b"));
        StringAssert.Contains(command, "-p\"a'\\''\\$(id)\\\"\\`b\"");
    }

    [TestMethod]
    public void AnEmptyPassword_StillUsesTheContainersOwnVariable() =>
        StringAssert.Contains(Provider(DbProviderType.MariaDb).ListDatabasesCommand(Config(password: "")), "-p\"$MYSQL_ROOT_PASSWORD\"");

    [TestMethod]
    public void AViewer_MayListDatabasesAndContainers_BecauseTheNamesAreChecked()
    {
        Assert.AreEqual(AppRoles.Viewer, RoleAccessRules.RequiredRole("GET", "/api/servers/s1/db/databases"));
        Assert.AreEqual(AppRoles.Viewer, RoleAccessRules.RequiredRole("GET", "/api/servers/s1/db/containers"));
    }

    [DataTestMethod]
    [DataRow("/home/me/app", "master", true)]
    [DataRow("~/apps/shop-1", "release/2.0", true)]
    [DataRow("/app;id", "master", false)]
    [DataRow("/app", "master && id", false)]
    public void DeployFolderAndBranch_AreChecked(string folder, string branch, bool ok)
    {
        Action act = () => ShellInputGuard.Deploy(folder, branch, ["web"]);
        if (ok) act(); else Assert.ThrowsException<ArgumentException>(act);
    }

    [TestMethod]
    public void AHostileServiceName_IsRefused() =>
        Assert.ThrowsException<ArgumentException>(() => ShellInputGuard.Deploy("/app", "master", ["web;id"]));
}
