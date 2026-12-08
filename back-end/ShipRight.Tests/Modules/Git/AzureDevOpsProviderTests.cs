using System.Net;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Git;

namespace ShipRight.Tests.Modules.Git;

// Azure DevOps is a first-class repository provider: the same inspector reads it, so the Direct Deploy wizard works
// with an organisation's Azure repository without a second code path. These tests pin the REST calls and the token.
[TestClass]
public class AzureDevOpsProviderTests
{
    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public HttpRequestMessage? LastRequest { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            LastRequest = request;
            return Task.FromResult(respond(request));
        }
    }

    private static (AzureDevOpsProvider Provider, Handler Handler) Create(Func<HttpRequestMessage, HttpResponseMessage> respond)
    {
        var handler = new Handler(respond);
        return (new AzureDevOpsProvider(new HttpClient(handler)), handler);
    }

    private static HttpResponseMessage Json(string text, HttpStatusCode code = HttpStatusCode.OK) =>
        new(code) { Content = new StringContent(text, Encoding.UTF8, "application/json") };

    private static GitUrlInfo Url() => GitUrl.Parse("https://dev.azure.com/acme/Shop/_git/shop")!;

    [TestMethod]
    public void TheProviderClaimsAzureAddressesOnly()
    {
        var provider = new AzureDevOpsProvider(new HttpClient());

        Assert.IsTrue(provider.CanHandle(Url()));
        Assert.IsFalse(provider.CanHandle(GitUrl.Parse("https://github.com/acme/shop")!));
        Assert.IsFalse(provider.CanHandle(GitUrl.Parse("https://gitlab.com/acme/shop")!));
    }

    [TestMethod]
    public async Task ReadsTheRepository_WithTheTokenAsBasicAuth()
    {
        var (provider, handler) = Create(_ => Json(
            """{"id":"11111111-2222-3333-4444-555555555555","name":"shop","defaultBranch":"refs/heads/master","webUrl":"https://dev.azure.com/acme/Shop/_git/shop","project":{"visibility":"private"}}"""));

        var info = await provider.GetRepoAsync(Url(), "pat-value-123", default);

        Assert.AreEqual("master", info.DefaultBranch);
        Assert.IsTrue(info.Private);
        Assert.AreEqual("azure", info.Provider);
        StringAssert.Contains(handler.LastRequest!.RequestUri!.ToString(),
            "https://dev.azure.com/acme/Shop/_apis/git/repositories/shop?api-version=7.1");
        Assert.AreEqual("Basic", handler.LastRequest.Headers.Authorization!.Scheme);
        Assert.AreEqual(Convert.ToBase64String(Encoding.ASCII.GetBytes(":pat-value-123")),
            handler.LastRequest.Headers.Authorization.Parameter);
    }

    [TestMethod]
    public async Task ReadsBranches_AndDropsTheRefPrefix()
    {
        var (provider, _) = Create(_ => Json(
            """{"count":2,"value":[{"name":"refs/heads/main","objectId":"abc"},{"name":"refs/heads/release/2","objectId":"def"}]}"""));

        var branches = await provider.GetBranchesAsync(Url(), null, default);

        Assert.AreEqual(2, branches.Count);
        Assert.AreEqual("main", branches[0].Name);
        Assert.AreEqual("abc", branches[0].Sha);
        Assert.AreEqual("release/2", branches[1].Name);
    }

    [TestMethod]
    public async Task ReadsTheTree_AsRelativePaths()
    {
        var (provider, handler) = Create(_ => Json(
            """{"value":[{"path":"/docker-compose.yml","gitObjectType":"blob"},{"path":"/src","gitObjectType":"tree"}]}"""));

        var tree = await provider.GetTreeAsync(Url(), "master", null, default);

        Assert.AreEqual(2, tree.Entries.Count);
        Assert.AreEqual("docker-compose.yml", tree.Entries[0].Path);
        Assert.AreEqual("blob", tree.Entries[0].Type);
        Assert.AreEqual("src", tree.Entries[1].Path);
        Assert.AreEqual("tree", tree.Entries[1].Type);
        StringAssert.Contains(handler.LastRequest!.RequestUri!.ToString(), "versionDescriptor.version=master");
    }

    [TestMethod]
    public async Task ReadsAFile()
    {
        var (provider, handler) = Create(_ => Json("""{"path":"/src/app.cs","content":"class App {}"}"""));

        var content = await provider.GetFileAsync(Url(), "master", "/src/app.cs", null, default);

        Assert.AreEqual("class App {}", content);
        StringAssert.Contains(handler.LastRequest!.RequestUri!.ToString(), "path=src%2Fapp.cs");
        StringAssert.Contains(handler.LastRequest.RequestUri!.ToString(), "includeContent=true");
    }

    [TestMethod]
    public async Task TheAzureSignInPage_IsReportedAsATokenProblem()
    {
        var (provider, _) = Create(_ => new HttpResponseMessage(HttpStatusCode.NonAuthoritativeInformation));

        var error = await Assert.ThrowsExceptionAsync<GitProviderException>(
            () => provider.GetRepoAsync(Url(), "expired", default));

        StringAssert.Contains(error.Message, "asked for sign-in");
    }

    [TestMethod]
    public async Task AMissingRepository_SaysSoWithoutLeakingTheToken()
    {
        var (provider, _) = Create(_ => new HttpResponseMessage(HttpStatusCode.NotFound));

        var error = await Assert.ThrowsExceptionAsync<GitProviderException>(
            () => provider.GetRepoAsync(Url(), "pat-value-123", default));

        StringAssert.Contains(error.Message, "not found");
        Assert.IsFalse(error.Message.Contains("pat-value-123", StringComparison.Ordinal));
    }

    [TestMethod]
    public async Task TheOlderVisualStudioAddressUsesItsOwnApiBase()
    {
        var (provider, handler) = Create(_ => Json(
            """{"name":"Jattac.Apps.CompanyMan","defaultBranch":"refs/heads/main","project":{"visibility":"private"}}"""));
        var url = GitUrl.Parse(
            "https://nyingi.visualstudio.com/DefaultCollection/Jattac.Apps.CompanyMan/_git/Jattac.Apps.CompanyMan")!;

        await provider.GetRepoAsync(url, null, default);

        Assert.AreEqual(
            "https://nyingi.visualstudio.com/Jattac.Apps.CompanyMan/_apis/git/repositories/Jattac.Apps.CompanyMan?api-version=7.1",
            handler.LastRequest!.RequestUri!.ToString());
    }
}
