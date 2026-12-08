using System.Text.RegularExpressions;
using ShipRight.Modules.DockerAdoption;

namespace ShipRight.Modules.Git;

public sealed record ComposeAuditPort(string Service, string? HostIp, string? Published, string Container);

/// <summary>
/// One variable a compose file expects. <paramref name="BuildOnly"/> means every use is inside a service's
/// <c>build:</c> block, so it is read while the image is built rather than when the app runs.
/// </summary>
public sealed record ComposeAuditVariable(string Name, bool LikelySecret, bool HasDefault, bool BuildOnly = false);

public sealed record ComposeAuditService(
    string Name,
    string? Image,
    string? DeclaredImage,
    ComposeBuild? Build,
    IReadOnlyList<ComposeAuditPort> Ports,
    IReadOnlyList<string> Environment,
    IReadOnlyList<string> Mounts,
    bool Privileged,
    string? NetworkMode);

/// <summary>
/// Everything the wizard can learn from a compose file without running anything: services, published ports, the
/// variables it expects, and the settings a person should see before they deploy (privileged, host network, the
/// Docker socket, floating tags, ports open to the world).
/// </summary>
public sealed record ComposeAnalysis(
    string Path,
    bool OverrideOnly,
    IReadOnlyList<ComposeAuditService> Services,
    IReadOnlyList<ComposeAuditPort> Ports,
    IReadOnlyList<ComposeAuditVariable> Variables,
    IReadOnlyList<string> Warnings)
{
    public bool Ok => Services.Count > 0;
}

/// <summary>
/// A small, forgiving reader for the parts of a compose file the setup screen reports. It never throws and never
/// holds a value it reads: variable values and secrets are not returned, only names.
/// </summary>
public static class ComposeAudit
{
    private static readonly Regex Variable = new(@"\$\{(?<name>[A-Za-z_][A-Za-z0-9_]*)(?<mod>[:?]?[-?][^}]*)?\}", RegexOptions.Compiled);
    private static readonly Regex SecretName = new(
        @"(PASSWORD|PASSWD|SECRET|TOKEN|API[_-]?KEY|ACCESS[_-]?KEY|PRIVATE[_-]?KEY|CREDENTIAL|DSN|CONNECTION[_-]?STRING|DATABASE[_-]?URL)",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private sealed record Line(int Indent, string Text);

    public static ComposeAnalysis Analyse(string path, string text, string repoName)
    {
        var lines = ReadLines(text);
        var buildVariables = new Dictionary<string, int>(StringComparer.Ordinal);
        var services = ReadServices(lines, repoName, buildVariables);
        var ports = services.SelectMany(service => service.Ports).ToList();
        var variables = ReadVariables(text, buildVariables);
        var warnings = new List<string>();

        foreach (var service in services)
        {
            if (service.Privileged)
                warnings.Add($"Service '{service.Name}' runs privileged; it can do anything on the server.");
            if (string.Equals(service.NetworkMode, "host", StringComparison.OrdinalIgnoreCase))
                warnings.Add($"Service '{service.Name}' uses the host network; it is not isolated from the server.");
            if (service.Mounts.Any(mount => mount.Contains("/var/run/docker.sock", StringComparison.Ordinal)))
                warnings.Add($"Service '{service.Name}' mounts the Docker socket; whoever can reach it can control the server.");
            if (service.DeclaredImage is { Length: > 0 } image && Floats(image))
                warnings.Add($"Service '{service.Name}' uses '{image}', which floats; pin a version so a deploy is repeatable.");
            foreach (var port in service.Ports.Where(port => port.HostIp is null && port.Published is not null))
                warnings.Add($"Service '{service.Name}' publishes port {port.Published} on every interface, not just this machine.");
        }

        if (services.Count == 0)
            warnings.Add("No usable services were found in this compose file.");

        return new ComposeAnalysis(path, IsOverride(path), services, ports, variables, warnings);
    }

    /// <summary>True when a file only overrides another compose file and cannot be deployed on its own.</summary>
    public static bool IsOverride(string path)
    {
        var name = Path.GetFileName(path);
        return name.Contains(".override.", StringComparison.OrdinalIgnoreCase)
               || name.StartsWith("override.", StringComparison.OrdinalIgnoreCase);
    }

    private static bool Floats(string image)
    {
        var withoutDigest = image.Split('@')[0];
        var lastSlash = withoutDigest.LastIndexOf('/');
        var lastColon = withoutDigest.LastIndexOf(':');
        return lastColon <= lastSlash || withoutDigest[(lastColon + 1)..].Equals("latest", StringComparison.OrdinalIgnoreCase);
    }

    private static List<Line> ReadLines(string text) =>
        text.Replace("\r\n", "\n").Split('\n')
            .Select(raw => new Line(raw.Length - raw.TrimStart(' ').Length, StripComment(raw).Trim()))
            .Where(line => line.Text.Length > 0)
            .ToList();

    private static string StripComment(string raw)
    {
        var quote = '\0';
        for (var i = 0; i < raw.Length; i++)
        {
            var c = raw[i];
            if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
            if (c is '"' or '\'') { quote = c; continue; }
            if (c == '#') return raw[..i];
        }
        return raw;
    }

    private static List<ComposeAuditService> ReadServices(
        List<Line> lines, string repoName, Dictionary<string, int> buildVariables)
    {
        var start = lines.FindIndex(line => line.Indent == 0 && line.Text.Equals("services:", StringComparison.Ordinal));
        if (start < 0 || start + 1 >= lines.Count) return [];

        var childIndent = lines[start + 1].Indent;
        if (childIndent <= 0) return [];

        var services = new List<ComposeAuditService>();
        string? name = null;
        var body = new List<Line>();
        void Flush()
        {
            if (name is not null) services.Add(ReadService(name, body, repoName, buildVariables));
            body = [];
        }

        for (var i = start + 1; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Indent == 0) break;
            if (line.Indent == childIndent && !line.Text.StartsWith('-') && line.Text.EndsWith(':'))
            {
                Flush();
                name = Unquote(line.Text[..^1]);
            }
            else if (line.Indent > childIndent)
            {
                body.Add(line);
            }
        }
        Flush();
        return services;
    }

