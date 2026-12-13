using System.Globalization;
using System.Text.RegularExpressions;
using ShipRight.Shared.SshRunner;

namespace ShipRight.Modules.JitDeploy;

/// <summary>A build-related process running on the project's server. Orphans are ones no tracked deploy owns.</summary>
public sealed record JitProcess(int Pid, int Pgid, string Command, int AgeSeconds, bool Orphan);

/// <summary>
/// Finds the Docker Compose / BuildKit processes that belong to one project, so a person can see a build that is
/// running (or one left behind) without opening an SSH session. Only processes whose command names the project's folder
/// or Compose project are reported, and only a process reported by the latest listing can be stopped.
/// </summary>
public static class JitProcesses
{
    private static readonly Regex Etime = new(
        @"^(?:(?<days>[0-9]+)-)?(?:(?<hours>[0-9]+):)?(?<minutes>[0-9]+):(?<seconds>[0-9]+)$",
        RegexOptions.Compiled);

    public static async Task<IReadOnlyList<JitProcess>> ListAsync(
        ISshRunner ssh, JitTarget target, string composeProject, DateTime? activeSince, CancellationToken ct)
    {
        var lines = new List<string>();
        var exit = await ssh.RunAsync(target.Host, target.Username, target.SshKeyPath,
            "ps -eo pid=,pgid=,etime=,args=",
            line => { lock (lines) lines.Add(line); return Task.CompletedTask; },
            _ => Task.CompletedTask, ct);
        if (exit != 0) return [];

        var now = DateTime.UtcNow;
        return Parse(lines, target.ProjectDir, composeProject)
            .Select(process =>
            {
                // A process that started before the active deploy is a leftover, even while a new build runs.
                var startedAt = now.AddSeconds(-process.AgeSeconds);
                var orphan = activeSince is { } since
                    ? startedAt < since.AddSeconds(-60)
                    : true;
                return process with { Orphan = orphan };
            })
            .ToList();
    }

    public static IReadOnlyList<JitProcess> Parse(
        IEnumerable<string> lines, string projectDir, string composeProject)
    {
        var found = new List<JitProcess>();
        foreach (var line in lines)
        {
            var parts = line.Trim().Split(' ', 4, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 4) continue;
            if (!int.TryParse(parts[0], out var pid) || !int.TryParse(parts[1], out var pgid)) continue;
            if (ParseAge(parts[2]) is not { } age) continue;

            var command = parts[3];
            if (!IsBuildCommand(command)) continue;
            if (!command.Contains(projectDir, StringComparison.Ordinal)
                && !command.Contains($"-p {composeProject}", StringComparison.Ordinal)) continue;

            found.Add(new JitProcess(pid, pgid, command, (int)age.TotalSeconds, false));
        }
        return found.OrderBy(process => process.Pid).ToList();
    }

    /// <summary>Stops a process group that the caller saw in a fresh listing; nothing else can be named.</summary>
    public static async Task<(bool Ok, string Message)> StopAsync(
        ISshRunner ssh, JitTarget target, string composeProject, int pid, CancellationToken ct)
    {
        var list = await ListAsync(ssh, target, composeProject, activeSince: null, ct);
        var match = list.FirstOrDefault(process => process.Pid == pid);
        if (match is null) return (false, "That process is no longer running.");

        var command = $"kill -TERM -{match.Pgid} 2>/dev/null; sleep 2; kill -KILL -{match.Pgid} 2>/dev/null; true";
        await ssh.RunAsync(target.Host, target.Username, target.SshKeyPath, command,
            _ => Task.CompletedTask, _ => Task.CompletedTask, ct);
        return (true, $"Stopped the build process {pid}.");
    }

    private static bool IsBuildCommand(string command) =>
        command.Contains("docker compose", StringComparison.Ordinal)
        || command.Contains("docker-compose", StringComparison.Ordinal)
        || command.Contains("docker-buildx bake", StringComparison.Ordinal)
        || command.Contains("buildx bake", StringComparison.Ordinal);

    private static TimeSpan? ParseAge(string value)
    {
        var match = Etime.Match(value);
        if (!match.Success) return null;
        var days = match.Groups["days"].Success ? int.Parse(match.Groups["days"].Value) : 0;
        var hours = match.Groups["hours"].Success ? int.Parse(match.Groups["hours"].Value) : 0;
        return new TimeSpan(days,
            hours, int.Parse(match.Groups["minutes"].Value, CultureInfo.InvariantCulture),
            int.Parse(match.Groups["seconds"].Value, CultureInfo.InvariantCulture));
    }
}
