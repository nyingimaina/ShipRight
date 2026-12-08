using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Git;

namespace ShipRight.Tests.Modules.Git;

// The wizard reports what a compose file says before anything is written. These pin the findings that matter.
[TestClass]
public class ComposeAuditTests
{
    private const string Hello = """
        services:
          web:
            image: shipright/hello:r1
            build:
              context: samples/hello
              dockerfile: Dockerfile
            ports:
              - "8088:80"
            environment:
              - ASPNETCORE_ENVIRONMENT=Production
              - DATABASE_URL=${DATABASE_URL}
              - OPTIONAL=${OPTIONAL:-none}
          db:
            image: mariadb:11.8
            environment:
              MYSQL_ROOT_PASSWORD: ${MYSQL_ROOT_PASSWORD}
        """;

    [TestMethod]
    public void ReadsServicesPortsAndVariables()
    {
        var analysis = ComposeAudit.Analyse("samples/hello/docker-compose.yml", Hello, "ShipRight");

        Assert.AreEqual(2, analysis.Services.Count);
        var web = analysis.Services.Single(service => service.Name == "web");
        Assert.AreEqual("shipright/hello", web.Image);
        Assert.AreEqual("shipright/hello:r1", web.DeclaredImage);
        Assert.AreEqual("samples/hello", web.Build!.Context);
        Assert.AreEqual(80, int.Parse(web.Ports.Single().Container));
        Assert.AreEqual("8088", web.Ports.Single().Published);
        Assert.IsNull(web.Ports.Single().HostIp);

        CollectionAssert.Contains(analysis.Variables.Select(v => v.Name).ToList(), "DATABASE_URL");
        var databaseUrl = analysis.Variables.Single(v => v.Name == "DATABASE_URL");
        Assert.IsTrue(databaseUrl.LikelySecret,
            $"{databaseUrl.Name} secret={databaseUrl.LikelySecret} default={databaseUrl.HasDefault} " +
            $"all={string.Join(",", analysis.Variables.Select(v => $"{v.Name}:{v.LikelySecret}"))}");
        Assert.IsFalse(databaseUrl.HasDefault);
        Assert.IsTrue(analysis.Variables.Single(v => v.Name == "OPTIONAL").HasDefault);
    }

    [TestMethod]
    public void TellsABuildTimeVariableFromOneTheAppReads()
    {
        const string text = """
            services:
              web:
                build:
                  context: .
                  args:
                    - NODE_VERSION=${NODE_VERSION}
                    - SHARED=${SHARED}
                environment:
                  - SHARED=${SHARED}
                  - DATABASE_URL=${DATABASE_URL}
            """;

        var analysis = ComposeAudit.Analyse("docker-compose.yml", text, "app");

        Assert.IsTrue(analysis.Variables.Single(v => v.Name == "NODE_VERSION").BuildOnly,
            "read only while the image is built");
        Assert.IsFalse(analysis.Variables.Single(v => v.Name == "SHARED").BuildOnly,
            "also read when the app runs");
        Assert.IsFalse(analysis.Variables.Single(v => v.Name == "DATABASE_URL").BuildOnly);
    }

    [TestMethod]
    public void WarnsAboutAPortOpenToTheWorld()
    {
        var analysis = ComposeAudit.Analyse("docker-compose.yml", Hello, "app");

        Assert.IsTrue(analysis.Warnings.Any(warning => warning.Contains("every interface")));
    }

    [TestMethod]
    public void WarnsAboutPrivilegedHostNetworkAndTheDockerSocket()
    {
        const string text = """
            services:
              agent:
                image: alpine
                privileged: true
                network_mode: host
                volumes:
                  - /var/run/docker.sock:/var/run/docker.sock
            """;

        var analysis = ComposeAudit.Analyse("docker-compose.yml", text, "app");

        Assert.IsTrue(analysis.Warnings.Any(w => w.Contains("runs privileged")));
        Assert.IsTrue(analysis.Warnings.Any(w => w.Contains("host network")));
        Assert.IsTrue(analysis.Warnings.Any(w => w.Contains("Docker socket")));
    }

    [TestMethod]
    public void WarnsAboutAFloatingImage()
    {
        const string text = """
            services:
              api:
                image: acme/api
            """;

        var analysis = ComposeAudit.Analyse("docker-compose.yml", text, "app");

        Assert.IsTrue(analysis.Warnings.Any(w => w.Contains("floats")));
    }

    [TestMethod]
    public void APinnedImageAndLoopbackPort_AreQuiet()
    {
        const string text = """
            services:
              api:
                image: acme/api:1.2.3
                ports:
                  - "127.0.0.1:8080:8080"
            """;

        var analysis = ComposeAudit.Analyse("docker-compose.yml", text, "app");

        Assert.AreEqual(0, analysis.Warnings.Count(warning => warning.Contains("floats") || warning.Contains("every interface")));
    }

    [DataTestMethod]
    [DataRow("docker-compose.override.yml")]
    [DataRow("compose.override.yaml")]
    [DataRow("deploy/compose.prod.override.yml")]
    public void OverrideFiles_AreFlagged(string path)
    {
        Assert.IsTrue(ComposeAudit.Analyse(path, "services:\n  web:\n    image: alpine:3", "app").OverrideOnly);
    }

    [TestMethod]
    public void ARegularFile_IsNotAnOverride()
    {
        Assert.IsFalse(ComposeAudit.Analyse("docker-compose.yml", "services:\n  web:\n    image: alpine:3", "app").OverrideOnly);
    }

    [TestMethod]
    public void AnEmptyFile_IsReported_NotThrown()
    {
        var analysis = ComposeAudit.Analyse("docker-compose.yml", "", "app");

        Assert.AreEqual(0, analysis.Services.Count);
        Assert.IsTrue(analysis.Warnings.Any(warning => warning.Contains("No usable services")));
    }

    [TestMethod]
    public void AComposeVariableImage_ResolvesToItsFallback()
    {
        const string text = """
            services:
              web:
                image: ${WEB_TAG:-shipright/hello:latest}
                build:
                  context: samples/hello
            """;

        var service = ComposeAudit.Analyse("samples/hello/docker-compose.yml", text, "ShipRight").Services.Single();

        Assert.AreEqual("shipright/hello", service.Image);
        Assert.AreEqual("${WEB_TAG:-shipright/hello:latest}", service.DeclaredImage);
    }

    [TestMethod]
    public void ABareVariableImage_FallsBackToTheRepositoryName()
    {
        const string text = """
            services:
              worker:
                image: ${WORKER_IMAGE}
                build:
                  context: .
            """;

        var service = ComposeAudit.Analyse("deploy/docker-compose.yml", text, "ShipRight").Services.Single();

        Assert.AreEqual("shipright/worker", service.Image);
    }
}
