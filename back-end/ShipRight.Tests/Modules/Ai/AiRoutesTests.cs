using System.Net;
using Hakiri.Ai;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Ai;
using ShipRight.Tests.Modules.Identity;

namespace ShipRight.Tests.Modules.Ai;

// The AI screen is a cloud, Admin surface. The model list is read with the key the person is typing, and the
// address guard still refuses an internal target before any request leaves the process.
[TestClass]
public class AiRoutesTests
{
    private const string Password = "long-enough-1";

    private static InMemoryCloudFactory _factory = null!;

    [ClassInitialize]
    public static void Start(TestContext _) => _factory = new InMemoryCloudFactory();

    [ClassCleanup]
    public static void Stop() => _factory.Dispose();

    private static async Task<ApiClient> Admin()
    {
        var user = _factory.Seed($"ai-admin-{Guid.NewGuid():N}@example.test");
        var client = _factory.NewClient();
        var login = await client.Login(user.Email, Password);
        Assert.AreEqual(HttpStatusCode.OK, login.Status, login.Body);
        return client;
    }

    [TestMethod]
    public async Task AiRoutes_NeedSignIn()
    {
        var status = await _factory.NewClient().Get("/api/ai/status");
        Assert.AreEqual(HttpStatusCode.Unauthorized, status.Status, status.Body);
        Assert.AreEqual("Sign in required.", status.Text("message"));
    }

    [TestMethod]
    public async Task Status_ReportsAManagedKey_WithoutAnyEnvironmentSetup()
    {
        var client = await Admin();

        var status = await client.Get("/api/ai/status");

        Assert.AreEqual(HttpStatusCode.OK, status.Status, status.Body);
        Assert.AreEqual("True", status.Text("encryptionConfigured"));
        Assert.IsNotNull(status.Text("encryptionSource"));
    }

    [TestMethod]
    public async Task TheKeyButton_IsIdempotent()
    {
        var client = await Admin();
        await client.Get("/api/ai/status");

        var result = await client.Post("/api/ai/encryption/ensure", new { });

        Assert.AreEqual(HttpStatusCode.OK, result.Status, result.Body);
        Assert.AreEqual("True", result.Text("configured"));
        Assert.AreEqual("False", result.Text("generated"), "the first use already made one");
    }

    [TestMethod]
    public async Task ModelDiscovery_RefusesAnInternalAddress()
    {
        var client = await Admin();

        var result = await client.Post("/api/ai/models/discover", new { baseUrl = "https://169.254.169.254/latest" });

        Assert.AreEqual(HttpStatusCode.BadRequest, result.Status, result.Body);
        StringAssert.Contains(result.Text("message")!, "not allowed");
    }

    [TestMethod]
    public async Task TheExplainSwitch_IsAcceptedFromTheScreen()
    {
        var client = await Admin();

        var result = await client.Put("/api/ai/settings", new { explain = true });

        Assert.AreEqual(HttpStatusCode.OK, result.Status, result.Body);
        Assert.AreEqual("True", result.Text("explain"));
    }

    [TestMethod]
    public void ARejectedKey_NamesTheAddressAndWhatToDo()
    {
        var message = AiRoutes.DescribeModelError(
            new AiException(AiErrorCode.Unauthorized, "The provider refused the model list (401)."),
            "https://opencode.ai/inference/go/openai/v1");

        StringAssert.Contains(message, "rejected this key");
        StringAssert.Contains(message, "opencode.ai");
        StringAssert.Contains(message, "API key");
    }
}
