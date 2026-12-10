using System.Text.RegularExpressions;
using ShipRight.Modules.JitDeploy;

namespace ShipRight.Shared.Security;

/// <summary>
/// Allow-lists for values that are written into a command run on a server. Anything outside the list is refused,
/// so a name can never become a second command or an option.
/// </summary>
public static class ShellInputGuard
{
    private static readonly Regex NameRx = new(@"^[A-Za-z0-9_][A-Za-z0-9_.-]*\z", RegexOptions.Compiled);
    private static readonly Regex UserRx = new(@"^[A-Za-z0-9_][A-Za-z0-9_.@-]*\z", RegexOptions.Compiled);
    private static readonly Regex DatabaseRx = new(@"^[A-Za-z0-9_][A-Za-z0-9_$.-]*\z", RegexOptions.Compiled);
    private static readonly Regex FileRx = new(@"^/[A-Za-z0-9_./{}-]+\z", RegexOptions.Compiled);
    private static readonly Regex FolderRx = new(@"^[A-Za-z0-9_./~][A-Za-z0-9_./~@+-]*\z", RegexOptions.Compiled);

    public static string Container(string? value) => Check(NameRx, value, "container name");
    public static string DatabaseUser(string? value) => Check(UserRx, value, "database user");
    // A '$' is legal in a database name but would be expanded by the shell unless it stands last.
    public static string Database(string? value) =>
        value is not null && value.IndexOf('$') is var i && i >= 0 && i != value.Length - 1
            ? throw Refuse(value, "database name")
            : Check(DatabaseRx, value, "database name");
    public static string RemoteFile(string? value) => Check(FileRx, value, "file on the server");

    public static void Deploy(string? folder, string? branch, IEnumerable<string> services)
    {
        Check(FolderRx, folder, "folder on the server");
        JitNames.Branch(branch ?? string.Empty);
        foreach (var service in services) JitNames.Service(service);
    }

    private static string Check(Regex rule, string? value, string what) =>
        value is not null && rule.IsMatch(value) ? value : throw Refuse(value, what);

    private static ArgumentException Refuse(string? value, string what) =>
        new($"'{new string((value ?? "").Select(c => char.IsControl(c) ? '?' : c).ToArray())}' is not a safe {what}. " +
            "Use letters, digits, '.', '_' and '-'.");
}

/// <summary>A container named in a request address must be a plain Docker name.</summary>
public static class ContainerNameGuard
{
    /// <summary>The database name in an address also names a backup folder, so it must stay a single segment.</summary>
    public static bool IsTraversal(string? value) =>
        value is not null && (value.Contains('/') || value.Contains('\\') || value.Contains("..", StringComparison.Ordinal));

    public static bool IsRefused(string? container)
    {
        if (string.IsNullOrEmpty(container)) return false;
        try { ShellInputGuard.Container(container); return false; }
        catch (ArgumentException) { return true; }
    }
}
