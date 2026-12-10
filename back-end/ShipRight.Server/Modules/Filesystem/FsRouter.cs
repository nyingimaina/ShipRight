using System.Diagnostics;
using System.Text;
using ShipRight.Modules.ServerNetwork;
using ShipRight.Shared.SshRunner;

namespace ShipRight.Modules.Filesystem;

public static class FsRouter
{
    private const int MaxPathLength = 4096;
    private const int SshConnectTimeoutSecs = 15;
    private const long MaxReadBytes = 512 * 1024;

    /// <summary>
    /// The answer for a file over the preview limit. Same plain message as ever, plus the size and the limit, so a screen can offer
    /// to go on without a preview (the file itself is never limited: running a script reads it where it is).
    /// </summary>
    public static object TooLargeToPreview(long length) => new
    {
        isError = true,
        message = $"File too large to preview ({length:N0} bytes; limit is {MaxReadBytes / 1024} KB).",
        tooLarge = true,
        sizeBytes = length,
        limitBytes = MaxReadBytes,
    };

    public static void MapFsRoutes(this WebApplication app)
    {
        app.MapGet("/api/fs/shortcuts", async () =>
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

            var commonFolders = new[]
            {
                new { label = "Home",      path = home },
                new { label = "Desktop",   path = Environment.GetFolderPath(Environment.SpecialFolder.Desktop) },
                new { label = "Documents", path = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) },
                new { label = "Downloads", path = Path.Combine(home, "Downloads") },
            }
            .Where(f => !string.IsNullOrEmpty(f.path) && Directory.Exists(f.path))
            .ToList();

            // No DriveType filter — filtering silently drops drives on some Windows configurations.
            var drives = DriveInfo.GetDrives()
                .Select(d => new { label = d.Name.TrimEnd('\\'), path = d.RootDirectory.FullName })
                .ToList();

            // wsl --list --quiet reads the registry directly; works even with no distro running.
            var wslDistros = new List<object>();
            try
            {
                var proc = Process.Start(new ProcessStartInfo
                {
                    FileName = "wsl",
                    Arguments = "--list --quiet",
                    RedirectStandardOutput = true,
                    StandardOutputEncoding = Encoding.Unicode,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                });
                if (proc != null)
                {
                    var output = await proc.StandardOutput.ReadToEndAsync();
                    await proc.WaitForExitAsync();
                    wslDistros.AddRange(
                        output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                              .Select(n => n.Trim())
                              .Where(n => !string.IsNullOrEmpty(n))
                              .Select(n => (object)new { label = n, path = $@"\\wsl.localhost\{n}" })
                    );
                }
            }
            catch { /* WSL not installed */ }

            Console.WriteLine($"[fs/shortcuts] drives={drives.Count} commonFolders={commonFolders.Count} wsl={wslDistros.Count}");
            return Results.Ok(new { commonFolders, drives, wsl = wslDistros });
        });

        app.MapGet("/api/fs/list", (string? path, bool showHidden = false) =>
        {
            var dir = string.IsNullOrWhiteSpace(path)
                ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                : path;

            if (dir.Contains("..") || dir.Contains('\0') || dir.Length > MaxPathLength)
                return Results.BadRequest(new { isError = true, message = "Invalid path." });

            if (!Directory.Exists(dir))
                return Results.NotFound(new { isError = true, message = $"Directory not found: {dir}" });

            var parentDir = Path.GetDirectoryName(dir);

            try
            {
                var entries = Directory.GetFileSystemEntries(dir)
                    .Select(e =>
                    {
                        var name = Path.GetFileName(e);
                        var isDir = Directory.Exists(e);
                        return new { name, path = e, isDirectory = isDir };
                    })
                    .Where(e => showHidden || !e.name.StartsWith('.'))
                    .OrderByDescending(e => e.isDirectory)
                    .ThenBy(e => e.name, StringComparer.OrdinalIgnoreCase)
                    .ToList();

                return Results.Ok(new { path = dir, parent = parentDir, entries });
            }
            catch (UnauthorizedAccessException)
            {
                return Results.Ok(new { path = dir, parent = parentDir, entries = Array.Empty<object>() });
            }
        });

        app.MapGet("/api/fs/read", (string path) =>
        {
            if (string.IsNullOrWhiteSpace(path))
                return Results.BadRequest(new { isError = true, message = "path is required." });
            if (path.Contains("..") || path.Contains('\0') || path.Length > MaxPathLength)
                return Results.BadRequest(new { isError = true, message = "Invalid path." });
            if (!File.Exists(path))
                return Results.NotFound(new { isError = true, message = $"File not found: {path}" });

            var info = new FileInfo(path);
            if (info.Length > MaxReadBytes)
                return Results.BadRequest(TooLargeToPreview(info.Length));

            try
            {
                var content = File.ReadAllText(path);
                return Results.Text(content, "text/plain");
            }
            catch (UnauthorizedAccessException)
            {
                return Results.BadRequest(new { isError = true, message = "Access denied." });
            }
        });

        // Upload into the folder being browsed. In cloud mode the app can only see its own filesystem, so this is how a
        // file that lives on the person's computer reaches it.
        app.MapPost("/api/fs/upload", async (HttpRequest http) =>
        {
            if (!http.HasFormContentType)
                return Results.BadRequest(new { isError = true, message = "Upload the file as a form." });

            var form = await http.ReadFormAsync();
            var file = form.Files["file"];
            if (file is null)
                return Results.BadRequest(new { isError = true, message = "Choose a file to upload." });

            await using var content = file.OpenReadStream();
            var result = FsUpload.SaveToFullPath(form["directory"], file.FileName, content, file.Length);
            return result.Error is null
                ? Results.Ok(new { path = result.Path })
                : Results.Json(new { isError = true, message = result.Error }, statusCode: result.Status);
        });

        app.MapGet("/api/fs/remote/list", async (string host, string user, string keyPath, string? path, KnownHostsStore knownHosts, IServerNetworkResolver networks, bool showHidden = false) =>
        {
            if (string.IsNullOrWhiteSpace(host) || string.IsNullOrWhiteSpace(user) || string.IsNullOrWhiteSpace(keyPath))
                return Results.BadRequest(new { isError = true, message = "host, user, and keyPath are required." });

            var remotePath = string.IsNullOrWhiteSpace(path) ? $"/home/{user}" : path;
            if (remotePath.Contains('\0'))
                return Results.BadRequest(new { isError = true, message = "Invalid path." });

            try
            {
                using var connection = await RoutedSftp.OpenForHostAsync(
                    networks, host, 22, user, keyPath, knownHosts, TimeSpan.FromSeconds(SshConnectTimeoutSecs));
                var sftp = connection.Client;
                Console.WriteLine($"[fs/remote/list] connected {user}@{host} path={remotePath}");

                try
                {
                    var entries = sftp.ListDirectory(remotePath)
                        .Where(e => e.Name != "." && e.Name != "..")
                        .Where(e => showHidden || !e.Name.StartsWith('.'))
                        .OrderByDescending(e => e.IsDirectory)
                        .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase)
                        .Select(e => new { name = e.Name, path = e.FullName, isDirectory = e.IsDirectory })
                        .ToList();

                    var parent = ComputeRemoteParent(remotePath);

                    return Results.Ok(new { path = remotePath, parent, entries });
                }
                finally
                {
                    sftp.Disconnect();
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[fs/remote/list] error: {ex.Message}");
                return Results.BadRequest(new { isError = true, message = $"SSH error: {ex.Message}" });
            }
        });
    }

    /// <summary>POST /api/fs/remote/mkdir — creates one folder under a remote directory (the picker's "New folder").</summary>
    public static void MapFsRemoteMkdirRoute(this WebApplication app)
    {
        app.MapPost("/api/fs/remote/mkdir", async (RemoteMkdirRequest req, KnownHostsStore knownHosts, IServerNetworkResolver networks) =>
        {
            if (string.IsNullOrWhiteSpace(req.Host) || string.IsNullOrWhiteSpace(req.User) || string.IsNullOrWhiteSpace(req.KeyPath))
                return Results.BadRequest(new { isError = true, message = "host, user, and keyPath are required." });
            if (string.IsNullOrWhiteSpace(req.Parent) || req.Parent.Contains('\0'))
                return Results.BadRequest(new { isError = true, message = "Choose the folder to create it in first." });
            var problem = RemoteFolderName.Validate(req.Name);
            if (problem is not null)
                return Results.BadRequest(new { isError = true, message = problem });

            var target = RemoteFolderName.Join(req.Parent, req.Name!);
            try
            {
                using var connection = await RoutedSftp.OpenForHostAsync(
                    networks, req.Host, 22, req.User, req.KeyPath, knownHosts, TimeSpan.FromSeconds(SshConnectTimeoutSecs));
                var sftp = connection.Client;
                try
                {
                    if (sftp.Exists(target))
                        return Results.Conflict(new { isError = true, message = $"\"{req.Name!.Trim()}\" already exists in {req.Parent}." });
                    sftp.CreateDirectory(target);
                    Console.WriteLine($"[fs/remote/mkdir] created {target} on {req.User}@{req.Host}");
                    return Results.Ok(new { path = target });
                }
                finally { sftp.Disconnect(); }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[fs/remote/mkdir] error: {ex.Message}");
                return Results.BadRequest(new { isError = true, message = $"Could not create the folder: {ex.Message}" });
            }
        });
    }

    private record RemoteMkdirRequest(string Host, string User, string KeyPath, string Parent, string? Name);

    private static string? ComputeRemoteParent(string remotePath)
    {
        var trimmed = remotePath.TrimEnd('/');
        if (string.IsNullOrEmpty(trimmed) || trimmed == "/") return null;
        var lastSlash = trimmed.LastIndexOf('/');
        return lastSlash <= 0 ? "/" : trimmed[..lastSlash];
    }

}
