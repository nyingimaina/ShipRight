using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Database;
using ShipRight.Modules.Projects;
using ShipRight.Modules.Servers;

namespace ShipRight.Tests.Modules.Database;

/// <summary>
/// A project carries a snapshot of its server, but the server record is the authority: a database-only or imported
/// project can have an empty SSH key while the linked server record holds it. Database work must not fail with
/// "No SSH key is configured for this server" when the key is one lookup away.
/// </summary>
[TestClass]
public class ProjectServerResolverTests
{
    private static ProjectConfig Project(ServerConfig server, string serverId = "", string serverRefId = "") => new()
    {
        Id = "p1",
        Name = "Dailies",
        ServerId = serverId,
        Server = server with { Id = serverRefId },
    };

    private static ServerConfig Stored() => new()
    {
        Id = "s1",
        Name = "Dailies database",
        Host = "18.188.252.153",
        Username = "ubuntu",
        SshKeyPath = "/root/.shipright/keys/s1.pem",
        TailnetId = "tailnet-1",
        RemoteWorkingDir = "/home/ubuntu/lattice-database-docker",
        ManagedSshKey = true,
        ManagedSshKeyAuthorized = true,
    };

    [TestMethod]
    public async Task Fills_an_empty_ssh_key_from_the_linked_server_record()
    {
        var project = Project(new ServerConfig { Host = "18.188.252.153", Username = "ubuntu" }, serverId: "s1");

        var resolved = await ProjectServerResolver.ResolveAsync(project, new MemoryServerStore(Stored()));

        Assert.AreEqual("/root/.shipright/keys/s1.pem", resolved.Server.SshKeyPath);
        Assert.AreEqual("tailnet-1", resolved.Server.TailnetId);
        Assert.AreEqual("Dailies database", resolved.Server.Name);
        Assert.IsTrue(resolved.Server.ManagedSshKey);
        Assert.AreEqual("s1", resolved.Server.Id);
    }

    [TestMethod]
    public async Task The_server_record_wins_over_a_stale_project_copy()
    {
        var stale = new ServerConfig
        {
            Id = "s1",
            Host = "10.0.0.1",
            Username = "old",
            SshKeyPath = @"C:\Users\me\old-key.pem",
        };
        var project = Project(stale, serverRefId: "s1");

        var resolved = await ProjectServerResolver.ResolveAsync(project, new MemoryServerStore(Stored()));

        Assert.AreEqual("18.188.252.153", resolved.Server.Host);
        Assert.AreEqual("ubuntu", resolved.Server.Username);
        Assert.AreEqual("/root/.shipright/keys/s1.pem", resolved.Server.SshKeyPath);
    }

    [TestMethod]
    public async Task Blanks_in_the_server_record_fall_back_to_the_project_copy()
    {
        var stored = new ServerConfig { Id = "s1", Host = "18.188.252.153", Username = "ubuntu" };
        var project = Project(new ServerConfig { Host = "old-host", Username = "ubuntu", SshKeyPath = "/keys/local.pem" }, serverId: "s1");

        var resolved = await ProjectServerResolver.ResolveAsync(project, new MemoryServerStore(stored));

        Assert.AreEqual("18.188.252.153", resolved.Server.Host, "a set field on the server record wins");
        Assert.AreEqual("/keys/local.pem", resolved.Server.SshKeyPath, "an empty field keeps what the project had");
    }

    [TestMethod]
    public async Task A_project_with_no_linked_server_is_left_alone()
    {
        var project = Project(new ServerConfig { Host = "host", Username = "ubuntu", SshKeyPath = "/keys/own.pem" });

        var resolved = await ProjectServerResolver.ResolveAsync(project, new MemoryServerStore(Stored()));

        Assert.AreSame(project, resolved);
    }

    [TestMethod]
    public async Task A_deleted_server_record_leaves_the_project_copy_in_place()
    {
        var project = Project(new ServerConfig { Host = "host", Username = "ubuntu", SshKeyPath = "/keys/own.pem" }, serverId: "gone");

        var resolved = await ProjectServerResolver.ResolveAsync(project, new MemoryServerStore());

        Assert.AreSame(project, resolved);
    }

    private sealed class MemoryServerStore(params ServerConfig[] servers) : IServerStore
    {
        public Task<List<ServerConfig>> GetAllAsync() => Task.FromResult(servers.ToList());
        public Task<ServerConfig?> GetByIdAsync(string id) => Task.FromResult(servers.FirstOrDefault(s => s.Id == id));
        public Task SaveAsync(ServerConfig server) => Task.CompletedTask;
        public Task DeleteAsync(string id) => Task.CompletedTask;
    }
}
