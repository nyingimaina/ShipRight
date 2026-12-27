using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Identity;
using ShipRight.Modules.Platform;
using ShipRight.Modules.Projects;
using ShipRight.RuntimeConfig;
using ShipRight.Server;

namespace ShipRight.Tests.Modules.Platform;

// The machine running ShipRight is one machine for every company in cloud. These tests pin the consequence: the
// routes that act on that machine are never mounted in cloud, and a cloud project cannot name a folder on it.
// The table is built by the same ApplicationRoutes.Map the server calls, so this is what production serves.
[TestClass]
public class HostScopedRouteTests
{
    private static string TempDir() =>
        Path.Combine(Path.GetTempPath(), "shipright-routes-" + Guid.NewGuid().ToString("N")[..8]);

    private static WebApplication Build(bool cloudMode)
    {
        var dataDir = TempDir();
        var builder = WebApplication.CreateBuilder();
        CloudDiRegistrar.Register(builder.Services, builder.Configuration, dataDir);
        var app = builder.Build();
        var profile = AppProfile.Resolve([], null, null, dataDir,
            Path.GetTempPath(), Path.GetTempPath());
        ApplicationRoutes.Map(app, cloudMode, profile);
        return app;
    }

    private static List<string> ApiRoutes(WebApplication app) =>
        ((IEndpointRouteBuilder)app).DataSources
            .SelectMany(source => source.Endpoints)
            .Select(endpoint => endpoint is RouteEndpoint route ? route.RoutePattern.RawText ?? "" : "")
            .Where(pattern => pattern.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
            .ToList();

    [TestMethod]
    public void TheCloudApp_MountsNoRouteThatTouchesTheHostFileSystem()
    {
        var routes = ApiRoutes(Build(cloudMode: true));

        // Prefix -> what it would let a workspace Admin do on the shared machine.
        var forbidden = new (string Prefix, string Why)[]
        {
            ("/api/fs", "read or write any file on the machine running ShipRight"),
            ("/api/setup", "write project files, run git and browse the machine"),
            ("/api/system/shutdown", "stop the app for every company"),
            ("/api/system/check", "install packages on the machine"),
            ("/api/system/docker-cleanup", "delete images on the machine"),
            ("/api/system/disk-job", "schedule disk work on the machine"),
            ("/api/system/wsl-disk", "resize the machine's disks"),
            ("/api/system/host-swap", "change the machine's swap"),
            ("/api/system/elevation", "ask about Windows privileges on the machine"),
            ("/api/system/restart-elevated", "restart the machine's app with higher rights"),
            ("/api/projects/{id}/refresh-paths", "re-read a folder on the machine"),
            ("/api/projects/{id}/space/clean", "delete images and build copies on the machine"),
            ("/api/projects/{id}/local-cleanup", "delete images on the machine"),
            ("/api/projects/{id}/local-cleanup-policy", "change image cleanup on the machine"),
        };

        Assert.IsTrue(routes.Count > 50, $"expected the cloud route table, found {routes.Count}");

        foreach (var (prefix, why) in forbidden)
        {
            var found = routes.Where(pattern =>
                pattern.Equals(prefix, StringComparison.OrdinalIgnoreCase) ||
                pattern.StartsWith(prefix + "/", StringComparison.OrdinalIgnoreCase)).ToList();
            Assert.AreEqual(0, found.Count,
                $"cloud must not mount {prefix} ({why}); found: {string.Join(", ", found)}");
        }
    }

    [TestMethod]
    public void TheCloudApp_StillMountsEverythingDirectDeployNeeds()
    {
        var routes = ApiRoutes(Build(cloudMode: true));

        foreach (var required in new[]
                 {
                     "/api/git/inspect", "/api/git/compose", "/api/bootstrap/plan", "/api/bootstrap/apply",
                     "/api/jit/{id}/config", "/api/jit/{id}/dry-run", "/api/jit/{id}/deploy",
                     "/api/servers", "/api/projects", "/api/project-groups",
                 })
        {
            Assert.IsTrue(routes.Any(pattern => pattern.Equals(required, StringComparison.OrdinalIgnoreCase)),
                $"Direct Deploy needs {required} in cloud");
        }
    }

    [TestMethod]
    public void TheCloudApp_MountsSqlScriptUploadButNotTheHostFileBrowser()
    {
        var routes = ApiRoutes(Build(cloudMode: true));

        CollectionAssert.Contains(routes, "/api/projects/{id}/db/scripts");
        CollectionAssert.Contains(routes, "/api/projects/{id}/db/scripts/{token}/preview");
        CollectionAssert.Contains(routes, "/api/servers/{serverId}/db/scripts");
        Assert.IsFalse(routes.Any(pattern => pattern.StartsWith("/api/fs", StringComparison.OrdinalIgnoreCase)),
            "the script runner must not depend on browsing the shared host");
    }

    [TestMethod]
    public void Desktop_StillMountsTheHostRoutes()
    {
        // The same services a cloud host registers, so every handler's parameter resolves; only the route list is
        // under test here. It proves the host routes still exist on the desktop side of the switch.
        var dataDir = TempDir();
        var builder = WebApplication.CreateBuilder();
        CloudDiRegistrar.Register(builder.Services, builder.Configuration, dataDir);
        var app = builder.Build();
        HostScopedRoutes.Map(app);

        var routes = ApiRoutes(app);

        CollectionAssert.Contains(routes, "/api/fs/list");
        CollectionAssert.Contains(routes, "/api/fs/read");
        CollectionAssert.Contains(routes, "/api/fs/upload");
        CollectionAssert.Contains(routes, "/api/setup/plan");
        CollectionAssert.Contains(routes, "/api/setup/apply");
    }

    [TestMethod]
    public void AViewerCannotReadAServersFiles()
    {
        // A server's files hold its .env and keys: reading them is an operation, not a dashboard.
        Assert.AreEqual(AppRoles.Operator, RoleAccessRules.RequiredRole("GET", "/api/servers/abc/files"));
        Assert.AreEqual(AppRoles.Operator, RoleAccessRules.RequiredRole("GET", "/api/servers/abc/files/read"));
        Assert.AreEqual(AppRoles.Operator, RoleAccessRules.RequiredRole("GET", "/api/servers/abc/files/download"));
        // Reading the server itself stays open to a Viewer.
        Assert.AreEqual(AppRoles.Viewer, RoleAccessRules.RequiredRole("GET", "/api/servers/abc"));
    }

    [TestMethod]
    public async Task ACloudProject_CannotNameAFolderOnTheShipRightMachine()
    {
        var store = new MemoryProjectStore();
        var project = CloudProject() with
        {
            GitRepos = [new GitConfig { RepoPath = "/root/.shipright/other-company", DeployBranch = "main" }],
            Wsl = new WslConfig { WorkingDir = "/root/.shipright" },
        };

        var errors = await ProjectRouter.ValidateAsync(project, store, isNew: true, serverSide: true);

        StringAssert.Contains(Serialised(errors), "not a folder on the ShipRight machine");
        StringAssert.Contains(Serialised(errors), "no WSL folder");
    }

    [TestMethod]
    public async Task AnExistingCloudProject_KeepsTheFolderItAlreadyHad_SoItCanStillBeEdited()
    {
        var store = new MemoryProjectStore();
        var existing = CloudProject() with
        {
            Id = "legacy",
            GitRepos = [new GitConfig { RepoPath = "/home/old/checkout", DeployBranch = "main" }],
            Wsl = new WslConfig { WorkingDir = "/home/old" },
        };
        await store.SaveAsync(existing);

        var errors = await ProjectRouter.ValidateAsync(
            existing with { Name = "Renamed" }, store, isNew: false, serverSide: true);

        Assert.AreEqual(0, errors.Count, Serialised(errors));
    }

    [TestMethod]
    public async Task AnExistingCloudProject_CannotMoveToAnotherFolderOnTheShipRightMachine()
    {
        var store = new MemoryProjectStore();
        var existing = CloudProject() with
        {
            Id = "legacy",
            GitRepos = [new GitConfig { RepoPath = "/home/old/checkout", DeployBranch = "main" }],
            Wsl = new WslConfig { WorkingDir = "/home/old" },
        };
        await store.SaveAsync(existing);

        var errors = await ProjectRouter.ValidateAsync(
            existing with
            {
                GitRepos = [new GitConfig { RepoPath = "/root/.shipright/keys", DeployBranch = "main" }],
            },
            store, isNew: false, serverSide: true);

        StringAssert.Contains(Serialised(errors), "not a folder on the ShipRight machine");
    }

    private static ProjectConfig CloudProject() => new()
    {
        Name = "Shop",
        Type = ProjectType.Pipeline,
        ServerId = "srv-1",
        Server = new ServerConfig
        {
            Id = "srv-1", Host = "shop.example.com", Username = "ubuntu",
            SshKeyPath = "/root/.shipright/keys/srv-1", RemoteWorkingDir = "/home/ubuntu/shop",
        },
        Source = new ShipRight.Modules.Platform.ProjectSource(
            ShipRight.Modules.Platform.ProjectSourceKind.GitRepository, "git@github.com:acme/shop.git", "main"),
    };

    private static string Serialised(IEnumerable<object> errors) =>
        Newtonsoft.Json.JsonConvert.SerializeObject(errors);

    private sealed class MemoryProjectStore : IProjectStore
    {
        private readonly Dictionary<string, ProjectConfig> _projects = new();

        public int Count => _projects.Count;
        public Task<List<ProjectConfig>> GetAllAsync() => Task.FromResult(_projects.Values.ToList());
        public Task<ProjectConfig?> GetByIdAsync(string id) => Task.FromResult(_projects.GetValueOrDefault(id));
        public Task<ProjectConfig?> GetByNameAsync(string name) =>
            Task.FromResult(_projects.Values.FirstOrDefault(p => p.Name == name));
        public Task SaveAsync(ProjectConfig project)
        {
            _projects[project.Id] = project;
            return Task.CompletedTask;
        }
        public Task DeleteAsync(string id)
        {
            _projects.Remove(id);
            return Task.CompletedTask;
        }
    }
}
