using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Serilog;

namespace ShipRight.Modules.Database;

/// <summary>
/// Scripts uploaded for the SQL script runner. A script comes from the person's own computer, so the runner works in
/// cloud where the host-file routes (/api/fs) are not mounted. Each upload gets an unguessable token, belongs to the
/// company that uploaded it, expires on its own and is deleted when the run finishes or the person changes file.
/// </summary>
public sealed class DbScriptStore
{
    public const long MaxBytes = 1024L * 1024 * 1024;
    public const long MaxPreviewBytes = 512L * 1024;
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(2);

    private static readonly Regex TokenShape = new("^[a-f0-9]{32}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ScopeShape = new("^(local|[a-f0-9]{32})$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly string _root;
    private readonly Func<DateTime> _now;
    private readonly long _maxBytes;
    private readonly long _maxPreviewBytes;

    public DbScriptStore(string? root = null, Func<DateTime>? now = null, long? maxBytes = null, long? maxPreviewBytes = null)
    {
        _root = root ?? Path.Combine(Path.GetTempPath(), "shipright-db-scripts");
        _now = now ?? (() => DateTime.UtcNow);
        _maxBytes = maxBytes ?? MaxBytes;
        _maxPreviewBytes = maxPreviewBytes ?? MaxPreviewBytes;
    }

    public static string Scope(Guid? companyId) => companyId?.ToString("N") ?? "local";

    public static string TooLargeMessage(long length, long limit = MaxPreviewBytes) =>
        string.Format(CultureInfo.InvariantCulture,
            "File too large to preview ({0:N0} bytes; limit is {1} KB).", length, limit / 1024);

    public sealed record Problem(string Message, int Status);
    public sealed record Saved(string Token, string FileName, long SizeBytes);
    public sealed record SaveResult(Saved? Saved, Problem? Problem);
    public sealed record PreviewResult(bool Found, bool TooLarge, string? Text, long SizeBytes);

    private sealed record Meta(string FileName, long SizeBytes, DateTime CreatedUtc);

    /// <summary>Sanitises the name the browser sent. Null means there is no usable file name.</summary>
    internal static string? CleanFileName(string? raw)
    {
        var name = (raw ?? string.Empty).Trim();
        var slash = name.LastIndexOfAny(['/', '\\']);
        if (slash >= 0) name = name[(slash + 1)..];
        name = new string(name.Where(c => !char.IsControl(c)).ToArray()).Trim();
        if (name is "" or "." or "..") return null;
        if (name.Length > 160)
        {
            var ext = Path.GetExtension(name);
            name = name[..(160 - ext.Length)] + ext;
        }
        return name;
    }

    public async Task<SaveResult> SaveAsync(string scope, string? rawFileName, Stream content, CancellationToken ct = default)
    {
        if (!ScopeShape.IsMatch(scope))
            return new(null, new Problem("Upload the script from a project or server page.", 400));

        var fileName = CleanFileName(rawFileName);
        if (fileName is null)
            return new(null, new Problem("Choose a .sql file to upload.", 400));
        if (!fileName.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
            return new(null, new Problem("Choose a .sql file (.sql). The SQL script runner runs SQL files.", 400));

        CleanupExpired();
        var token = Guid.NewGuid().ToString("N");
        var directory = Path.Combine(_root, scope, token);
        var filePath = Path.Combine(directory, "script.sql");

        try
        {
            Directory.CreateDirectory(directory);
            long total = 0;
            var tooLarge = false;
            await using (var output = File.Create(filePath))
            {
                var buffer = new byte[128 * 1024];
                int read;
                while ((read = await content.ReadAsync(buffer, ct)) > 0)
                {
                    total += read;
                    if (total > _maxBytes)
                    {
                        tooLarge = true;
                        break;
                    }
                    await output.WriteAsync(buffer.AsMemory(0, read), ct);
                }
            }

            if (tooLarge)
            {
                DeleteDirectory(directory);
                return new(null, new Problem(
                    $"That script is larger than the {Math.Max(1, _maxBytes / (1024 * 1024 * 1024))} GB limit for the SQL runner.", 413));
            }

            if (total == 0)
            {
                DeleteDirectory(directory);
                return new(null, new Problem("The script file is empty.", 400));
            }

            var meta = new Meta(fileName, total, _now());
            await File.WriteAllTextAsync(Path.Combine(directory, "meta.json"), JsonSerializer.Serialize(meta), ct);
            return new(new Saved(token, fileName, total), null);
        }
        catch (OperationCanceledException)
        {
            DeleteDirectory(directory);
            throw;
        }
        catch (Exception ex)
        {
            DeleteDirectory(directory);
            Log.Warning(ex, "Could not save an uploaded SQL script");
            return new(null, new Problem($"Could not save the script: {ex.Message}", 500));
        }
    }

    /// <summary>The server-side path of an uploaded script, or null when it is unknown, another company's or expired.</summary>
    public string? Resolve(string scope, string token)
    {
        if (!ScopeShape.IsMatch(scope) || token.Length != 32 || !TokenShape.IsMatch(token)) return null;

        var directory = Path.Combine(_root, scope, token);
        var meta = ReadMeta(directory);
        if (meta is null)
        {
            DeleteDirectory(directory);
            return null;
        }
        if (_now() - meta.CreatedUtc > Lifetime)
        {
            DeleteDirectory(directory);
            return null;
        }

        var file = Path.Combine(directory, "script.sql");
        return File.Exists(file) ? file : null;
    }

    public async Task<PreviewResult> PreviewAsync(string scope, string token, CancellationToken ct = default)
    {
        var file = Resolve(scope, token);
        if (file is null) return new(false, false, null, 0);

        var size = new FileInfo(file).Length;
        if (size > _maxPreviewBytes) return new(true, true, null, size);

        var text = await File.ReadAllTextAsync(file, ct);
        return new(true, false, text, size);
    }

    public bool Delete(string scope, string token)
    {
        if (!ScopeShape.IsMatch(scope) || token.Length != 32 || !TokenShape.IsMatch(token)) return false;
        var directory = Path.Combine(_root, scope, token);
        if (!Directory.Exists(directory)) return false;
        DeleteDirectory(directory);
        return true;
    }

    public void CleanupExpired()
    {
        try
        {
            if (!Directory.Exists(_root)) return;
            foreach (var scopeDir in Directory.EnumerateDirectories(_root))
            foreach (var directory in Directory.EnumerateDirectories(scopeDir))
            {
                var meta = ReadMeta(directory);
                var created = meta?.CreatedUtc ?? Directory.GetCreationTimeUtc(directory);
                if (_now() - created > Lifetime) DeleteDirectory(directory);
            }
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Could not clean up expired SQL scripts");
        }
    }

    private static Meta? ReadMeta(string directory)
    {
        try
        {
            var path = Path.Combine(directory, "meta.json");
            if (!File.Exists(path)) return null;
            return JsonSerializer.Deserialize<Meta>(File.ReadAllText(path));
        }
        catch
        {
            return null;
        }
    }

    private static void DeleteDirectory(string directory)
    {
        try
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
        catch (Exception ex)
        {
            Log.Debug(ex, "Could not delete an uploaded SQL script folder");
        }
    }
}
