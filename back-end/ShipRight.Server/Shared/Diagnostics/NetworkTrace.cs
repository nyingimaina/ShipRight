using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace ShipRight.Shared.Diagnostics;

/// <summary>One network operation, recorded so a failure on another machine can be read back exactly.</summary>
public sealed record NetworkTraceEvent(
    DateTimeOffset At,
    string Kind,
    string Operation,
    string Endpoint,
    string? Route,
    string Outcome,
    long DurationMs,
    string? Detail,
    string? Raw,
    int? ExitCode = null);

/// <summary>
/// The per-attempt network trace. It is deliberately plain data: the diagnostics file gets a readable section and the
/// same events can be rendered as JSON later without changing call sites. Secrets are removed before an event is kept.
/// </summary>
public sealed class NetworkTrace
{
    private readonly List<NetworkTraceEvent> _events = [];
    private readonly object _gate = new();

    public void Add(string kind, string operation, string endpoint, string? route, string outcome,
        long durationMs, string? detail = null, string? raw = null, int? exitCode = null)
    {
        var item = new NetworkTraceEvent(DateTimeOffset.Now, kind, operation, Clip(endpoint) ?? "", route, outcome,
            durationMs, Clip(detail), Clip(raw), exitCode);
        lock (_gate) _events.Add(item);
    }

    public void AddEnvironment()
    {
        var admin = "unknown";
        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var identity = global::System.Security.Principal.WindowsIdentity.GetCurrent();
                admin = new global::System.Security.Principal.WindowsPrincipal(identity)
                    .IsInRole(global::System.Security.Principal.WindowsBuiltInRole.Administrator) ? "yes" : "no";
            }
            catch (Exception) { admin = "unreadable"; }
        }

        Add("ENV", "start", Environment.MachineName, null, "ok", 0,
            $"os={RuntimeInformation.OSDescription}; user={Environment.UserName}; admin={admin}; " +
            $"framework={RuntimeInformation.FrameworkDescription}; cwd={Environment.CurrentDirectory}");
    }

    public IReadOnlyList<NetworkTraceEvent> Snapshot()
    {
        lock (_gate) return _events.ToArray();
    }

    public string Render()
    {
        var events = Snapshot();
        if (events.Count == 0) return "No network operations were recorded.";

        var sb = new StringBuilder();
        foreach (var e in events)
        {
            sb.Append(e.At.ToString("HH:mm:ss.fff")).Append("  ")
              .Append(e.Kind.PadRight(6)).Append(' ')
              .Append(e.Operation.PadRight(7)).Append(' ')
              .Append(e.Endpoint);
            if (!string.IsNullOrWhiteSpace(e.Route)) sb.Append("  route=").Append(e.Route);
            sb.Append("  ").Append(e.Outcome.ToUpperInvariant());
            if (e.DurationMs > 0) sb.Append(' ').Append(e.DurationMs).Append("ms");
            if (e.ExitCode is { } exit) sb.Append("  exit=").Append(exit);
            sb.AppendLine();
            if (!string.IsNullOrWhiteSpace(e.Detail)) sb.Append("  detail: ").AppendLine(e.Detail);
            if (!string.IsNullOrWhiteSpace(e.Raw))
            {
                foreach (var line in e.Raw.Split('\n'))
                    sb.Append("  raw: ").AppendLine(line.TrimEnd());
            }
        }
        return sb.ToString().TrimEnd();
    }

    private static string? Clip(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var text = value;
        text = Regex.Replace(text, @"(https?://)[^/@\s]+@", "$1***@", RegexOptions.IgnoreCase);
        text = Regex.Replace(text, @"(?i)(authorization:\s*bearer\s+)\S+", "$1***");
        text = Regex.Replace(text, @"(?i)\b(password|token|secret|api[_-]?key)\s*=\s*[^\s;]+", "$1=***");
        const int max = 4_000;
        return text.Length <= max ? text : text[..max] + "\n… (truncated)";
    }
}

/// <summary>
/// Carries the active trace through the request and into the background deploy task. AsyncLocal follows the execution
/// context, so every SSH/HTTP call made for this deploy sees the same trace without threading it through every method.
/// </summary>
public static class NetworkTraceContext
{
    private static readonly AsyncLocal<NetworkTrace?> CurrentTrace = new();

    public static NetworkTrace? Current
    {
        get => CurrentTrace.Value;
        set => CurrentTrace.Value = value;
    }
}
