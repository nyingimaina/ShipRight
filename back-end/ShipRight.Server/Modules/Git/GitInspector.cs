using ShipRight.Modules.Git;

using System.Text.RegularExpressions;
using ShipRight.Modules.DockerAdoption;

namespace ShipRight.Modules.Git;

public sealed record GitSuggestedService(
    string Name,
    string Image,
    string Dockerfile,
    string Context,
    string? Target = null,
    IReadOnlyDictionary<string, string>? Args = null);

public sealed record GitInspection(
    string Url,
    string Provider,
    string Owner,
    string Name,
    string DefaultBranch,
    string ReadBranch,
    bool Truncated,
    bool Private,
    long? RepoId,
    IReadOnlyList<string> Branches,
    IReadOnlyList<string> ComposeFiles,
    IReadOnlyList<string> Dockerfiles,
    IReadOnlyList<DetectedSupport> Support,
    IReadOnlyList<GitSuggestedService> Services,
    string? SuggestedComposeFile,
    IReadOnlyList<string> Notes);

public interface IGitInspector
{
    Task<GitInspection> InspectAsync(string url, string? branch, string? token, CancellationToken ct = default);

    /// <summary>Reads one compose file (no clone) and reports its services, ports, variables and warnings.</summary>
    Task<ComposeAnalysis> AnalyseComposeAsync(string url, string path, string? branch, string? token, CancellationToken ct = default);
}

/// <summary>
/// Reads a repository's shape without cloning it: the default branch, branches, compose files and Dockerfiles. It
/// never writes and never returns the token it was given. When the address is not one of the supported providers it
/// probes it first, so the person is told what is actually wrong (unreachable, private, or a provider ShipRight
/// cannot read yet) instead of "that does not look like an address".
/// </summary>
public sealed class GitInspector(IEnumerable<IGitProvider> providers, IGitProbe probe) : IGitInspector
{
    private static readonly Regex LooksLikeAddress = new(
        @"^(https?://|ssh://|[\w.-]+@[\w.-]+:)", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public async Task<GitInspection> InspectAsync(string url, string? branch, string? token, CancellationToken ct = default)
    {
        var parsed = GitUrl.Parse(url);
        if (parsed is null)
            throw new ArgumentException(await ExplainAsync(url, token, ct));

        var provider = providers.FirstOrDefault(candidate => candidate.CanHandle(parsed));
        if (provider is null)
            throw new NotSupportedException(await ExplainAsync(url, token, ct));

        var repo = await provider.GetRepoAsync(parsed, token, ct);
        var branches = await provider.GetBranchesAsync(parsed, token, ct);

        var wanted = (branch ?? string.Empty).Trim();
        if (wanted.Length > 0 && (wanted.Contains("..", StringComparison.Ordinal) || wanted.Any(char.IsWhiteSpace)))
            throw new ArgumentException("Choose a branch name with letters, digits and / . _ - only.");
        var reference = wanted.Length > 0 ? wanted : repo.DefaultBranch;

        var tree = await provider.GetTreeAsync(parsed, reference, token, ct);
        var allFiles = tree.Entries.Where(entry => entry.Type == "blob").Select(entry => entry.Path).ToList();
        var files = allFiles.Where(path => !IsIgnored(path)).ToList();

        var allCompose = allFiles.Where(IsCompose).ToList();
        var allDockerfiles = allFiles.Where(IsDockerfile).ToList();
        var compose = files.Where(IsCompose).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();
        var dockerfiles = files.Where(IsDockerfile).OrderBy(path => path, StringComparer.OrdinalIgnoreCase).ToList();

        var notes = new List<string>();
        if (tree.Truncated)
            notes.Add("The repository is too large for the provider to list in full, so a Dockerfile or compose file may be missing from this view. Try again, or use a repository with fewer files.");
        if (allDockerfiles.Count > dockerfiles.Count || allCompose.Count > compose.Count)
            notes.Add($"Files inside template, vendor or build folders ({IgnoredFolders}) were skipped.");
        if (compose.Count == 0) notes.Add("No compose file was found on this branch.");
        if (compose.Count > 1) notes.Add("More than one compose file was found; pick the one this project uses.");
        if (dockerfiles.Count > 1) notes.Add("More than one Dockerfile was found; choose the right one.");

        var suggested = PickCompose(compose);
        var services = new List<GitSuggestedService>();
        var supporting = new List<string>();

        if (suggested is not null)
        {
            try
            {
                var text = await provider.GetFileAsync(parsed, reference, suggested, token, ct);
                if (text is not null)
                {
                    foreach (var service in ComposeLite.Parse(text))
                    {
                        if (service.Build is null)
                        {
                            supporting.Add(service.Name);
                            continue;
                        }

                        services.Add(new GitSuggestedService(
                            service.Name,
                            ImageFor(service, repo.Name),
                            string.IsNullOrWhiteSpace(service.Build.Dockerfile) ? "Dockerfile" : service.Build.Dockerfile!,
                            string.IsNullOrWhiteSpace(service.Build.Context) ? "." : service.Build.Context!,
                            service.Build.Target,
                            service.Build.Args.Count > 0
                                ? new Dictionary<string, string>(service.Build.Args, StringComparer.Ordinal)
                                : null));
                    }
                }
            }
            catch (GitProviderException ex)
            {
                notes.Add($"The compose file could not be read: {ex.Message}");
            }
        }

        if (supporting.Count > 0)
            notes.Add($"Supporting services (not built): {string.Join(", ", supporting)}.");
        if (suggested is not null && services.Count == 0 && supporting.Count == 0)
            notes.Add("The compose file did not list any services.");

        var manifests = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var manifest in files.Where(SupportScanner.LooksLikeManifest).Take(8))
        {
            try
            {
                var text = await provider.GetFileAsync(parsed, reference, manifest, token, ct);
                if (text is not null) manifests[manifest] = text;
            }
            catch (GitProviderException) { /* a manifest that cannot be read is simply not evidence */ }
        }
        var support = SupportScanner.Detect(manifests);

        return new GitInspection(
            parsed.HttpsUrl,
            parsed.Provider,
            parsed.Owner,
            parsed.Name,
            repo.DefaultBranch,
            reference,
            tree.Truncated,
            repo.Private,
            repo.RepoId,
            branches.Select(branch => branch.Name).ToList(),
            compose,
            dockerfiles,
            support,
            services,
            suggested,
            notes);
    }

