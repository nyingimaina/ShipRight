namespace ShipRight.Modules.Ai;

/// <summary>What the explainer returns. Text only: nothing here is executed or fed back into a plan.</summary>
public sealed record BuildExplanation(string Text, string? Tool);

/// <summary>The read-only helper a failed-build screen may call. It sees a redacted log and returns words.</summary>
public interface IBuildExplainer
{
    Task<BuildExplanation> ExplainAsync(string prompt, CancellationToken ct);
}

/// <summary>
/// Whether the helper is on, and how to reach the sidecar. Off by default: a deployment must opt in, because a
/// model call costs money and sends a log off the machine.
/// </summary>
public sealed record ExplainSettings(string? Enabled, string? Command)
{
    public const string EnabledSetting = "SHIPRIGHT__AI__EXPLAIN";
    public const string CommandSetting = "SHIPRIGHT__AI__HAKIRI";

    public const string OffMessage =
        "AI explanations are off. Set SHIPRIGHT__AI__EXPLAIN=on and make sure the hakiri CLI is on PATH.";

    public bool IsEnabled => (Enabled ?? string.Empty).Trim().ToLowerInvariant() is "on" or "true" or "1" or "yes";

    public string CliPath => string.IsNullOrWhiteSpace(Command) ? "hakiri" : Command.Trim();

    public static ExplainSettings FromEnvironment() => new(
        Environment.GetEnvironmentVariable(EnabledSetting),
        Environment.GetEnvironmentVariable(CommandSetting));
}

/// <summary>The exact question asked of the model, and the only context it gets.</summary>
public static class FailurePrompt
{
    public const int MaxLogChars = 12_000;

    public static string Build(string project, string status, string? failedStep, string log)
    {
        var tail = log.Length > MaxLogChars ? "…\n" + log[^MaxLogChars..] : log;
        return $"""
            A deployment of "{project}" failed. Read the log excerpt and explain it to the person who owns the app.
            Answer in three short sentences: what failed, why, and the one next step to take.
            Never tell the person to run a command without saying they must approve it first.

            Status: {status}
            Failed step: {(string.IsNullOrWhiteSpace(failedStep) ? "unknown" : failedStep)}

            Log (tail, redacted):
            {tail}
            """;
    }
}
