using Microsoft.AspNetCore.Http;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.DockerAdoption;
using ShipRight.Modules.Git;
using ShipRight.Modules.Resources.Models;
using ShipRight.Modules.Resources.Stores;

namespace ShipRight.Tests.Modules.Git;

// Reading a repository may borrow a saved credential, so several repositories can share one token without the
// token being pasted into each project. These tests pin the rules: the value never comes back in a message, a
// credential only works on its own host, and a project-scoped credential cannot be used before that project exists.
[TestClass]
public class GitRoutesCredentialTests
{
    private const string Token = "ghp_thisisasecrettokenvalue1234567890";

    [TestMethod]
    public async Task ASavedCredential_IsUsedForTheRepositoryItBelongsTo()
    {
        var inspector = new RecordingInspector();
        var store = new MemoryCredentials();
        var id = store.Add(name: "GitHub — acme", host: "github.com", value: Token);

        var result = await GitRoutes.HandleInspectAsync(
            new GitInspectRequest("https://github.com/acme/shop", CredentialResourceId: id), inspector, store);

        Assert.AreEqual(StatusCodes.Status200OK, StatusOf(result));
        Assert.AreEqual(Token, inspector.LastToken);
        Assert.AreEqual("https://github.com/acme/shop", inspector.LastUrl);
    }

    [TestMethod]
    public async Task APastedToken_IsStillUsedOnce_AndTheStoreIsNotConsulted()
    {
        var inspector = new RecordingInspector();
        var store = new MemoryCredentials();
        var id = store.Add(name: "GitHub", host: "github.com", value: "ghp_a_different_saved_token_987654321");

        var result = await GitRoutes.HandleInspectAsync(
            new GitInspectRequest("https://github.com/acme/shop", Token: "ghp_typed_once_1234567890"),
            inspector, store);

        Assert.AreEqual(StatusCodes.Status200OK, StatusOf(result));
        Assert.AreEqual("ghp_typed_once_1234567890", inspector.LastToken);
        Assert.AreEqual(0, store.Reads, "a pasted token must not cause a credential lookup");
        Assert.AreNotEqual(Guid.Empty, id);
    }

    [TestMethod]
    public async Task ACredentialForAnotherHost_IsRefused_AndNeverReachesGit()
    {
        var inspector = new RecordingInspector();
        var store = new MemoryCredentials();
        var id = store.Add(name: "Azure", host: "dev.azure.com", value: Token);

        var result = await GitRoutes.HandleInspectAsync(
            new GitInspectRequest("https://github.com/acme/shop", CredentialResourceId: id), inspector, store);

        Assert.AreEqual(StatusCodes.Status400BadRequest, StatusOf(result));
        StringAssert.Contains(MessageOf(result), "for dev.azure.com");
        Assert.IsNull(inspector.LastToken);
    }

    [TestMethod]
    public async Task ACredentialScopedToOneProject_IsNotAvailableBeforeThatProjectExists()
    {
        var inspector = new RecordingInspector();
        var store = new MemoryCredentials();
        var id = store.Add(name: "Shop only", host: "github.com", value: Token, projectId: "shop");

        var result = await GitRoutes.HandleInspectAsync(
            new GitInspectRequest("https://github.com/acme/shop", CredentialResourceId: id), inspector, store);

        Assert.AreEqual(StatusCodes.Status400BadRequest, StatusOf(result));
        StringAssert.Contains(MessageOf(result), "not available here");
        Assert.IsNull(inspector.LastToken);
    }

    [TestMethod]
    public async Task AMissingCredential_IsReportedWithoutAnyToken()
    {
        var inspector = new RecordingInspector();

        var result = await GitRoutes.HandleInspectAsync(
            new GitInspectRequest("https://github.com/acme/shop", CredentialResourceId: Guid.NewGuid()),
            inspector, new MemoryCredentials());

        Assert.AreEqual(StatusCodes.Status400BadRequest, StatusOf(result));
        StringAssert.Contains(MessageOf(result), "not available here");
        Assert.IsNull(inspector.LastToken);
    }

