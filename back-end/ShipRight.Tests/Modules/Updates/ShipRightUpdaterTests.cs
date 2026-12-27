using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ShipRight.Modules.Updates;

namespace ShipRight.Tests.Modules.Updates;

[TestClass]
public class ShipRightUpdaterTests : IDisposable
{
    private const string Feed = "https://updates.test/feed";
    private readonly string _root = Path.Combine(Path.GetTempPath(), "sr-updater-" + Guid.NewGuid().ToString("N"));
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly string _publicKey;
    private readonly string _desktopExe;
    private readonly FeedHandler _feed = new();
    private ProcessStartInfo? _started;

    public ShipRightUpdaterTests()
    {
        Directory.CreateDirectory(_root);
        _publicKey = Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo());
        _desktopExe = Path.Combine(_root, "ShipRight.Desktop.exe");
        File.WriteAllBytes(_desktopExe, [1, 2, 3]);
    }

    public void Dispose()
    {
        _key.Dispose();
        try { if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true); } catch { /* best-effort */ }
    }

    private ShipRightUpdater Updater(string current = "4.34.0", bool supported = true) =>
        new(_root, _feed, feedBase: Feed, currentVersion: current, publicKeySpkiBase64: _publicKey,
            processStarter: psi => _started = psi, supported: supported, clock: () => new DateTime(2026, 12, 27, 12, 0, 0, DateTimeKind.Utc),
            desktopExePath: _desktopExe);

    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private (byte[] Installer, string Json, string Sig) SignedRelease(string version, string? shaOverride = null)
    {
        var installer = Encoding.UTF8.GetBytes("installer-bytes-" + version);
        var url = $"{Feed}/ShipRight-Setup-{version}-win-x64.exe";
        var json = JsonSerializer.Serialize(new
        {
            version,
            notes = "Notes for " + version,
            url,
            sha256 = shaOverride ?? Sha(installer),
            size = installer.LongLength,
        });
        var sig = Convert.ToBase64String(_key.SignData(Encoding.UTF8.GetBytes(json), HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
        return (installer, json, sig);
    }

    private void ServeRelease(string version, string? shaOverride = null)
    {
        var (installer, json, sig) = SignedRelease(version, shaOverride);
        _feed.Routes[$"{Feed}/latest.json"] = (HttpStatusCode.OK, Encoding.UTF8.GetBytes(json));
        _feed.Routes[$"{Feed}/latest.json.sig"] = (HttpStatusCode.OK, Encoding.UTF8.GetBytes(sig));
        _feed.Routes[$"{Feed}/ShipRight-Setup-{version}-win-x64.exe"] = (HttpStatusCode.OK, installer);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 400; i++)
        {
            if (condition()) return;
            await Task.Delay(25);
        }
        Assert.Fail("Timed out waiting for the updater.");
    }

    [TestMethod]
    public async Task Check_offers_a_newer_signed_release_and_its_notes()
    {
        ServeRelease("4.35.0");
        var status = await Updater().CheckAsync(force: true);

        Assert.IsNull(status.Error);
        Assert.AreEqual("4.34.0", status.CurrentVersion);
        Assert.AreEqual("4.35.0", status.Available!.Version);
        Assert.AreEqual("Notes for 4.35.0", status.Available.Notes);
        Assert.AreEqual(22, status.Available.Size);
        Assert.AreEqual(Sha(Encoding.UTF8.GetBytes("installer-bytes-4.35.0")), status.Available.Sha256);
        Assert.IsFalse(status.UpToDate);
        Assert.AreEqual("idle", status.Phase);
    }

    [TestMethod]
    public async Task Check_on_the_same_version_is_up_to_date_with_no_offer()
    {
        ServeRelease("4.34.0");
        var status = await Updater("4.34.0").CheckAsync(force: true);

        Assert.IsNull(status.Available);
        Assert.IsTrue(status.UpToDate);
        Assert.IsNull(status.Error);
    }

    [TestMethod]
    public async Task Check_refuses_a_manifest_with_a_bad_signature()
    {
        var (_, json, _) = SignedRelease("4.35.0");
        _feed.Routes[$"{Feed}/latest.json"] = (HttpStatusCode.OK, Encoding.UTF8.GetBytes(json));
        _feed.Routes[$"{Feed}/latest.json.sig"] = (HttpStatusCode.OK, Encoding.UTF8.GetBytes(Convert.ToBase64String(new byte[64])));

        var status = await Updater().CheckAsync(force: true);

        Assert.IsNull(status.Available);
        StringAssert.Contains(status.Error, "signature is not valid");
        Assert.IsFalse(status.UpToDate);
    }

    [TestMethod]
    public async Task Check_when_no_update_information_exists_says_so()
    {
        var status = await Updater().CheckAsync(force: true);
        StringAssert.Contains(status.Error, "No update information was found");
        Assert.IsNull(status.Available);
    }

    [TestMethod]
    public async Task Download_after_a_check_prepares_a_verified_installer()
    {
        ServeRelease("4.35.0");
        var updater = Updater();
        await updater.CheckAsync(force: true);

        var (started, error) = updater.StartDownload();
        Assert.IsTrue(started, error);
        await WaitUntil(() => updater.Status().Phase == "ready");

        var status = updater.Status();
        Assert.AreEqual(22, status.Downloaded);
        Assert.AreEqual(22, status.Total);
        Assert.IsNull(status.Error);
        var file = Path.Combine(_root, "updates", "ShipRight-Setup-4.35.0-win-x64.exe");
        Assert.IsTrue(File.Exists(file));
        CollectionAssert.AreEqual(Encoding.UTF8.GetBytes("installer-bytes-4.35.0"), File.ReadAllBytes(file));
    }

    [TestMethod]
    public async Task Download_refuses_bytes_that_do_not_match_the_checksum()
    {
        ServeRelease("4.35.0", shaOverride: new string('0', 64));
        var updater = Updater();
        await updater.CheckAsync(force: true);

        updater.StartDownload();
        await WaitUntil(() => updater.Status().Phase == "idle" && updater.Status().Error is not null);

        StringAssert.Contains(updater.Status().Error, "does not match its checksum");
        Assert.IsFalse(File.Exists(Path.Combine(_root, "updates", "ShipRight-Setup-4.35.0-win-x64.exe")));
    }

    [TestMethod]
    public void Settings_are_saved_and_read_back()
    {
        var updater = Updater();
        updater.SaveSettings(new UpdateSettings(false, "4.35.0"));

        var reloaded = Updater();
        Assert.IsFalse(reloaded.Settings.AutoCheck);
        Assert.AreEqual("4.35.0", reloaded.Settings.SkippedVersion);
    }

    [TestMethod]
    public async Task Install_before_a_download_is_refused()
    {
        ServeRelease("4.35.0");
        var updater = Updater();
        await updater.CheckAsync(force: true);

        var (started, error) = updater.StartInstall();

        Assert.IsFalse(started);
        StringAssert.Contains(error, "Download the update first");
        Assert.IsNull(_started);
    }

    [TestMethod]
    public async Task Install_after_a_download_starts_the_helper_and_reports_installing()
    {
        ServeRelease("4.35.0");
        var updater = Updater();
        await updater.CheckAsync(force: true);
        updater.StartDownload();
        await WaitUntil(() => updater.Status().Phase == "ready");

        var (started, error) = updater.StartInstall();

        Assert.IsTrue(started, error);
        Assert.IsNotNull(_started);
        Assert.AreEqual("cmd.exe", _started!.FileName);
        StringAssert.Contains(_started.Arguments, "apply-update.cmd");
        Assert.AreEqual("installing", updater.Status().Phase);
        var script = File.ReadAllText(Path.Combine(_root, "updates", "apply-update.cmd"));
        StringAssert.Contains(script, "/SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS");
        StringAssert.Contains(script, "ShipRight-Setup-4.35.0-win-x64.exe");
        StringAssert.Contains(script, _desktopExe);
    }

    [TestMethod]
    public void Install_script_closes_the_owning_desktop_when_told_to()
    {
        var withPid = ShipRightUpdater.BuildInstallScript(@"C:\tmp\setup.exe", @"C:\app\ShipRight.Desktop.exe", "1234");
        StringAssert.Contains(withPid, "taskkill /PID 1234 /T /F");
        StringAssert.Contains(withPid, "\"C:\\tmp\\setup.exe\" /SILENT");
        StringAssert.Contains(withPid, "start \"\" \"C:\\app\\ShipRight.Desktop.exe\"");

        var withoutPid = ShipRightUpdater.BuildInstallScript(@"C:\tmp\setup.exe", @"C:\app\ShipRight.Desktop.exe", "");
        Assert.IsFalse(withoutPid.Contains("taskkill"));
    }

    [TestMethod]
    public async Task Unsupported_hosts_do_not_check_or_download()
    {
        ServeRelease("4.35.0");
        var updater = Updater(supported: false);
        updater.EnsureCheckedInBackground();
        var status = await updater.CheckAsync(force: true);
        var (started, error) = updater.StartDownload();

        Assert.AreEqual(0, _feed.Calls);
        Assert.IsFalse(status.Supported);
        Assert.IsNull(status.Available);
        Assert.IsFalse(started);
        StringAssert.Contains(error, "Windows desktop app");
    }

    private sealed class FeedHandler : HttpMessageHandler
    {
        public Dictionary<string, (HttpStatusCode Status, byte[] Body)> Routes { get; } = new();
        public int Calls;
        private int _calls;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _calls);
            Calls = _calls;
            if (!Routes.TryGetValue(request.RequestUri!.ToString(), out var route))
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new ByteArrayContent([]) });
            return Task.FromResult(new HttpResponseMessage(route.Status) { Content = new ByteArrayContent(route.Body) });
        }
    }
}
