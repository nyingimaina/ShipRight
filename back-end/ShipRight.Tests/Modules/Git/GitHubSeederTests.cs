using System.Net;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Git;

namespace ShipRight.Tests.Modules.Git;

[TestClass]
public class GitHubSeederTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Path)> Calls { get; } = [];
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Calls.Add((request.Method, request.RequestUri!.AbsolutePath));
            if (request.Content is not null) Bodies.Add(await request.Content.ReadAsStringAsync(ct));
            return respond(request);
        }
    }

    private static HttpResponseMessage Json(string text, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(text, Encoding.UTF8, "application/json") };

    private static GitHubSeeder Seeder(Func<HttpRequestMessage, HttpResponseMessage>? respond = null)
    {
        var handler = new Handler(respond ?? Default);
        var client = new HttpClient(handler) { BaseAddress = new Uri("https://api.github.com/") };
        return new GitHubSeeder(client);
    }

    private static HttpResponseMessage Default(HttpRequestMessage request)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (request.Method == HttpMethod.Get && path.EndsWith("/repos/acme/shop")) return Json("""{"default_branch":"main"}""");
        if (request.Method == HttpMethod.Get && path.Contains("/git/ref/heads/")) return Json("""{"object":{"sha":"head1"}}""");
        if (request.Method == HttpMethod.Get && path.Contains("/contents/")) return Json("""{}""", HttpStatusCode.NotFound);
        if (request.Method == HttpMethod.Get && path.Contains("/git/commits/head1")) return Json("""{"tree":{"sha":"tree1"}}""");
        if (request.Method == HttpMethod.Post && path.EndsWith("/git/blobs")) return Json("""{"sha":"blob1"}""", HttpStatusCode.Created);
        if (request.Method == HttpMethod.Post && path.EndsWith("/git/trees")) return Json("""{"sha":"tree2"}""", HttpStatusCode.Created);
        if (request.Method == HttpMethod.Post && path.EndsWith("/git/commits")) return Json("""{"sha":"commit2"}""", HttpStatusCode.Created);
        if (request.Method == HttpMethod.Patch && path.Contains("/git/refs/heads/")) return Json("""{"object":{"sha":"commit2"}}""");
        if (request.Method == HttpMethod.Post && path.EndsWith("/git/refs")) return Json("""{"ref":"refs/heads/shipright/add-compose"}""", HttpStatusCode.Created);
        if (request.Method == HttpMethod.Post && path.EndsWith("/pulls"))
            return Json("""{"html_url":"https://github.com/acme/shop/pull/7"}""", HttpStatusCode.Created);
        return Json("{}");
    }

    private static GitUrlInfo Url() => GitUrl.Parse("https://github.com/acme/shop")!;

    [TestMethod]
    public void ADeployFileMustBeAYamlPathInsideTheRepository()
    {
        Assert.IsNull(GitHubSeeder.PathProblem("docker-compose.yml"));
        Assert.IsNull(GitHubSeeder.PathProblem("deploy/compose.yaml"));
        StringAssert.Contains(GitHubSeeder.PathProblem("../compose.yml")!, "inside the repository");
        StringAssert.Contains(GitHubSeeder.PathProblem("/etc/compose.yml")!, "inside the repository");
        StringAssert.Contains(GitHubSeeder.PathProblem("compose.txt")!, "yml");
    }

    [TestMethod]
    public async Task CommitsTheFileDirectly_WhenAskedTo()
    {
        var seeder = Seeder();
        var result = await seeder.SeedAsync(Url(), "tok", "docker-compose.yml", "services:\n  app:\n",
            "main", GitSeedMode.Commit, "Add compose");

        Assert.AreEqual("Commit", result.Mode);
        Assert.AreEqual("main", result.Branch);
        Assert.AreEqual("commit2", result.Commit);
        Assert.IsNull(result.PullRequestUrl);
    }

    [TestMethod]
    public async Task OpensAPullRequestOnANewBranch_ByDefault()
    {
        var seeder = Seeder();
        var result = await seeder.SeedAsync(Url(), "tok", "docker-compose.yml", "services: {}",
            "main", GitSeedMode.PullRequest, "Add compose");

        Assert.AreEqual("PullRequest", result.Mode);
        StringAssert.StartsWith(result.Branch, "shipright/add-docker-compose-");
        Assert.AreEqual("https://github.com/acme/shop/pull/7", result.PullRequestUrl);
    }

    [TestMethod]
    public async Task RefusesToOverwriteAnExistingFile()
    {
        var seeder = Seeder(request =>
            request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.Contains("/contents/")
                ? Json("""{"name":"docker-compose.yml"}""")
                : Default(request));

        var error = await Assert.ThrowsExceptionAsync<GitProviderException>(() =>
            seeder.SeedAsync(Url(), "tok", "docker-compose.yml", "services: {}",
                "main", GitSeedMode.Commit, "Add compose"));

        StringAssert.Contains(error.Message, "already exists");
        Assert.AreEqual(HttpStatusCode.Conflict, error.Status);
    }

    [TestMethod]
    public async Task ExplainsAReadOnlyToken()
    {
        var seeder = Seeder(request =>
            request.Method == HttpMethod.Patch
                ? Json("""{"message":"Resource not accessible by personal access token"}""", HttpStatusCode.Forbidden)
                : Default(request));

        var error = await Assert.ThrowsExceptionAsync<GitProviderException>(() =>
            seeder.SeedAsync(Url(), "tok", "docker-compose.yml", "services: {}",
                "main", GitSeedMode.Commit, "Add compose"));

        StringAssert.Contains(error.Message, "Contents: write");
    }

    [TestMethod]
    public async Task SendsNoWriteWhenTheFileAlreadyExists()
    {
        var handler = new Handler(request =>
            request.Method == HttpMethod.Get && request.RequestUri!.AbsolutePath.Contains("/contents/")
                ? Json("""{"name":"docker-compose.yml"}""")
                : Default(request));
        var seeder = new GitHubSeeder(new HttpClient(handler) { BaseAddress = new Uri("https://api.github.com/") });

        await Assert.ThrowsExceptionAsync<GitProviderException>(() =>
            seeder.SeedAsync(Url(), "tok", "docker-compose.yml", "services: {}",
                "main", GitSeedMode.Commit, "Add compose"));

        Assert.IsFalse(handler.Calls.Any(call => call.Method == HttpMethod.Post));
    }
}
