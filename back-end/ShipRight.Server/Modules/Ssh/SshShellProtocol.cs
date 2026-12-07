using System.Text.Json;

namespace ShipRight.Modules.Ssh;

/// <summary>One resize message from the browser. Everything else on the socket is raw terminal bytes.</summary>
public readonly record struct ShellControl(int Columns, int Rows);

/// <summary>
/// The small, testable part of an interactive shell: what a browser may ask the pseudo-terminal to do, how a folder
/// is quoted for the first `cd`, and which origins may open the socket. The SSH plumbing lives in SshShellRouter.
/// </summary>
public static class SshShellProtocol
{
    public const int MinColumns = 20;
    public const int MaxColumns = 500;
    public const int MinRows = 5;
    public const int MaxRows = 200;

    public static bool TryParseControl(string payload, out ShellControl control)
    {
        control = default;
        JsonElement root;
        try
        {
            using var doc = JsonDocument.Parse(payload);
            root = doc.RootElement.Clone();
        }
        catch (JsonException) { return false; }

        if (root.ValueKind != JsonValueKind.Object) return false;
        if (!root.TryGetProperty("type", out var type) || type.GetString() != "resize") return false;
        if (!root.TryGetProperty("cols", out var cols) || !cols.TryGetInt32(out var c) || c <= 0) return false;
        if (!root.TryGetProperty("rows", out var rows) || !rows.TryGetInt32(out var r) || r <= 0) return false;

        control = new ShellControl(Math.Clamp(c, MinColumns, MaxColumns), Math.Clamp(r, MinRows, MaxRows));
        return true;
    }

    /// <summary>A POSIX single-quoted path, safe for any name, including one containing a quote.</summary>
    public static string Quote(string path) => "'" + path.Replace("'", "'\\''") + "'";

    /// <summary>The first line typed into the shell so a terminal opens where the person expects it.</summary>
    public static string? ChangeDirectory(string? folder) =>
        string.IsNullOrWhiteSpace(folder) ? null : $"cd {Quote(folder.Trim())} 2>/dev/null";

    /// <summary>The browser's liveness check. It is the only text the server answers with a pong.</summary>
    public static bool IsPing(string payload)
    {
        try
        {
            using var doc = JsonDocument.Parse(payload);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                && doc.RootElement.TryGetProperty("type", out var type)
                && type.GetString() == "ping";
        }
        catch (JsonException) { return false; }
    }

    /// <summary>
    /// A browser always sends Origin on a WebSocket handshake. Refusing a foreign origin stops another site from
    /// opening a terminal with the person's cookie. A missing Origin is not a browser, and no worse than the
    /// cookie-authenticated API call it stands in for.
    /// </summary>
    public static bool SameOrigin(string? origin, string? host)
    {
        if (string.IsNullOrWhiteSpace(origin)) return true;
        if (string.IsNullOrWhiteSpace(host)) return false;
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri)) return false;
        return string.Equals(uri.Authority, host, StringComparison.OrdinalIgnoreCase);
    }
}