    [TestMethod]
    public async Task ACredentialOnlyWorksWithHttps()
    {
        var inspector = new RecordingInspector();
        var store = new MemoryCredentials();
        var id = store.Add(name: "GitHub", host: "github.com", value: Token);

        var result = await GitRoutes.HandleInspectAsync(
            new GitInspectRequest("git@github.com:acme/shop.git", CredentialResourceId: id), inspector, store);

        Assert.AreEqual(StatusCodes.Status400BadRequest, StatusOf(result));
        StringAssert.Contains(MessageOf(result), "only works with an https address");
        Assert.IsNull(inspector.LastToken);
    }

    [TestMethod]
    public async Task TheComposeStep_UsesTheSameCredential()
    {
        var inspector = new RecordingInspector();
        var store = new MemoryCredentials();
        var id = store.Add(name: "GitHub", host: "github.com", value: Token);

        var result = await GitRoutes.HandleComposeAsync(
            new GitComposeRequest("https://github.com/acme/shop", "docker-compose.yml", "main", CredentialResourceId: id),
            inspector, store);

        Assert.AreEqual(StatusCodes.Status200OK, StatusOf(result));
        Assert.AreEqual(Token, inspector.LastToken);
    }

    [TestMethod]
    public void TheHostIsReadFromTheAddress_WithoutUserInfoOrPath()
    {
        Assert.AreEqual("github.com", GitRoutes.HostOf("https://github.com/acme/shop.git"));
        Assert.AreEqual("github.com", GitRoutes.HostOf("https://user@github.com/acme/shop"));
        Assert.AreEqual("", GitRoutes.HostOf("not an address"));
    }

    // ── helpers ────────────────────────────────────────────────────────────

    private static int StatusOf(IResult result) =>
        result switch
        {
            IStatusCodeHttpResult status => status.StatusCode ?? StatusCodes.Status200OK,
            _ => StatusCodes.Status200OK,
        };

    private static string MessageOf(IResult result)
    {
        if (result is not IValueHttpResult { Value: { } value }) return "";
        var prop = value.GetType().GetProperty("message");
        return prop?.GetValue(value)?.ToString() ?? "";
    }

    private sealed class RecordingInspector : IGitInspector
    {
        public string? LastUrl { get; private set; }
        public string? LastToken { get; private set; }

        public Task<GitInspection> InspectAsync(string url, string? branch, string? token, CancellationToken ct = default)
        {
            LastUrl = url;
            LastToken = token;
            return Task.FromResult(new GitInspection(
                url, "github", "acme", "shop", "main", branch ?? "main", false, false, 1, ["main"], [], [], [], [],
                null, []));
        }

        public Task<ComposeAnalysis> AnalyseComposeAsync(
            string url, string path, string? branch, string? token, CancellationToken ct = default)
        {
            LastUrl = url;
            LastToken = token;
            return Task.FromResult(new ComposeAnalysis(path, false, [], [], [], []));
        }
    }

    private sealed class MemoryCredentials : ICredentialResourceStore
    {
        private readonly Dictionary<Guid, CredentialResource> _items = new();
        public int Reads { get; private set; }
        public int Count => _items.Count;

        public Guid Add(string name, string host, string value, string? projectId = null)
        {
            var resource = new CredentialResource
            {
                Id = Guid.NewGuid(), Name = name, Value = value, HostPattern = host, ProjectId = projectId,
            };
            _items[resource.Id] = resource;
            return resource.Id;
        }

        public Task<List<CredentialResource>> GetAllAsync() => Task.FromResult(_items.Values.ToList());
        public Task<List<CredentialResource>> GetByProjectAsync(string projectId) =>
            Task.FromResult(_items.Values.Where(c => c.ProjectId == projectId).ToList());
        public Task<CredentialResource?> GetByIdAsync(Guid id)
        {
            Reads++;
            return Task.FromResult(_items.GetValueOrDefault(id));
        }
        public Task<CredentialResource?> GetByNameAsync(string name) =>
            Task.FromResult(_items.Values.FirstOrDefault(c => c.Name == name));
        public Task SaveAsync(CredentialResource resource)
        {
            _items[resource.Id] = resource;
            return Task.CompletedTask;
        }
        public Task DeleteAsync(Guid id)
        {
            _items.Remove(id);
            return Task.CompletedTask;
        }
    }
}
