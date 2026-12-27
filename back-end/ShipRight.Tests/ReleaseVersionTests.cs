using System.Reflection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Projects;

namespace ShipRight.Tests;

[TestClass]
public class ReleaseVersionTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "version.txt")))
            dir = dir.Parent;
        Assert.IsNotNull(dir, "version.txt not found above the test directory");
        return dir.FullName;
    }

    /// <summary>
    /// The assembly carries the release people see, and version.txt is the single place a release bumps. Comparing
    /// the two means a forgotten bump in Directory.Build.props (or a half-done release) fails here instead of in
    /// /api/health on the production host.
    /// </summary>
    [TestMethod]
    public void ServerAssembly_UsesCurrentReleaseVersion()
    {
        var stated = File.ReadAllText(Path.Combine(RepoRoot(), "version.txt")).Trim();
        var version = typeof(ProjectConfig).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;

        Assert.AreEqual(stated, version?.Split('+')[0]);
    }

    /// <summary>
    /// The Windows installer's file name and Add/Remove entry carry AppVersion. It is a literal in shipright.iss (Inno
    /// Setup preprocessor cannot read version.txt), so a forgotten edit there would publish call it the old version
    /// even when the app and the release say the new one.
    /// </summary>
    [TestMethod]
    public void WindowsInstaller_UsesCurrentReleaseVersion()
    {
        var stated = File.ReadAllText(Path.Combine(RepoRoot(), "version.txt")).Trim();
        var iss = File.ReadAllText(Path.Combine(RepoRoot(), "shipright.iss"));
        var match = System.Text.RegularExpressions.Regex.Match(iss, "^\\s*#define AppVersion \"([^\"]+)\"",
            System.Text.RegularExpressions.RegexOptions.Multiline);

        Assert.IsTrue(match.Success, "shipright.iss must define AppVersion");
        Assert.AreEqual(stated, match.Groups[1].Value, "shipright.iss AppVersion is stale");
    }
}
