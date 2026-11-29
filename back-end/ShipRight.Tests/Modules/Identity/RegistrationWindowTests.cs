using System.Net;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Identity;
using ShipRight.Tests.Modules.Auth;

namespace ShipRight.Tests.Modules.Identity;

// R2, R14: who may create an account. "first-user" lets the operator claim a fresh deployment and then closes the
// door; "closed" never opens it; "open" is the legacy behaviour. An admin can always invite a teammate afterwards.
[TestClass]
public class RegistrationWindowTests
{
    private const string Password = "long-enough-1";

    private static string NewEmail(string prefix) => $"{prefix}-{Guid.NewGuid():N}@example.test";

    [TestMethod]
    public async Task FirstUser_IsWelcome_ThenPublicRegistrationCloses()
    {
        using var factory = new InMemoryCloudFactory(registration: "first-user");

        var first = await factory.NewClient().Register(NewEmail("first"));
        Assert.AreEqual(HttpStatusCode.OK, first.Status, first.Body);

        var email = NewEmail("second");
        var second = await factory.NewClient().Register(email);

        Assert.AreEqual(HttpStatusCode.Forbidden, second.Status, second.Body);
        Assert.AreEqual("True", second.Text("isError"));
        StringAssert.Contains(second.Text("message")!, "Registration is closed");
        Assert.IsNull(factory.Users.Peek(email), "the refused account was not created");
    }

    [TestMethod]
    public async Task SomeoneAlreadyRegistered_CanStillSignIn_WhenTheWindowIsClosed()
    {
        using var factory = new InMemoryCloudFactory(registration: "first-user");
        var email = NewEmail("owner");
        await factory.NewClient().Register(email, Password);

        var login = await factory.NewClient().Login(email, Password);

        Assert.AreEqual(HttpStatusCode.OK, login.Status, login.Body);
    }

    [TestMethod]
    public async Task Closed_RefusesEveryPublicRegistration_ButSeededAccountsWork()
    {
        using var factory = new InMemoryCloudFactory(registration: "closed");
        var admin = factory.Seed(NewEmail("admin"));

        var refused = await factory.NewClient().Register(NewEmail("nobody"));
        Assert.AreEqual(HttpStatusCode.Forbidden, refused.Status, refused.Body);
        Assert.AreEqual(HttpStatusCode.OK, (await factory.NewClient().Login(admin.Email, Password)).Status);
    }

    [TestMethod]
    public async Task Open_KeepsTheLegacyBehaviour()
    {
        using var factory = new InMemoryCloudFactory(registration: "open");

        Assert.AreEqual(HttpStatusCode.OK, (await factory.NewClient().Register(NewEmail("a"))).Status);
        Assert.AreEqual(HttpStatusCode.OK, (await factory.NewClient().Register(NewEmail("b"))).Status);
    }

    [TestMethod]
    public async Task AnInvitedTeammate_IsNeverBlockedByTheWindow()
    {
        using var factory = new InMemoryCloudFactory(registration: "first-user");
        var adminEmail = NewEmail("owner");
        var admin = await factory.NewClient().Register(adminEmail, Password);
        Assert.AreEqual(HttpStatusCode.OK, admin.Status, admin.Body);
        var client = factory.NewClient();
        Assert.AreEqual(HttpStatusCode.OK, (await client.Login(adminEmail, Password)).Status);

        var mateEmail = NewEmail("mate");
        var created = await client.Post("/api/team",
            new { email = mateEmail, name = "Mate", temporaryPassword = "temp-pass-123", role = "Operator" });

        Assert.AreEqual(HttpStatusCode.Created, created.Status, created.Body);
        Assert.AreEqual(HttpStatusCode.OK, (await factory.NewClient().Login(mateEmail, "temp-pass-123")).Status);
    }

    // ── The setting itself ───────────────────────────────────────────────────

    [DataTestMethod]
    [DataRow(null, RegistrationMode.Open)]
    [DataRow("", RegistrationMode.Open)]
    [DataRow("open", RegistrationMode.Open)]
    [DataRow("first-user", RegistrationMode.FirstUser)]
    [DataRow("FIRST-USER", RegistrationMode.FirstUser)]
    [DataRow("closed", RegistrationMode.Closed)]
    [DataRow("CLOSED", RegistrationMode.Closed)]
    [DataRow("anything-else", RegistrationMode.FirstUser)]
    public void TheMode_IsReadLeniently_AndATypoDoesNotOpenTheDoor(string? value, RegistrationMode expected)
    {
        Assert.AreEqual(expected, new RegistrationSettings(value).Mode);
    }

    [TestMethod]
    public void OnlyAFreshDeployment_HasNoAccounts()
    {
        Assert.AreEqual(RegistrationMode.FirstUser, new RegistrationSettings("first-user").Mode);
        Assert.AreNotEqual(RegistrationMode.Closed, new RegistrationSettings("first-user").Mode);
    }
}
