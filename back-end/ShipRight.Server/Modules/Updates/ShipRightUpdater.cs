using System.Diagnostics;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using Serilog;

namespace ShipRight.Modules.Updates;

public sealed record UpdateAvailableView(string Version, string Notes, long Size, string Sha256);

public sealed record UpdateSettings(bool AutoCheck = true, string? SkippedVersion = null);

/// <summary>What the update card shows; <see cref="Phase"/> is idle, checking, downloading, ready or installing.</summary>
public sealed record UpdateStatusView(
    bool Supported,
    string CurrentVersion,
    string Phase,
    bool AutoCheck,
    string? SkippedVersion,
    UpdateAvailableView? Available,
    string? CheckedAtUtc,
    long Downloaded,
    long Total,
    string? Error,
    bool UpToDate,
    IReadOnlyList<string> Blockers);

/// <summary>
/// Self-update for the Windows desktop app (BRS 7.13). Checks the signed manifest published on GitHub (hourly in the
/// background, or on demand), downloads and verifies the installer (signature, size, SHA-256), and installs it only
/// when a person asks. Nothing installs or restarts on its own; the caller checks no build, deploy or database
/// operation is running first.
/// </summary>
public sealed class ShipRightUpdater
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(1);
    private static readonly TimeSpan ManifestTimeout = TimeSpan.FromSeconds(15);

    private readonly string _dataDir;
    private readonly string _feedBase;
    private readonly string _currentVersion;
    private readonly string _publicKey;
    private readonly bool _supported;
    private readonly string _desktopExePath;
    private readonly Func<DateTime> _clock;
    private readonly Action<ProcessStartInfo> _processStarter;
    private readonly HttpClient _http;
    private readonly object _gate = new();

    private UpdateSettings _settings;
    private UpdateInfo? _available;
    private DateTime? _checkedAtUtc;
    private DateTime? _lastAttemptUtc;
    private Task? _checkTask;
    private Task? _downloadTask;
    private string? _downloadedPath;
    private string? _downloadedVersion;
    private long _downloaded;
    private long _downloadTotal;
    private string? _error;
    private bool _installing;

    public ShipRightUpdater(
        string dataDir,
        HttpMessageHandler? handler = null,
        string? feedBase = null,
        string? currentVersion = null,
        string? publicKeySpkiBase64 = null,
        Action<ProcessStartInfo>? processStarter = null,
        bool? supported = null,
        Func<DateTime>? clock = null,
        string? desktopExePath = null)
    {
        _dataDir = dataDir;
        _feedBase = (feedBase ?? Environment.GetEnvironmentVariable("SHIPRIGHT_UPDATE_BASE") ?? UpdateManifest.FeedBase).TrimEnd('/');
        _currentVersion = currentVersion ?? UpdateManifest.CurrentVersion();
        _publicKey = publicKeySpkiBase64 ?? UpdateManifest.PublicKeySpkiB64;
        _supported = supported ?? OperatingSystem.IsWindows();
        _desktopExePath = desktopExePath ?? Path.Combine(AppContext.BaseDirectory, "ShipRight.Desktop.exe");
        _clock = clock ?? (() => DateTime.UtcNow);
        _processStarter = processStarter ?? (psi => Process.Start(psi));
        _http = handler is null ? new HttpClient() : new HttpClient(handler);
        _http.Timeout = Timeout.InfiniteTimeSpan;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ShipRight-Updater/" + _currentVersion);
        _settings = LoadSettings();
    }

    private string SettingsPath => Path.Combine(_dataDir, "update-settings.json");

    private UpdateSettings LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsPath)) return new UpdateSettings();
            var loaded = JsonSerializer.Deserialize<UpdateSettings>(File.ReadAllText(SettingsPath),
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            return loaded ?? new UpdateSettings();
        }
        catch
        {
            return new UpdateSettings();
        }
    }

    public UpdateSettings Settings
    {
        get { lock (_gate) return _settings; }
    }

    public void SaveSettings(UpdateSettings settings)
    {
        lock (_gate)
        {
            _settings = new UpdateSettings(settings.AutoCheck,
                string.IsNullOrWhiteSpace(settings.SkippedVersion) ? null : settings.SkippedVersion.Trim());
        }
        try
        {
            Directory.CreateDirectory(_dataDir);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(Settings));
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Could not save update settings");
        }
    }

    public UpdateStatusView Status()
    {
        lock (_gate) return StatusLocked();
    }

    private UpdateStatusView StatusLocked()
    {
        var downloading = _downloadTask is { IsCompleted: false };
        var checking = _checkTask is { IsCompleted: false };
        var ready = _available is not null && _downloadedPath is not null && _downloadedVersion == _available.Version && File.Exists(_downloadedPath);
        var phase = _installing ? "installing"
            : downloading ? "downloading"
            : ready ? "ready"
            : checking ? "checking"
            : "idle";
        var available = _available is null ? null
            : new UpdateAvailableView(_available.Version, _available.Notes, _available.Size, _available.Sha256);
        var upToDate = _checkedAtUtc is not null && _available is null && _error is null && !checking;
        return new UpdateStatusView(_supported, _currentVersion, phase, _settings.AutoCheck, _settings.SkippedVersion,
            available, _checkedAtUtc?.ToString("O"), _downloaded, _downloadTotal, _error, upToDate, []);
    }

    /// <summary>Runs the hourly background check once when the app asks for its status; never blocks.</summary>
    public void EnsureCheckedInBackground()
    {
        if (!_supported) return;
        lock (_gate)
        {
            if (!_settings.AutoCheck) return;
            if (_checkTask is { IsCompleted: false } || _downloadTask is { IsCompleted: false } || _installing) return;
            if (_lastAttemptUtc is { } last && _clock() - last < CheckEvery) return;
            _lastAttemptUtc = _clock();
            _error = null;
            _checkTask = Task.Run(() => CheckCoreAsync(CancellationToken.None));
        }
    }

    public async Task<UpdateStatusView> CheckAsync(bool force, CancellationToken ct = default)
    {
        if (!_supported) return Status();
        Task? running;
        lock (_gate)
        {
            if (_checkTask is { IsCompleted: false } current)
            {
                running = current;
            }
            else
            {
                if (!force && _error is null && _lastAttemptUtc is { } last && _clock() - last < CheckEvery)
                    return StatusLocked();
                _lastAttemptUtc = _clock();
                _error = null;
                _checkTask = Task.Run(() => CheckCoreAsync(ct), ct);
                running = _checkTask;
            }
        }
        if (running is not null)
        {
            try { await running; } catch { /* the error is on the status */ }
        }
        return Status();
    }

    private async Task CheckCoreAsync(CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(ManifestTimeout);
            var baseUrl = _feedBase;
            var manifest = await GetBytesAsync($"{baseUrl}/latest.json", UpdateManifest.MaxManifestBytes, timeout.Token);
            var signature = await GetBytesAsync($"{baseUrl}/latest.json.sig", 1024, timeout.Token);
            var (info, error) = UpdateManifest.VerifyAndParse(manifest, signature, baseUrl, _publicKey);
            lock (_gate)
            {
                if (error is not null || info is null)
                {
                    _error = error ?? "The update information is not valid.";
                    _available = null;
                    return;
                }
                _checkedAtUtc = _clock();
                _error = null;
                _available = UpdateManifest.IsNewer(_currentVersion, info.Version) ? info : null;
                if (_available is null || _downloadedVersion != _available.Version)
                {
                    _downloadedPath = null;
                    _downloadedVersion = null;
                    _downloaded = 0;
                    _downloadTotal = 0;
                }
            }
        }
        catch (OperationCanceledException)
        {
            lock (_gate) _error = "The update check timed out.";
        }
        catch (UpdateHttpException ex)
        {
            lock (_gate) _error = ex.Message;
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Update check failed");
            lock (_gate) _error = "Could not reach the update server.";
        }
    }

    public (bool Started, string? Error) StartDownload()
    {
        lock (_gate)
        {
            if (!_supported) return (false, "Updates are installed by the Windows desktop app.");
            if (_available is null) return (false, "No update is available to download.");
            if (_available.Version == _downloadedVersion && _downloadedPath is not null && File.Exists(_downloadedPath))
                return (true, null);
            if (_downloadTask is { IsCompleted: false }) return (true, null);
            if (_installing) return (false, "An update is already being installed.");
            var info = _available;
            _error = null;
            _downloaded = 0;
            _downloadTotal = info.Size;
            _downloadTask = Task.Run(() => DownloadCoreAsync(info));
            return (true, null);
        }
    }

    private async Task DownloadCoreAsync(UpdateInfo info)
    {
        var updatesDir = Path.Combine(_dataDir, "updates");
        var target = Path.Combine(updatesDir, $"ShipRight-Setup-{info.Version}-win-x64.exe");
        var part = target + ".part";
        try
        {
            Directory.CreateDirectory(updatesDir);
            if (File.Exists(target) && VerifyFile(target, info) is null)
            {
                lock (_gate)
                {
                    _downloadedPath = target;
                    _downloadedVersion = info.Version;
                    _downloaded = info.Size;
                    _error = null;
                }
                return;
            }

            using var response = await _http.GetAsync(info.Url, HttpCompletionOption.ResponseHeadersRead);
            if (!response.IsSuccessStatusCode)
                throw new UpdateHttpException($"The update server answered {(int)response.StatusCode}.");
            if (response.Content.Headers.ContentLength is { } announced && announced != info.Size)
                throw new UpdateHttpException("The update has the wrong size and was refused.");

            long done = 0;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var input = await response.Content.ReadAsStreamAsync())
            await using (var output = File.Create(part))
            {
                var buffer = new byte[64 * 1024];
                int read;
                while ((read = await input.ReadAsync(buffer)) > 0)
                {
                    done += read;
                    if (done > info.Size)
                        throw new UpdateHttpException("The downloaded update is larger than expected and was discarded.");
                    hash.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0, read));
                    lock (_gate) _downloaded = done;
                }
            }

            if (done != info.Size)
                throw new UpdateHttpException("The downloaded update is incomplete and was discarded.");
            var actual = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            if (actual != info.Sha256)
                throw new UpdateHttpException("The downloaded update does not match its checksum and was discarded.");

            File.Move(part, target, overwrite: true);
            lock (_gate)
            {
                _downloadedPath = target;
                _downloadedVersion = info.Version;
                _downloaded = info.Size;
                _error = null;
            }
        }
        catch (Exception ex)
        {
            try { if (File.Exists(part)) File.Delete(part); } catch { /* best-effort */ }
            Log.Warning(ex, "Update download failed");
            lock (_gate)
            {
                _downloaded = 0;
                _error = ex is UpdateHttpException ? ex.Message : "The update download was interrupted. Try again.";
            }
        }
    }

    public (bool Started, string? Error) StartInstall()
    {
        lock (_gate)
        {
            if (!_supported) return (false, "Updates are installed by the Windows desktop app.");
            if (_available is null) return (false, "No update is ready to install.");
            if (_installing) return (true, null);
            var path = _downloadedPath;
            if (path is null || _downloadedVersion != _available.Version || !File.Exists(path))
                return (false, "Download the update first.");
            var verifyError = VerifyFile(path, _available);
            if (verifyError is not null)
            {
                _downloadedPath = null;
                _downloadedVersion = null;
                _error = verifyError;
                return (false, verifyError);
            }

            var desktop = _desktopExePath;
            if (!File.Exists(desktop))
                return (false, "This is a server-only install. Update the server together with the desktop app.");

            try
            {
                var updatesDir = Path.Combine(_dataDir, "updates");
                Directory.CreateDirectory(updatesDir);
                var scriptPath = Path.Combine(updatesDir, "apply-update.cmd");
                File.WriteAllText(scriptPath, BuildInstallScript(path, desktop, Environment.GetEnvironmentVariable("SHIPRIGHT_DESKTOP_PID")));
                _installing = true;
                _error = null;
                _processStarter(new ProcessStartInfo("cmd.exe", $"/c \"{scriptPath}\"")
                {
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Hidden,
                    WorkingDirectory = updatesDir,
                });
                return (true, null);
            }
            catch (Exception ex)
            {
                _installing = false;
                _error = $"Could not start the installer: {ex.Message}";
                return (false, _error);
            }
        }
    }

    /// <summary>
    /// The helper script: wait for the server to answer and exit, close the desktop shell it belongs to, run the
    /// installer silently (which waits for the files to be free) and open the new version.
    /// </summary>
    internal static string BuildInstallScript(string installerPath, string desktopPath, string? desktopPid)
    {
        static string Q(string path) => "\"" + path.Replace("\"", "") + "\"";
        var kill = int.TryParse(desktopPid, out var pid) && pid > 0
            ? $"taskkill /PID {pid} /T /F >nul 2>&1\r\n"
            : string.Empty;
        return "@echo off\r\n" +
               "ping -n 3 127.0.0.1 >nul\r\n" +
               kill +
               $"{Q(installerPath)} /SILENT /SUPPRESSMSGBOXES /NORESTART /CLOSEAPPLICATIONS /RESTARTAPPLICATIONS\r\n" +
               $"start \"\" {Q(desktopPath)}\r\n";
    }

    internal static string? VerifyFile(string path, UpdateInfo info)
    {
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists) return "The downloaded update is missing.";
            if (file.Length != info.Size) return "The downloaded update has the wrong size and was discarded.";
            using var stream = File.OpenRead(path);
            var hash = Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
            return hash == info.Sha256 ? null : "The downloaded update does not match its checksum and was discarded.";
        }
        catch (Exception ex)
        {
            return $"The downloaded update could not be read: {ex.Message}";
        }
    }

    private async Task<byte[]> GetBytesAsync(string url, int maxBytes, CancellationToken ct)
    {
        try
        {
            using var response = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode == global::System.Net.HttpStatusCode.NotFound)
                throw new UpdateHttpException("No update information was found.");
            if (!response.IsSuccessStatusCode)
                throw new UpdateHttpException($"The update server answered {(int)response.StatusCode}.");
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream();
            var chunk = new byte[8192];
            int read;
            while ((read = await stream.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + read > maxBytes)
                    throw new UpdateHttpException("The update information is unexpectedly large and was refused.");
                buffer.Write(chunk, 0, read);
            }
            return buffer.ToArray();
        }
        catch (OperationCanceledException) { throw; }
        catch (UpdateHttpException) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or IOException)
        {
            throw new UpdateHttpException("Could not reach the update server.");
        }
    }

    private sealed class UpdateHttpException(string message) : Exception(message);
}