    public async Task<ComposeAnalysis> AnalyseComposeAsync(
        string url, string path, string? branch, string? token, CancellationToken ct = default)
    {
        var parsed = GitUrl.Parse(url);
        if (parsed is null)
            throw new ArgumentException(await ExplainAsync(url, token, ct));

        var provider = providers.FirstOrDefault(candidate => candidate.CanHandle(parsed));
        if (provider is null)
            throw new NotSupportedException(await ExplainAsync(url, token, ct));

        var clean = (path ?? string.Empty).Trim().TrimStart('/');
        if (clean.Length == 0 || clean.Contains("..", StringComparison.Ordinal))
            throw new ArgumentException("Choose a compose file inside the repository.");

        var repo = await provider.GetRepoAsync(parsed, token, ct);
        var reference = string.IsNullOrWhiteSpace(branch) ? repo.DefaultBranch : branch!;
        var text = await provider.GetFileAsync(parsed, reference, clean, token, ct)
            ?? throw new FileNotFoundException($"'{clean}' was not found in {repo.Owner}/{repo.Name}.");

        return ComposeAudit.Analyse(clean, text, repo.Name);
    }

    /// <summary>Why an address could not be read, in words that say what the person can do next.</summary>
    internal async Task<string> ExplainAsync(string url, string? token, CancellationToken ct)
    {
        var value = (url ?? string.Empty).Trim();
        if (!LooksLikeAddress.IsMatch(value))
            return "That does not look like an address you clone. Paste the address you use with git clone, for example https://github.com/owner/repo.";

        var result = await probe.ProbeAsync(value, token, ct);
        return result.Outcome switch
        {
            GitProbeOutcome.Reachable =>
                "This is a git repository, but ShipRight can only read GitHub and Azure DevOps today. Use a GitHub or Azure DevOps repository, or import a project bundle.",
            GitProbeOutcome.NeedsAuth =>
                "That repository asked for a sign-in that the token did not satisfy. It may be private, or the address may be wrong. Check the token and the address, or use a GitHub or Azure DevOps repository.",
            GitProbeOutcome.NotFound =>
                "That address answered, but no git repository was found there. Check the address you paste.",
            GitProbeOutcome.Unreachable =>
                $"ShipRight could not reach {(string.IsNullOrEmpty(result.Host) ? "that address" : result.Host)}. Check the address and the network, then try again.",
            _ =>
                "ShipRight can only read GitHub and Azure DevOps repositories. For an SSH address, use the https address instead.",
        };
    }

