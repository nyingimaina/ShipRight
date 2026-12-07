using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Projects;
using ShipRight.Modules.Servers;

namespace ShipRight.Tests.Modules.Projects;

[TestClass]
public class ProjectRouterTests : IDisposable
{
    private readonly string _tmpDir;
    private readonly JsonProjectStore _store;

    public ProjectRouterTests()
    {
        _tmpDir = Path.Combine(Path.GetTempPath(), $"sr_router_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tmpDir);
        _store = new JsonProjectStore(_tmpDir);
    }

    public void Dispose() => Directory.Delete(_tmpDir, recursive: true);

    private static ProjectConfig ValidProject(string id = "test-proj", string name = "Test Project") => new()
    {
        Id = id,
        Name = name,
        Services =
        [
            new ServiceConfig
            {
                Name = "api",
                VersionFilePath = "/tmp/version.txt",
                BuildContextPath = "/tmp",
                DockerImageName = "nyingi/test-api"
            }
        ],
        GitRepos = [new GitConfig { RepoPath = "/tmp", DeployBranch = "main" }],
        Wsl = new WslConfig { WorkingDir = "/home/ubuntu/app" },
        Server = new ServerConfig
        {
            Host = "1.2.3.4",
            Username = "ubuntu",
            SshKeyPath = "/tmp/key.pem",
            RemoteWorkingDir = "/home/ubuntu/app",
            RebuildScript = "rebuild.sh"
        },
        CreatedAt = DateTime.UtcNow,
        ModifiedAt = DateTime.UtcNow,
    };

    private static T FieldValue<T>(object error, string propertyName)
    {
        var prop = error.GetType().GetProperty(propertyName)
            ?? throw new InvalidOperationException($"Property '{propertyName}' not found on error object.");
        return (T)prop.GetValue(error)!;
    }

    // ── Server details ──────────────────────────────────────────────────────

    private sealed class MemoryServers : IServerStore
    {
        public Dictionary<string, ServerConfig> Items { get; } = [];
        public Task<List<ServerConfig>> GetAllAsync() => Task.FromResult(Items.Values.ToList());
        public Task<ServerConfig?> GetByIdAsync(string id) => Task.FromResult(Items.GetValueOrDefault(id));
        public Task SaveAsync(ServerConfig s) { Items[s.Id] = s; return Task.CompletedTask; }
        public Task DeleteAsync(string id) { Items.Remove(id); return Task.CompletedTask; }
    }

    private static ProjectConfig DatabaseOnlyProject() => new()
    {
        Id = "db-only",
        Name = "Lattice Database Only",
        Type = ProjectType.Pipeline,
        ServerId = "s1",
        Server = new ServerConfig
        {
            Id = "s1",
            Host = "18.188.252.153",
            Username = "ubuntu",
            SshKeyPath = "",
            RemoteWorkingDir = "/home/ubuntu/lattice-database-docker",
        },
    };

    [TestMethod]
    public async Task WithServerFromStore_BlankKey_FillsItFromTheServerRecord()
    {
        // Older database-only projects kept no key of their own. The key lives on the server record they point at,
        // so saving one must not be refused with "SSH key path is required" while that record has the key.
        var servers = new MemoryServers();
        servers.Items["s1"] = new ServerConfig
        {
            Id = "s1", Name = "Lattice Database Server", Host = "18.188.252.153", Username = "ubuntu",
            SshKeyPath = "/root/.shipright/ssh/server-s1.pem", ManagedSshKey = true,
        };

        var project = await ProjectRouter.WithServerFromStoreAsync(DatabaseOnlyProject(), servers);

        Assert.AreEqual("/root/.shipright/ssh/server-s1.pem", project.Server.SshKeyPath);
        Assert.IsTrue(project.Server.ManagedSshKey);
        Assert.AreEqual("Lattice Database Server", project.Server.Name);
        Assert.AreEqual("/home/ubuntu/lattice-database-docker", project.Server.RemoteWorkingDir,
            "the project's own folder is not replaced");
    }

    [TestMethod]
    public async Task WithServerFromStore_ProjectDetails_AreNotOverwritten()
    {
        var servers = new MemoryServers();
        servers.Items["s1"] = new ServerConfig
        {
            Id = "s1", Host = "10.0.0.9", Username = "root", SshKeyPath = "/keys/server.pem",
        };
        var project = DatabaseOnlyProject() with
        {
            Server = DatabaseOnlyProject().Server with
            {
                Host = "18.188.252.153", SshKeyPath = "/keys/own.pem",
            },
        };

        var filled = await ProjectRouter.WithServerFromStoreAsync(project, servers);

        Assert.AreEqual("18.188.252.153", filled.Server.Host);
        Assert.AreEqual("/keys/own.pem", filled.Server.SshKeyPath);
    }

    [TestMethod]
    public async Task WithServerFromStore_NoServerRecord_LeavesTheProjectAlone()
    {
        var project = DatabaseOnlyProject();
        var input = project with { ServerId = "", Server = project.Server with { Id = "" } };
        var filled = await ProjectRouter.WithServerFromStoreAsync(input, new MemoryServers());

        Assert.AreEqual(input, filled);
    }

    // ── Ids ─────────────────────────────────────────────────────────────────
    [TestMethod]
    public async Task NewProjectId_InCloud_IsAGuid()
    {
        // The cloud stores key on a CHAR(36) Project.Id and parse it (CompanyScopedProjectStore.SaveAsync). A
        // readable slug there throws "Unrecognized Guid format" and turns project creation into a 500.
        var id = await ProjectRouter.NewProjectIdAsync(cloudMode: true, "Lucent Ledger Database", _store);

        Assert.IsTrue(Guid.TryParse(id, out _), $"a cloud project id must be a GUID, got '{id}'");
    }

    [TestMethod]
    public async Task NewProjectId_OnADesktop_StaysAReadableSlug()
    {
        var id = await ProjectRouter.NewProjectIdAsync(cloudMode: false, "Lucent Ledger Database", _store);

        Assert.AreEqual("lucent-ledger-database", id);
    }

    // ── Happy path ──────────────────────────────────────────────────────────
    /// <summary>A project deployed from the server has no workstation checkout and no WSL: both were left empty by import.</summary>
    private static ProjectConfig ServerSideProject() => new()
    {
        Id = "milele",
        Name = "Milele Forever",
        Type = ProjectType.Freeform,
        Features = new FreeformFeatures { Docker = true, Git = true, Deploy = true, Database = true },
        Services = [],
        GitRepos = [new GitConfig { RepoPath = "{ProjectRoot}", DeployBranch = "master" }],
        Wsl = new WslConfig { WorkingDir = "" },
        Server = new ServerConfig
        {
            Host = "100.121.70.4",
            Username = "ubuntu",
            SshKeyPath = "/tmp/key.pem",
            RemoteWorkingDir = "/home/ubuntu/apps",
            RebuildScript = "rebuild.sh",
        },
        CreatedAt = DateTime.UtcNow,
        ModifiedAt = DateTime.UtcNow,
    };

    [TestMethod]
    public async Task Validate_ServerSideProject_RefusesAFolderOnTheShipRightMachine()
    {
        // A hosted project reads its code from a repository. A checkout path would name a folder on the machine
        // that runs ShipRight, which is one machine for every company, so it is refused rather than ignored.
        var errors = await ProjectRouter.ValidateAsync(ServerSideProject(), _store, isNew: false, serverSide: true);

        var messages = string.Join("; ", errors.Select(e => FieldValue<string>(e, "message")));
        StringAssert.Contains(messages, "not a folder on the ShipRight machine");
    }

    [TestMethod]
    public async Task Validate_WorkstationProject_StillDemandsAWslDirectory()
    {
        var errors = await ProjectRouter.ValidateAsync(ServerSideProject(), _store, isNew: false, serverSide: false);

        Assert.IsTrue(errors.Any(e => FieldValue<string>(e, "field") == "wsl.workingDir"),
            "a workstation build needs somewhere to build");
    }

    [TestMethod]
    public async Task Validate_ValidProject_ReturnsNoErrors()
    {
        var errors = await ProjectRouter.ValidateAsync(ValidProject(), _store, isNew: true);
        Assert.AreEqual(0, errors.Count);
    }

    // ── Name ────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task Validate_EmptyName_ReturnsNameError()
    {
        var p = ValidProject() with { Name = "" };
        var errors = await ProjectRouter.ValidateAsync(p, _store, isNew: true);

        var nameErr = errors.Single();
        Assert.AreEqual("name", FieldValue<string>(nameErr, "field"));
    }

    [TestMethod]
    public async Task Validate_DuplicateName_ReturnsNameError()
    {
        await _store.SaveAsync(ValidProject("existing-id", "My App"));
        var p = ValidProject("new-id", "My App");
        var errors = await ProjectRouter.ValidateAsync(p, _store, isNew: true);

        Assert.IsTrue(errors.Any(e => FieldValue<string>(e, "field") == "name"));
    }

    [TestMethod]
    public async Task Validate_SameNameSameId_NoError()
    {
        await _store.SaveAsync(ValidProject("same-id", "My App"));
        var p = ValidProject("same-id", "My App");
        var errors = await ProjectRouter.ValidateAsync(p, _store, isNew: false);

        Assert.IsFalse(errors.Any(e => FieldValue<string>(e, "field") == "name"));
    }

    // ── Services ────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task Validate_ServiceMissingDockerImageName_ReturnsFieldError()
    {
        var svc = new ServiceConfig
        {
            Name = "api",
            VersionFilePath = "/tmp/version.txt",
            BuildContextPath = "/tmp",
            DockerImageName = ""
        };
        var p = ValidProject() with { Services = [svc] };
        var errors = await ProjectRouter.ValidateAsync(p, _store, isNew: true);

        Assert.IsTrue(errors.Any(e => FieldValue<string>(e, "field") == "services[0].dockerImageName"));
    }

    [TestMethod]
    public async Task Validate_ServiceDockerImageWithTag_ReturnsFieldError()
    {
        var svc = new ServiceConfig
        {
            Name = "api",
            VersionFilePath = "/tmp/version.txt",
            BuildContextPath = "/tmp",
            DockerImageName = "nyingi/api:latest"
        };
        var p = ValidProject() with { Services = [svc] };
        var errors = await ProjectRouter.ValidateAsync(p, _store, isNew: true);

        var err = errors.Single();
        Assert.AreEqual("services[0].dockerImageName", FieldValue<string>(err, "field"));
        StringAssert.Contains(FieldValue<string>(err, "message"), "tag");
    }

    // ── GitRepos ─────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task Validate_NoGitRepos_ReturnsGitReposError()
    {
        var p = ValidProject() with { GitRepos = [] };
        var errors = await ProjectRouter.ValidateAsync(p, _store, isNew: true);

        Assert.IsTrue(errors.Any(e => FieldValue<string>(e, "field") == "gitRepos"));
    }

    [TestMethod]
    public async Task Validate_GitRepoMissingRepoPath_ReturnsFieldError()
    {
        var p = ValidProject() with { GitRepos = [new GitConfig { RepoPath = "", DeployBranch = "main" }] };
        var errors = await ProjectRouter.ValidateAsync(p, _store, isNew: true);

        Assert.IsTrue(errors.Any(e => FieldValue<string>(e, "field") == "gitRepos[0].repoPath"));
    }

    [TestMethod]
    public async Task Validate_GitRepoDeployBranchTooLong_ReturnsFieldError()
    {
        var longBranch = new string('x', 101);
        var p = ValidProject() with { GitRepos = [new GitConfig { RepoPath = "/tmp", DeployBranch = longBranch }] };
        var errors = await ProjectRouter.ValidateAsync(p, _store, isNew: true);

        Assert.IsTrue(errors.Any(e => FieldValue<string>(e, "field") == "gitRepos[0].deployBranch"));
    }

    [TestMethod]
    public async Task Validate_MultipleGitRepos_AllValidated()
    {
        var p = ValidProject() with
        {
            GitRepos =
            [
                new GitConfig { RepoPath = "/tmp/repo1", DeployBranch = "main" },
                new GitConfig { RepoPath = "",            DeployBranch = "" },
            ]
        };
        var errors = await ProjectRouter.ValidateAsync(p, _store, isNew: true);

        Assert.IsTrue(errors.Any(e => FieldValue<string>(e, "field") == "gitRepos[1].repoPath"));
        Assert.IsTrue(errors.Any(e => FieldValue<string>(e, "field") == "gitRepos[1].deployBranch"));
    }

    // ── WSL ─────────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task Validate_WslDirEmpty_ReturnsWslError()
    {
        var p = ValidProject() with { Wsl = new WslConfig { WorkingDir = "" } };
        var errors = await ProjectRouter.ValidateAsync(p, _store, isNew: true);

        Assert.IsTrue(errors.Any(e => FieldValue<string>(e, "field") == "wsl.workingDir"));
    }

    [TestMethod]
    public async Task Validate_WslDirNotAbsoluteLinuxPath_ReturnsWslError()
    {
        var p = ValidProject() with { Wsl = new WslConfig { WorkingDir = "home/ubuntu" } };
        var errors = await ProjectRouter.ValidateAsync(p, _store, isNew: true);

        var err = errors.Single();
        Assert.AreEqual("wsl.workingDir", FieldValue<string>(err, "field"));
        StringAssert.Contains(FieldValue<string>(err, "message"), "/");
    }

    // ── Server ───────────────────────────────────────────────────────────────

    [TestMethod]
    public async Task Validate_ServerHostMissing_ReturnsServerHostError()
    {
        var p = ValidProject() with
        {
            Server = new ServerConfig
            {
                Host = "",
                Username = "ubuntu",
                SshKeyPath = "/tmp/key.pem",
                RemoteWorkingDir = "/home/ubuntu",
                RebuildScript = "rebuild.sh"
            }
        };
        var errors = await ProjectRouter.ValidateAsync(p, _store, isNew: true);

        Assert.IsTrue(errors.Any(e => FieldValue<string>(e, "field") == "server.host"));
    }

    [TestMethod]
    public async Task Validate_RemoteWorkingDirNotAbsolute_ReturnsServerError()
    {
        var p = ValidProject() with
        {
            Server = new ServerConfig
            {
                Host = "1.2.3.4",
                Username = "ubuntu",
                SshKeyPath = "/tmp/key.pem",
                RemoteWorkingDir = "home/ubuntu",
                RebuildScript = "rebuild.sh"
            }
        };
        var errors = await ProjectRouter.ValidateAsync(p, _store, isNew: true);

        Assert.IsTrue(errors.Any(e => FieldValue<string>(e, "field") == "server.remoteWorkingDir"));
    }

    [TestMethod]
    public async Task Validate_RebuildScriptWithPathSeparator_ReturnsServerError()
    {
        var p = ValidProject() with
        {
            Server = new ServerConfig
            {
                Host = "1.2.3.4",
                Username = "ubuntu",
                SshKeyPath = "/tmp/key.pem",
                RemoteWorkingDir = "/home/ubuntu",
                RebuildScript = "scripts/rebuild.sh"
            }
        };
        var errors = await ProjectRouter.ValidateAsync(p, _store, isNew: true);

        Assert.IsTrue(errors.Any(e => FieldValue<string>(e, "field") == "server.rebuildScript"));
    }

    // ── Freeform ─────────────────────────────────────────────────────────────

    private static ProjectConfig FreeformProject(FreeformFeatures features) => new()
    {
        Id = "freeform-proj",
        Name = "Freeform Project",
        Type = ProjectType.Freeform,
        Features = features,
        CreatedAt = DateTime.UtcNow,
        ModifiedAt = DateTime.UtcNow,
    };

    [TestMethod]
    public async Task Validate_FreeformNameOnly_NoServerOrGitErrors()
    {
        var p = FreeformProject(new FreeformFeatures { Docker = false, Git = false, Deploy = false, Database = false });
        var errors = await ProjectRouter.ValidateAsync(p, _store, isNew: true);

        Assert.AreEqual(0, errors.Count, string.Join("; ", errors.Select(e => FieldValue<string>(e, "message"))));
    }

    [TestMethod]
    public async Task Validate_FreeformDockerOnly_DoesNotForceServerOrGit()
    {
        var p = FreeformProject(new FreeformFeatures { Docker = true, Git = false, Deploy = false, Database = false })
            with { Wsl = new WslConfig { WorkingDir = "/home/ubuntu/app" } };
        var errors = await ProjectRouter.ValidateAsync(p, _store, isNew: true);

        // No server, no git errors (empty server/git allowed)
        Assert.IsFalse(errors.Any(e => FieldValue<string>(e, "field").StartsWith("server")));
        Assert.IsFalse(errors.Any(e => FieldValue<string>(e, "field") == "gitRepos"));
    }

    [TestMethod]
    public async Task Validate_FreeformDeploySelected_RequiresServer()
    {
        var p = FreeformProject(new FreeformFeatures { Deploy = true });
        var errors = await ProjectRouter.ValidateAsync(p, _store, isNew: true);

        Assert.IsTrue(errors.Any(e => FieldValue<string>(e, "field") == "server.host"));
        Assert.IsTrue(errors.Any(e => FieldValue<string>(e, "field") == "server.sshKeyPath"));
    }

    [TestMethod]
    public async Task Validate_FreeformGitSelected_RequiresGitRepo()
    {
        var p = FreeformProject(new FreeformFeatures { Git = true });
        var errors = await ProjectRouter.ValidateAsync(p, _store, isNew: true);

        Assert.IsTrue(errors.Any(e => FieldValue<string>(e, "field") == "gitRepos"));
        // Git selected should NOT force server info
        Assert.IsFalse(errors.Any(e => FieldValue<string>(e, "field").StartsWith("server")));
    }

    [TestMethod]
    public async Task Validate_FreeformDatabaseSelected_RequiresServer()
    {
        var p = FreeformProject(new FreeformFeatures { Database = true })
            with { Database = new DatabaseConfig { Provider = DbProviderType.MariaDb, ContainerName = "db", DatabaseName = "app", RootUser = "root" } };
        var errors = await ProjectRouter.ValidateAsync(p, _store, isNew: true);

        Assert.IsTrue(errors.Any(e => FieldValue<string>(e, "field") == "server.host"));
        // Database selection should NOT force git
        Assert.IsFalse(errors.Any(e => FieldValue<string>(e, "field") == "gitRepos"));
    }

    [TestMethod]
    public async Task Validate_FreeformGitSelected_WithDockerServices_DoesNotForceServer()
    {
        var svc = new ServiceConfig
        {
            Name = "api",
            VersionFilePath = "/tmp/version.txt",
            BuildContextPath = "/tmp",
            DockerImageName = "nyingi/api"
        };
        var p = FreeformProject(new FreeformFeatures { Docker = true, Git = true, Deploy = false, Database = false })
            with
            {
                Services = [svc],
                GitRepos = [new GitConfig { RepoPath = "/tmp", DeployBranch = "main" }],
                Wsl = new WslConfig { WorkingDir = "/home/ubuntu/app" }
            };
        var errors = await ProjectRouter.ValidateAsync(p, _store, isNew: true);

        Assert.IsFalse(errors.Any(e => FieldValue<string>(e, "field").StartsWith("server")));
        Assert.AreEqual(0, errors.Count, string.Join("; ", errors.Select(e => FieldValue<string>(e, "message"))));
    }

    // ── ID generation ────────────────────────────────────────────────────────

    [TestMethod]
    public async Task GenerateId_SlugifiesName()
    {
        var id = await ProjectRouter.GenerateUniqueIdAsync("My Cool App", _store);
        Assert.AreEqual("my-cool-app", id);
    }

    [TestMethod]
    public async Task GenerateId_CollisionGetsNumericSuffix()
    {
        await _store.SaveAsync(ValidProject("my-app", "My App"));
        var id = await ProjectRouter.GenerateUniqueIdAsync("My App", _store);
        Assert.AreEqual("my-app-2", id);
    }
}
