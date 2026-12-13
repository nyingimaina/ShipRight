using System.Text.Json;
using System.Text.RegularExpressions;
using ShipRight.Shared.SshRunner;

namespace ShipRight.Modules.JitDeploy;

/// <summary>A running container on the server that this project's releases do not own.</summary>
public sealed record LegacyContainer(string Name, string Image, string State, IReadOnlyList<int> PublishedPorts);

/// <summary>
/// Finds and controls the containers that were running before this project's releases. They are never touched by a
/// deploy unless the person names them; they are stopped only after every image is built and just before the new
/// release starts, and every stop is recorded so it can be undone with one action.
/// </summary>
public static class JitLegacy
{
    private static readonly Regex SafeName = new("^[A-Za-z0-9][A-Za-z0-9_.-]*$", RegexOptions.Compiled);
    private static readonly Regex PublishedPort = new(@"(?<![0-9])(?<port>[0-9]{1,5})->", RegexOptions.Compiled);
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    private sealed record Row(string Names, string Image, string State, string Labels, string Ports);

    /// <summary>Every running container on the server except this project's own release containers.</summary>
    public static async Task<IReadOnlyList<LegacyContainer>> ListAsync(
        ISshRunner ssh, JitTarget target, string composeProject, CancellationToken ct)
    {
        var lines = new List<string>();
        var exit = await ssh.RunAsync(target.Host, target.Username, target.SshKeyPath,
            "docker ps -a --format '{{json .}}'",
            line => { lock (lines) lines.Add(line); return Task.CompletedTask; },
            _ => Task.CompletedTask, ct);
        if (exit != 0) return [];

        var found = new List<LegacyContainer>();
        foreach (var line in lines)
        {
            Row? row;
            try { row = JsonSerializer.Deserialize<Row>(line, JsonOptions); }
            catch (JsonException) { continue; }
            if (row is null) continue;
            if (!row.State.Equals("running", StringComparison.OrdinalIgnoreCase)
                && !row.State.Equals("restarting", StringComparison.OrdinalIgnoreCase)) continue;
            if (ProjectOf(row.Labels).Equals(composeProject, StringComparison.Ordinal)) continue;

            var ports = PublishedPort.Matches(row.Ports ?? string.Empty)
                .Select(match => int.Parse(match.Groups["port"].Value))
                .Distinct().OrderBy(port => port).ToList();
            found.Add(new LegacyContainer(row.Names, row.Image, row.State, ports));
        }

        return found.OrderBy(container => container.Name, StringComparer.Ordinal).ToList();
    }

    public static Task<(bool Ok, string? Error)> StopAsync(
        ISshRunner ssh, JitTarget target, IReadOnlyList<string> names, CancellationToken ct) =>
        ActAsync(ssh, target, "stop", names, ct);

    public static Task<(bool Ok, string? Error)> StartAsync(
        ISshRunner ssh, JitTarget target, IReadOnlyList<string> names, CancellationToken ct) =>
        ActAsync(ssh, target, "start", names, ct);

    private static async Task<(bool Ok, string? Error)> ActAsync(
        ISshRunner ssh, JitTarget target, string verb, IReadOnlyList<string> names, CancellationToken ct)
    {
        var safe = names.Where(name => SafeName.IsMatch(name))
            .Distinct(StringComparer.Ordinal).ToList();
        if (safe.Count == 0) return (true, null);

        var command = $"docker {verb} " + string.Join(' ', safe.Select(name => $"'{name}'"));
        var output = new List<string>();
        var exit = await ssh.RunAsync(target.Host, target.Username, target.SshKeyPath, command,
            line => { lock (output) output.Add(line); return Task.CompletedTask; },
            line => { lock (output) output.Add(line); return Task.CompletedTask; }, ct);
        if (exit == 0) return (true, null);

        var detail = string.Join(" | ", output.Select(line => line.Trim())
            .Where(line => line.Length > 0).TakeLast(2));
        return (false, detail.Length > 0 ? detail : $"docker {verb} exited {exit}");
    }

    private static string ProjectOf(string? labels) =>
        (labels ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2))
            .Where(pair => pair.Length == 2 && pair[0] == "com.docker.compose.project")
            .Select(pair => pair[1])
            .FirstOrDefault() ?? string.Empty;
}