    private static string ImageFor(ComposeServiceInfo service, string repoName)
    {
        var image = DockerSetupAnalyzer.ImageName(service.Image)
                    ?? ImageFromVariable(service.Image);
        if (!string.IsNullOrWhiteSpace(image)) return image!.ToLowerInvariant();
        return $"{Slug(repoName)}/{Slug(service.Name)}";
    }

    /// <summary>Reads the fallback image inside <c>${TAG:-repo/name:latest}</c>.</summary>
    private static string? ImageFromVariable(string? image)
    {
        var match = Regex.Match(image ?? string.Empty, @"^\$\{[A-Za-z_][A-Za-z0-9_]*:-(?<default>[^}]*)\}$");
        return match.Success ? DockerSetupAnalyzer.ImageName(match.Groups["default"].Value) : null;
    }

    private static string Slug(string value)
    {
        var slug = Regex.Replace((value ?? string.Empty).ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-');
        return slug.Length > 0 ? slug : "app";
    }

    private static string? PickCompose(IReadOnlyList<string> files)
    {
        foreach (var name in new[] { "docker-compose.yml", "docker-compose.yaml", "compose.yaml", "compose.yml" })
        {
            var exact = files.FirstOrDefault(path => path.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (exact is not null) return exact;
        }

        return files.FirstOrDefault();
    }

    private static bool IsCompose(string path)
    {
        var name = Path.GetFileName(path);
        return name.Equals("docker-compose.yml", StringComparison.OrdinalIgnoreCase)
               || name.Equals("docker-compose.yaml", StringComparison.OrdinalIgnoreCase)
               || name.Equals("compose.yml", StringComparison.OrdinalIgnoreCase)
               || name.Equals("compose.yaml", StringComparison.OrdinalIgnoreCase)
               || (name.StartsWith("docker-compose.", StringComparison.OrdinalIgnoreCase)
                   && (name.EndsWith(".yml", StringComparison.OrdinalIgnoreCase)
                       || name.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase)));
    }

    private static bool IsDockerfile(string path)
    {
        var name = Path.GetFileName(path);
        return name.StartsWith("Dockerfile", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".Dockerfile", StringComparison.OrdinalIgnoreCase)
               || name.EndsWith(".dockerfile", StringComparison.OrdinalIgnoreCase);
    }

    private static readonly string[] IgnoredSegments =
        [".git", ".devteam", "node_modules", "vendor", ".venv", "bin", "obj", ".next", "coverage", "__pycache__"];

    private static readonly string IgnoredFolders = string.Join(", ", IgnoredSegments.Select(segment => segment + "/"));

    /// <summary>Folders that hold tooling, templates or dependencies, never the app's own deploy files.</summary>
    private static bool IsIgnored(string path) =>
        path.Split('/', StringSplitOptions.RemoveEmptyEntries)
            .Any(segment => IgnoredSegments.Contains(segment, StringComparer.OrdinalIgnoreCase));
}
