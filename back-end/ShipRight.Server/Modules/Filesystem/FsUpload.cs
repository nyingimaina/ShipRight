namespace ShipRight.Modules.Filesystem;

/// <summary>
/// Writes an uploaded file into the folder the person is looking at.
///
/// The browser sends only a name, but a name is still untrusted: it is reduced to its last segment so an upload can
/// never climb out of the chosen folder, and a folder that does not exist is refused rather than created implicitly.
/// </summary>
public static class FsUpload
{
    public const long MaxBytes = 64L * 1024 * 1024;

    public sealed record Result(string? Path, string? Error, int Status);

    /// <summary>As <see cref="Save"/>, but refuses a folder given relative to wherever ShipRight happens to run.</summary>
    public static Result SaveToFullPath(string? directory, string? fileName, Stream content, long length) =>
        !string.IsNullOrWhiteSpace(directory) && !Path.IsPathRooted(directory)
            ? new(null, "Give the full path of the folder to upload into.", 400)
            : Save(directory, fileName, content, length);

    public static Result Save(string? directory, string? fileName, Stream content, long length)
    {
        if (string.IsNullOrWhiteSpace(directory))
            return new(null, "Choose the folder to upload into.", 400);
        if (directory.Contains("..", StringComparison.Ordinal) || directory.Contains('\0') || directory.Length > 4096)
            return new(null, "Invalid path.", 400);
        if (!Directory.Exists(directory))
            return new(null, $"Folder not found: {directory}", 404);

        // A browser may send a full path; only the last segment may be used.
        var name = (fileName ?? string.Empty).Split('/', '\\').LastOrDefault()?.Trim() ?? string.Empty;
        if (name.Length == 0 || name is "." or "..")
            return new(null, "Choose a file to upload.", 400);
        if (length > MaxBytes)
            return new(null, $"That file is larger than {MaxBytes / (1024 * 1024)} MB.", 413);

        var target = Path.Combine(directory, name);
        try
        {
            using var file = File.Create(target);
            content.CopyTo(file);
            return new(target, null, 200);
        }
        catch (UnauthorizedAccessException)
        {
            return new(null, $"Access denied: {directory}", 403);
        }
        catch (IOException ex)
        {
            return new(null, $"Could not write the file: {ex.Message}", 400);
        }
    }
}
