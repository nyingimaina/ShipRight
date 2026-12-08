using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ShipRight.Modules.Git;

/// <summary>
/// Read-only Azure DevOps REST access (dev.azure.com and the older {org}.visualstudio.com addresses). A personal
/// access token is sent as the password of HTTP Basic with an empty user, which is what Azure expects; it is never
/// stored and never returned. Failures are reported in plain words, including the 203 sign-in page Azure sends when a
/// token is missing or expired.
/// </summary>
public sealed class AzureDevOpsProvider(HttpClient http) : IGitProvider
{
    public string Id => "azure";

    public bool CanHandle(GitUrlInfo url) => url.Provider == "azure";

    public async Task<GitRepoInfo> GetRepoAsync(GitUrlInfo url, string? token, CancellationToken ct)
    {
        using var doc = await GetJsonAsync($"{Base(url)}/_apis/git/repositories/{Escape(url.Name)}?api-version=7.1", token, ct);
        var root = doc.RootElement;

        var branch = root.TryGetProperty("defaultBranch", out var b) ? b.GetString() ?? string.Empty : string.Empty;
        if (branch.StartsWith("refs/heads/", StringComparison.Ordinal)) branch = branch["refs/heads/".Length..];
        if (branch.Length == 0) branch = "main";

        var web = root.TryGetProperty("webUrl", out var w) ? w.GetString() ?? url.HttpsUrl : url.HttpsUrl;
        var isPrivate = root.TryGetProperty("project", out var project)
                        && project.TryGetProperty("visibility", out var visibility)
                        && string.Equals(visibility.GetString(), "private", StringComparison.OrdinalIgnoreCase);

        // Azure identifies a repository by GUID; the shared contract carries a number, so the id stays unknown here.
        return new GitRepoInfo(Id, url.Owner, url.Name, branch, isPrivate, web, null);
    }

    public async Task<IReadOnlyList<GitBranch>> GetBranchesAsync(GitUrlInfo url, string? token, CancellationToken ct)
    {
        using var doc = await GetJsonAsync(
            $"{Base(url)}/_apis/git/repositories/{Escape(url.Name)}/refs?filter=heads/&api-version=7.1", token, ct);

        var branches = new List<GitBranch>();
        if (!doc.RootElement.TryGetProperty("value", out var values) || values.ValueKind != JsonValueKind.Array)
            return branches;

        foreach (var item in values.EnumerateArray())
        {
            var name = item.TryGetProperty("name", out var n) ? n.GetString() ?? string.Empty : string.Empty;
            if (name.StartsWith("refs/heads/", StringComparison.Ordinal)) name = name["refs/heads/".Length..];
            if (name.Length == 0) continue;

            var sha = item.TryGetProperty("objectId", out var s) ? s.GetString() ?? string.Empty : string.Empty;
            branches.Add(new GitBranch(name, sha, false));
        }

        return branches;
    }

    public async Task<GitTree> GetTreeAsync(
        GitUrlInfo url, string reference, string? token, CancellationToken ct)
    {
        var query = "recursionLevel=Full&api-version=7.1" + VersionQuery(reference);
        using var doc = await GetJsonAsync(
            $"{Base(url)}/_apis/git/repositories/{Escape(url.Name)}/items?{query}", token, ct);

        var entries = new List<GitTreeEntry>();
        if (!doc.RootElement.TryGetProperty("value", out var values) || values.ValueKind != JsonValueKind.Array)
            return new GitTree(entries);

        foreach (var item in values.EnumerateArray())
        {
            var path = item.TryGetProperty("path", out var p) ? p.GetString() ?? string.Empty : string.Empty;
            path = path.TrimStart('/');
            if (path.Length == 0) continue;

            var type = item.TryGetProperty("gitObjectType", out var t) && t.GetString() == "tree" ? "tree" : "blob";
            entries.Add(new GitTreeEntry(path, type, null));
        }

        return new GitTree(entries);
    }

    public async Task<string?> GetFileAsync(
        GitUrlInfo url, string reference, string path, string? token, CancellationToken ct)
    {
        var query = $"path={Escape(path.TrimStart('/'))}&includeContent=true&api-version=7.1" + VersionQuery(reference);
        using var doc = await GetJsonAsync(
            $"{Base(url)}/_apis/git/repositories/{Escape(url.Name)}/items?{query}", token, ct);

        return doc.RootElement.TryGetProperty("content", out var content) ? content.GetString() : null;
    }

    private static string Base(GitUrlInfo url) => url.ApiBase ?? $"https://dev.azure.com/{url.Owner}";

    /// <summary>A branch name may contain a slash, so it is escaped as one query value.</summary>
    private static string VersionQuery(string? reference) =>
        string.IsNullOrWhiteSpace(reference)
            ? string.Empty
            : $"&versionDescriptor.versionType=branch&versionDescriptor.version={Escape(reference)}";

    private static string Escape(string value) => Uri.EscapeDataString(value);

    private async Task<JsonDocument> GetJsonAsync(string address, string? token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, address);
        request.Headers.Accept.ParseAdd("application/json");
        if (!string.IsNullOrWhiteSpace(token))
        {
            // Azure DevOps personal access tokens are the password of HTTP Basic, with an empty user name.
            var basic = Convert.ToBase64String(Encoding.ASCII.GetBytes(":" + token.Trim()));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);
        }

        using var response = await http.SendAsync(request, ct);

        // Azure answers a missing or expired token with its sign-in page and 203. That is a 2xx, so it must be
        // checked before success: parsing the HTML as JSON would turn a token problem into an opaque crash.
        if (response.StatusCode == HttpStatusCode.NonAuthoritativeInformation)
            throw new GitProviderException(
                "Azure DevOps asked for sign-in. Check the access token and try again.", response.StatusCode);

        if (!response.IsSuccessStatusCode)
        {
            var message = response.StatusCode switch
            {
                HttpStatusCode.Unauthorized =>
                    "Azure DevOps refused the sign-in. Check the access token and its scopes.",
                HttpStatusCode.Forbidden =>
                    "Azure DevOps refused access. Check the token's scopes (Code: read).",
                HttpStatusCode.NotFound =>
                    "That repository was not found, or the token cannot see it.",
                HttpStatusCode.TooManyRequests =>
                    "Azure DevOps asked ShipRight to slow down. Try again in a moment.",
                _ => $"Azure DevOps answered {(int)response.StatusCode}. Try again in a moment.",
            };
            throw new GitProviderException(message, response.StatusCode);
        }

        var text = await response.Content.ReadAsStringAsync(ct);
        return JsonDocument.Parse(text);
    }
}
