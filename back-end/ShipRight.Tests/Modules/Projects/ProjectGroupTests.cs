using Microsoft.AspNetCore.Http;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Projects;

namespace ShipRight.Tests.Modules.Projects;

// Groups are navigation only. These tests pin that they cannot nest more than one level, cannot be duplicated in the
// same place, and cannot be deleted while they still hold projects without saying where those should go.
[TestClass]
public class ProjectGroupTests
{
    private sealed class MemoryGroups : IProjectGroupStore
    {
        private readonly Dictionary<string, ProjectGroup> _groups = new();

        public int Count => _groups.Count;
        public Task<List<ProjectGroup>> GetAllAsync() => Task.FromResult(_groups.Values.ToList());
        public Task<ProjectGroup?> GetByIdAsync(string id) => Task.FromResult(_groups.GetValueOrDefault(id));
        public Task<ProjectGroup?> GetByNameAsync(string? parentId, string name) =>
            Task.FromResult(_groups.Values.FirstOrDefault(g =>
                g.ParentId == parentId && string.Equals(g.Name, name, StringComparison.OrdinalIgnoreCase)));
        public Task SaveAsync(ProjectGroup group)
        {
            _groups[group.Id] = group;
            return Task.CompletedTask;
        }
        public Task DeleteAsync(string id)
        {
            _groups.Remove(id);
            return Task.CompletedTask;
        }
        public ProjectGroup Add(string name, string? parentId = null)
        {
            var group = new ProjectGroup
            {
                Id = Guid.NewGuid().ToString(), Name = name, ParentId = parentId,
                CreatedAt = DateTime.UtcNow, ModifiedAt = DateTime.UtcNow,
            };
            _groups[group.Id] = group;
            return group;
        }
    }

    private sealed class MemoryProjects : IProjectStore
    {
        private readonly Dictionary<string, ProjectConfig> _projects = new();
        public int Count => _projects.Count;
        public Task<List<ProjectConfig>> GetAllAsync() => Task.FromResult(_projects.Values.ToList());
        public Task<ProjectConfig?> GetByIdAsync(string id) => Task.FromResult(_projects.GetValueOrDefault(id));
        public Task<ProjectConfig?> GetByNameAsync(string name) => Task.FromResult(_projects.Values.FirstOrDefault(p => p.Name == name));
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
        public ProjectConfig Add(string name, string? groupId = null)
        {
            var project = new ProjectConfig { Id = name.ToLowerInvariant(), Name = name, GroupId = groupId };
            _projects[project.Id] = project;
            return project;
        }
    }

    private static int StatusOf(IResult result) => result switch
    {
        IStatusCodeHttpResult status => status.StatusCode ?? StatusCodes.Status200OK,
        _ => StatusCodes.Status200OK,
    };

    [TestMethod]
    public async Task CreatesAGroup()
    {
        var store = new MemoryGroups();

        var result = await ProjectGroupRouter.HandleCreateAsync(
            new ProjectGroupRouter.GroupInput("Acme", null), store);

        Assert.AreEqual(StatusCodes.Status201Created, StatusOf(result));
        Assert.AreEqual(1, store.Count);
        Assert.AreEqual("Acme", (await store.GetAllAsync()).Single().Name);
    }

    [TestMethod]
    public async Task RefusesTheSameNameInTheSamePlace()
    {
        var store = new MemoryGroups();
        store.Add("Acme");

        var result = await ProjectGroupRouter.HandleCreateAsync(
            new ProjectGroupRouter.GroupInput("acme", null), store);

        Assert.AreEqual(StatusCodes.Status400BadRequest, StatusOf(result));
        Assert.AreEqual(1, store.Count);
    }

    [TestMethod]
    public async Task AllowsTheSameNameUnderADifferentParent()
    {
        var store = new MemoryGroups();
        var acme = store.Add("Acme");
        var beta = store.Add("Beta");

        var underBeta = await ProjectGroupRouter.HandleCreateAsync(
            new ProjectGroupRouter.GroupInput("Shop", beta.Id), store);

        Assert.AreEqual(StatusCodes.Status201Created, StatusOf(underBeta));
        Assert.IsNotNull(underBeta);
        Assert.AreNotEqual(acme.Id, beta.Id);
    }

    [TestMethod]
    public async Task RefusesMoreThanOneLevel()
    {
        var store = new MemoryGroups();
        var root = store.Add("Acme");
        var child = store.Add("Shop", root.Id);

        var result = await ProjectGroupRouter.HandleCreateAsync(
            new ProjectGroupRouter.GroupInput("Deeper", child.Id), store);

        Assert.AreEqual(StatusCodes.Status400BadRequest, StatusOf(result));
    }