    private static ComposeAuditService ReadService(
        string name, List<Line> body, string repoName, Dictionary<string, int> buildVariables)
    {
        string? image = null;
        ComposeBuild? build = null;
        string? networkMode = null;
        var ports = new List<ComposeAuditPort>();
        var environment = new List<string>();
        var mounts = new List<string>();
        var privileged = false;

        if (body.Count == 0) return new ComposeAuditService(name, null, null, null, ports, environment, mounts, false, null);
        var fieldIndent = body[0].Indent;

        for (var i = 0; i < body.Count; i++)
        {
            var line = body[i];
            if (line.Indent != fieldIndent) continue;
            var (key, value) = Split(line.Text);
            var block = Block(body, i);

            switch (key)
            {
                case "image":
                    image = Unquote(value);
                    break;
                case "build":
                    build = ParseBuild(value, block);
                    CountVariables(value, block, buildVariables);
                    break;
                case "privileged":
                    privileged = string.Equals(Unquote(value), "true", StringComparison.OrdinalIgnoreCase);
                    break;
                case "network_mode":
                    networkMode = Unquote(value);
                    break;
                case "ports":
                    ports.AddRange(ReadPorts(name, value, block));
                    break;
                case "environment":
                    environment.AddRange(ReadEnvironment(value, block));
                    break;
                case "volumes":
                    mounts.AddRange(ReadMounts(value, block));
                    break;
            }
        }

        image ??= build is not null ? $"{Slug(repoName)}/{Slug(name)}" : null;
        var declared = image;
        var resolved = ResolveImage(declared, repoName, name);
        return new ComposeAuditService(name, resolved, declared, build, ports, environment, mounts, privileged, networkMode);
    }

    /// <summary>
    /// Turns a declared image into the base name ShipRight tags per release. A compose variable such as
    /// <c>${WEB_TAG:-shipright/hello:latest}</c> resolves to the fallback, exactly as the inspector does; a bare
    /// <c>${WEB_TAG}</c> falls back to <c>repo/service</c>, because the value is not known here.
    /// </summary>
    private static string? ResolveImage(string? declared, string repoName, string service)
    {
        if (string.IsNullOrWhiteSpace(declared)) return null;
        var trimmed = declared.Trim();

        if (trimmed.StartsWith("${", StringComparison.Ordinal))
        {
            var fallback = ImageFromVariable(trimmed);
            return fallback is not null
                ? DockerSetupAnalyzer.ImageName(fallback) ?? fallback
                : $"{Slug(repoName)}/{Slug(service)}";
        }

        return DockerSetupAnalyzer.ImageName(trimmed) ?? trimmed;
    }

    /// <summary>Reads the fallback inside <c>${TAG:-repo/name:latest}</c>.</summary>
    private static string? ImageFromVariable(string image)
    {
        var match = Regex.Match(image, @"^\$\{[A-Za-z_][A-Za-z0-9_]*:-(?<default>[^}]*)\}$");
        return match.Success ? match.Groups["default"].Value.Trim() : null;
    }

    private static IEnumerable<Line> Block(List<Line> body, int fieldIndex)
    {
        var indent = body[fieldIndex].Indent;
        for (var i = fieldIndex + 1; i < body.Count; i++)
        {
            if (body[i].Indent <= indent) yield break;
            yield return body[i];
        }
    }

    private static IEnumerable<ComposeAuditPort> ReadPorts(string service, string? inline, IEnumerable<Line> block)
    {
        var entries = new List<string>();
        if (!string.IsNullOrWhiteSpace(inline)) entries.AddRange(InlineList(inline));
        entries.AddRange(block.Select(line => line.Text).Where(text => text.StartsWith('-')).Select(text => Unquote(text[1..].Trim())));

        foreach (var entry in entries)
        {
            if (entry.Length == 0) continue;
            var value = entry;
            var slash = value.IndexOf('/');
            if (slash > 0) value = value[..slash];
            var parts = value.Split(':');
            var (hostIp, published, container) = parts.Length switch
            {
                1 => ((string?)null, (string?)null, parts[0]),
                2 => (null, parts[0], parts[1]),
                _ => (parts[0], parts[1], parts[2]),
            };
            if (container.Length == 0) continue;
            yield return new ComposeAuditPort(service, hostIp, published, container);
        }
    }

