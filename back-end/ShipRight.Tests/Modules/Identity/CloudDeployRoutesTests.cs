using System.Net;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Identity;
using ShipRight.Tests.Modules.Auth;

namespace ShipRight.Tests.Modules.Identity;

// Deploys are not a desktop-only feature: a signed-in Operator must be able to dry-run, deploy and roll back a
// project in cloud mode, and an anonymous caller must never reach those routes. The company scoping itself is
// covered by the MariaDB suite (CloudApiIdentityTests); this file pins the routing, the policy and the roles.
[TestClass]
public class CloudDeployRoutesTests
{
    private const string Password = "long-enough-1";

    private static InMemoryCloudFactory _factory = null!;

    [ClassInitialize]
    public static void Start(TestContext _) => _factory = new InMemoryCloudFactory();

    [ClassCleanup]
    public static void Stop() => _factory.Dispose();

    private static async Task<ApiClient> SignedIn(AppUser user)
    {
        var client = _factory.NewClient();
        var login = await client.Login(user.Email, Password);
        Assert.AreEqual(HttpStatusCode.OK, login.Status, login.Body);
        return client;
    }

    // ── The routes exist in cloud mode and are guarded ───────────────────────

    [DataTestMethod]
    [DataRow("POST", "/api/jit/abc/dry-run")]
    [DataRow("POST", "/api/jit/abc/deploy")]
    [DataRow("POST", "/api/jit/abc/rollback")]
    [DataRow("POST", "/api/jit/abc/recover")]
    [DataRow("POST", "/api/jit/abc/restart-all")]
    [DataRow("GET", "/api/jit/abc/config")]
    [DataRow("GET", "/api/jit/abc/hints")]
    [DataRow("GET", "/api/jit/abc/releases")]
    [DataRow("GET", "/api/jit/abc/credentials")]
    [DataRow("POST", "/api/jit/abc/git-access")]
    [DataRow("POST", "/api/jit/abc/deploy-key")]
    [DataRow("POST", "/api/bootstrap/plan")]
    [DataRow("POST", "/api/bootstrap/apply")]
    public async Task DeployRoutes_ExistInCloudMode_AndNeedSignIn(string method, string url)
    {
        var result = await _factory.NewClient().Send(new HttpMethod(method), url, method == "GET" ? null : new { });

        Assert.AreEqual(HttpStatusCode.Unauthorized, result.Status, $"{method} {url}: {result.Body}");
        Assert.AreEqual("Sign in required.", result.Text("message"));
    }

    // ── A Viewer cannot deploy; an Operator reaches the service ──────────────

    [TestMethod]
    public async Task Viewer_CannotDeploy_OperatorReachesTheService()
    {
        var viewer = await SignedIn(_factory.Seed($"viewer-{Guid.NewGuid():N}@example.test", AppRoles.Viewer));
        var op = await SignedIn(_factory.Seed($"op-{Guid.NewGuid():N}@example.test", AppRoles.Operator));

        var refused = await viewer.Post("/api/jit/abc/dry-run", new { });
        Assert.AreEqual(HttpStatusCode.Forbidden, refused.Status, refused.Body);

        // Not found, not an empty 200 and not a routing miss: the request reached the deploy service.
        var reached = await op.Post("/api/jit/abc/dry-run", new { });
        Assert.AreEqual(HttpStatusCode.NotFound, reached.Status, reached.Body);
        Assert.AreEqual("True", reached.Text("isError"));
        StringAssert.Contains(reached.Text("message")!, "not found");
    }

    [TestMethod]
    public async Task Admin_CanReadReleases_AndAnUnknownProject_IsReported()
    {
        var admin = await SignedIn(_factory.Seed($"admin-{Guid.NewGuid():N}@example.test", AppRoles.Admin));

        var releases = await admin.Get("/api/jit/abc/releases");

        Assert.AreEqual(HttpStatusCode.OK, releases.Status, releases.Body);
        Assert.AreEqual("Unknown", releases.Text("phase"));
        StringAssert.Contains(releases.Text("error")!, "not found");
    }

    [TestMethod]
    public async Task Health_StaysPublic_WhenDeployRoutesAreMapped()
    {
        var health = await _factory.NewClient().Get("/api/health");

        Assert.AreEqual(HttpStatusCode.OK, health.Status);
        Assert.AreEqual("healthy", health.Text("status"));
    }
}