    [TestMethod]
    public async Task RefusesAGroupInsideItself()
    {
        var store = new MemoryGroups();
        var group = store.Add("Acme");

        var result = await ProjectGroupRouter.HandleUpdateAsync(
            group.Id, new ProjectGroupRouter.GroupInput("Acme", group.Id), store);

        Assert.AreEqual(StatusCodes.Status400BadRequest, StatusOf(result));
    }

    [TestMethod]
    public async Task RefusesToDeleteAGroupThatHoldsProjectsWithoutADestination()
    {
        var groups = new MemoryGroups();
        var projects = new MemoryProjects();
        var group = groups.Add("Acme");
        projects.Add("Shop", group.Id);

        var result = await ProjectGroupRouter.HandleDeleteAsync(group.Id, null, groups, projects);

        Assert.AreEqual(StatusCodes.Status409Conflict, StatusOf(result));
        Assert.AreEqual(1, groups.Count);
        Assert.AreEqual(group.Id, (await projects.GetByIdAsync("shop"))!.GroupId);
    }

    [TestMethod]
    public async Task DeletingWithNone_UngroupsTheProjects()
    {
        var groups = new MemoryGroups();
        var projects = new MemoryProjects();
        var group = groups.Add("Acme");
        projects.Add("Shop", group.Id);

        var result = await ProjectGroupRouter.HandleDeleteAsync(group.Id, "none", groups, projects);

        Assert.AreEqual(StatusCodes.Status204NoContent, StatusOf(result));
        Assert.AreEqual(0, groups.Count);
        Assert.IsNull((await projects.GetByIdAsync("shop"))!.GroupId);
    }

    [TestMethod]
    public async Task DeletingWithATarget_MovesTheProjects()
    {
        var groups = new MemoryGroups();
        var projects = new MemoryProjects();
        var group = groups.Add("Acme");
        var target = groups.Add("Beta");
        projects.Add("Shop", group.Id);

        var result = await ProjectGroupRouter.HandleDeleteAsync(group.Id, target.Id, groups, projects);

        Assert.AreEqual(StatusCodes.Status204NoContent, StatusOf(result));
        Assert.AreEqual(target.Id, (await projects.GetByIdAsync("shop"))!.GroupId);
    }

    [TestMethod]
    public async Task RefusesToDeleteAGroupThatContainsGroups()
    {
        var groups = new MemoryGroups();
        var projects = new MemoryProjects();
        var root = groups.Add("Acme");
        groups.Add("Shop", root.Id);

        var result = await ProjectGroupRouter.HandleDeleteAsync(root.Id, "none", groups, projects);

        Assert.AreEqual(StatusCodes.Status409Conflict, StatusOf(result));
        Assert.AreEqual(2, groups.Count);
    }

    [TestMethod]
    public async Task AProjectCannotPointAtAGroupThatDoesNotExist()
    {
        var groups = new MemoryGroups();

        var problem = await ProjectRouter.GroupProblemAsync(Guid.NewGuid().ToString(), groups);

        Assert.IsNotNull(problem);
        StringAssert.Contains(problem, "no longer exists");
    }

    [TestMethod]
    public async Task AnUngroupedProjectIsAlwaysAllowed()
    {
        Assert.IsNull(await ProjectRouter.GroupProblemAsync(null, new MemoryGroups()));
        Assert.IsNull(await ProjectRouter.GroupProblemAsync("", new MemoryGroups()));
    }

    [TestMethod]
    public async Task ASaveThatDoesNotMentionAGroupKeepsTheOneItHad()
    {
        var inner = new MemoryProjects();
        var project = inner.Add("Shop", "group-1");
        var store = new GroupPreservingProjectStore(inner);

        await store.SaveAsync(project with { Name = "Renamed", GroupId = null });

        Assert.AreEqual("group-1", (await inner.GetByIdAsync(project.Id))!.GroupId);
    }

    [TestMethod]
    public async Task ASaveThatDoesNotMentionNetworkingKeepsTheLiveOne()
    {
        var inner = new MemoryProjects();
        var project = inner.Add("Shop");
        var networking = new ProjectNetworking { Enabled = true, Hostname = "shop.example.com", Service = "web", Port = 3000, HostPort = 21001 };
        await inner.SaveAsync(project with { Networking = networking });
        var store = new GroupPreservingProjectStore(inner);

        await store.SaveAsync(project with { Name = "Renamed", Networking = null });

        Assert.AreEqual(networking, (await inner.GetByIdAsync(project.Id))!.Networking);
    }

    [TestMethod]
    public async Task AnEmptyGroupIsAnExplicitUngroup()
    {
        var inner = new MemoryProjects();
        var project = inner.Add("Shop", "group-1");
        var store = new GroupPreservingProjectStore(inner);

        await store.SaveAsync(project with { GroupId = "" });

        Assert.AreEqual("", (await inner.GetByIdAsync(project.Id))!.GroupId);
    }
}
