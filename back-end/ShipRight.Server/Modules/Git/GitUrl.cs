using System.Text.RegularExpressions;

namespace ShipRight.Modules.Git;

/// <summary>
/// A clone address ShipRight understands. <paramref name="ApiBase"/> is set for providers whose REST API is not at
/// the host root (Azure DevOps), so a provider never has to guess how the address was written.
/// </summary>
public sealed record GitUrlInfo(
    string Provider, string Owner, string Name, string HttpsUrl, string SshUrl, string? ApiBase = null)
{
    public string FullName => $"{Owner}/{Name}";
}

/// <summary>
/// Parses the addresses people actually clone: https, scp-style and ssh://. It refuses an address that carries a
/// password or token, because ShipRight never keeps a secret inside an address.
/// </summary>
public static class GitUrl
{
    private static readonly Regex Https = new(
        @"^https?://(?<host>[^/:@\s]+)(?::\d+)?/(?<owner>[^/\s]+)/(?<repo>[^/\s]+?)(?:\.git)?/?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Scp = new(
        @"^(?<user>[A-Za-z0-9._-]+)@(?<host>[A-Za-z0-9.-]+):(?<owner>[^/\s]+)/(?<repo>[^/\s]+?)(?:\.git)?$",
        RegexOptions.Compiled);

    private static readonly Regex Ssh = new(
        @"^ssh://(?<user>[A-Za-z0-9._-]+)@(?<host>[A-Za-z0-9.-]+)(?::\d+)?/(?<owner>[^/\s]+)/(?<repo>[^/\s]+?)(?:\.git)?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex Credentials = new(@"^https?://[^/@\s]+@", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // https://dev.azure.com/{org}/{project}/_git/{repo}
    private static readonly Regex AzureDev = new(
        @"^https?://dev\.azure\.com/(?<org>[^/\s]+)/(?<project>[^/\s]+)/_git/(?<repo>[^/\s]+?)(?:\.git)?/?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // https://{org}.visualstudio.com/DefaultCollection/{project}/_git/{repo} (the collection part is optional)
    private static readonly Regex AzureLegacy = new(
        @"^https?://(?<org>[a-z0-9-]+)\.visualstudio\.com/(?:(?:DefaultCollection|Github)/)?(?<project>[^/\s]+)/_git/(?<repo>[^/\s]+?)(?:\.git)?/?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // git@ssh.dev.azure.com:v3/{org}/{project}/{repo}
    private static readonly Regex AzureSsh = new(
        @"^(?<user>git)@ssh\.dev\.azure\.com:v3/(?<org>[^/\s]+)/(?<project>[^/\s]+)/(?<repo>[^/\s]+?)(?:\.git)?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static GitUrlInfo? Parse(string? raw)
    {
        var value = (raw ?? string.Empty).Trim();
        if (value.Length == 0) return null;
        if (Credentials.IsMatch(value)) return null;

        var match = AzureDev.Match(value);
        if (match.Success) return BuildAzure(match, $"https://dev.azure.com/{match.Groups["org"].Value}");

        match = AzureLegacy.Match(value);
        if (match.Success)
            return BuildAzure(match, $"https://{match.Groups["org"].Value.ToLowerInvariant()}.visualstudio.com");

        match = AzureSsh.Match(value);
        if (match.Success) return BuildAzure(match, $"https://dev.azure.com/{match.Groups["org"].Value}");

        match = Https.Match(value);
        if (match.Success) return Build(match);

        match = Scp.Match(value);
        if (match.Success) return Build(match);

        match = Ssh.Match(value);
        if (match.Success) return Build(match);

        return null;
    }

    private static GitUrlInfo Build(Match match)
    {
        var host = match.Groups["host"].Value;
        var owner = match.Groups["owner"].Value;
        var repo = match.Groups["repo"].Value.TrimEnd('/');
        if (repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) repo = repo[..^4];

        var provider = host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ? "github" : "generic";
        return new GitUrlInfo(
            provider, owner, repo,
            $"https://{host}/{owner}/{repo}",
            $"git@{host}:{owner}/{repo}.git");
    }

    /// <summary>Azure DevOps needs the organisation and project around the repository, for both the API and the clone URL.</summary>
    private static GitUrlInfo BuildAzure(Match match, string origin)
    {
        var org = match.Groups["org"].Value;
        var project = match.Groups["project"].Value;
        var repo = match.Groups["repo"].Value.TrimEnd('/');
        if (repo.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) repo = repo[..^4];

        return new GitUrlInfo(
            "azure",
            org,
            repo,
            $"{origin}/{project}/_git/{repo}",
            $"git@ssh.dev.azure.com:v3/{org}/{project}/{repo}",
            ApiBase: $"{origin}/{project}");
    }
}