    private static IEnumerable<string> ReadEnvironment(string? inline, IEnumerable<Line> block)
    {
        if (!string.IsNullOrWhiteSpace(inline))
        {
            foreach (var entry in InlineList(inline))
            {
                var name = entry.Split('=')[0].Trim();
                if (name.Length > 0) yield return Unquote(name);
            }
        }

        foreach (var line in block)
        {
            var text = line.Text;
            if (text.StartsWith('-'))
            {
                var entry = Unquote(text[1..].Trim());
                var name = entry.Split('=')[0].Trim();
                if (name.Length > 0) yield return name;
            }
            else
            {
                var (key, _) = Split(text);
                if (key.Length > 0) yield return Unquote(key);
            }
        }
    }

    private static IEnumerable<string> ReadMounts(string? inline, IEnumerable<Line> block)
    {
        if (!string.IsNullOrWhiteSpace(inline))
            foreach (var entry in InlineList(inline)) yield return Unquote(entry);

        foreach (var line in block.Where(line => line.Text.StartsWith('-')))
            yield return Unquote(line.Text[1..].Trim());
    }

    private static List<ComposeAuditVariable> ReadVariables(string text, IReadOnlyDictionary<string, int> buildVariables)
    {
        var totals = new Dictionary<string, int>(StringComparer.Ordinal);
        var variables = new Dictionary<string, ComposeAuditVariable>(StringComparer.Ordinal);
        foreach (Match match in Variable.Matches(text))
        {
            var name = match.Groups["name"].Value;
            if (name.StartsWith("COMPOSE_", StringComparison.Ordinal)) continue;
            totals[name] = totals.TryGetValue(name, out var seen) ? seen + 1 : 1;
            var modifier = match.Groups["mod"].Success ? match.Groups["mod"].Value : string.Empty;
            var hasDefault = modifier.StartsWith("-", StringComparison.Ordinal) || modifier.StartsWith(":-", StringComparison.Ordinal);
            variables[name] = new ComposeAuditVariable(name, SecretName.IsMatch(name), hasDefault);
        }

        return variables.Values
            .Select(variable => variable with
            {
                BuildOnly = buildVariables.TryGetValue(variable.Name, out var builds)
                            && builds >= totals[variable.Name],
            })
            .OrderBy(variable => variable.Name, StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>Counts the variables read inside one service's build block, so a build-time name can be told apart.</summary>
    private static void CountVariables(string? inline, IEnumerable<Line> block, Dictionary<string, int> counts)
    {
        foreach (Match match in Variable.Matches(string.Join('\n', new[] { inline ?? string.Empty }.Concat(block.Select(line => line.Text)))))
        {
            var name = match.Groups["name"].Value;
            if (name.StartsWith("COMPOSE_", StringComparison.Ordinal)) continue;
            counts[name] = counts.TryGetValue(name, out var seen) ? seen + 1 : 1;
        }
    }

    private static List<string> InlineList(string value)
    {
        var trimmed = value.Trim();
        if (!trimmed.StartsWith('[')) return [Unquote(trimmed)];
        return trimmed.Trim('[', ']').Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(Unquote).ToList();
    }

    private static ComposeBuild? ParseBuild(string? inline, IEnumerable<Line> block)
    {
        string? context = null, dockerfile = null, target = null;
        var args = new Dictionary<string, string>(StringComparer.Ordinal);

        if (!string.IsNullOrWhiteSpace(inline) && !inline.TrimStart().StartsWith('#'))
        {
            context = Unquote(inline);
            return new ComposeBuild(context, null, null, args);
        }

        foreach (var line in block)
        {
            var (key, value) = Split(line.Text);
            switch (key)
            {
                case "context": context = Unquote(value); break;
                case "dockerfile": dockerfile = Unquote(value); break;
                case "target": target = Unquote(value); break;
                case "args":
                    foreach (var arg in value is not null ? InlineList(value) : [])
                    {
                        var name = arg.Split('=')[0].Trim();
                        if (name.Length > 0) args[name] = string.Empty;
                    }
                    break;
            }
        }

        return new ComposeBuild(context, dockerfile, target, args);
    }

    private static (string Key, string? Value) Split(string text)
    {
        var colon = text.IndexOf(':');
        return colon < 0 ? (Unquote(text), null) : (Unquote(text[..colon]), text[(colon + 1)..].Trim());
    }

    private static string Unquote(string value)
    {
        var trimmed = value.Trim();
        if (trimmed.Length >= 2 && ((trimmed[0] == '"' && trimmed[^1] == '"') || (trimmed[0] == '\'' && trimmed[^1] == '\'')))
            return trimmed[1..^1];
        return trimmed;
    }

    private static string Slug(string value)
    {
        var slug = Regex.Replace((value ?? string.Empty).ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        return slug.Length > 0 ? slug : "app";
    }
}
