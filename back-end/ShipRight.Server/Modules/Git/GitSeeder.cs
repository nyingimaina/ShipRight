using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ShipRight.Modules.Git;

public enum GitSeedMode { PullRequest, Commit }

public sealed record GitSeedRequest(
    string? Url,
    string? Path,
    string? Content,
    string? Branch = null,
    string? CommitMessage = null,
    string? Mode = null,
    string? Token = null,
    Guid? CredentialResourceId = null);

public sealed record GitSeedResult(
    string Mode, string Branch, string Commit, string Path, string? PullRequestUrl);

public interface IGitSeeder
{
    bool CanHandle(GitUrlInfo url);
    Task<GitSeedResult> SeedAsync(GitUrlInfo url, string token, string path, string content,
        string branch, GitSeedMode mode, string commitMessage, CancellationToken ct = default);
}

/// <summary>
/// Adds one file to a GitHub repository, deliberately and safely: a new branch and pull request by default, a direct
/// commit only when asked. It never overwrites an existing file, never force-updates a branch and never writes any path
/// that is not a plain compose file inside the repository.
/// </summary>
public sealed class GitHubSeeder(HttpClient http) : IGitSeeder
{
    private static readonly Regex RepoPath = new(
        @"^[A-Za-z0-9._-][A-Za-z0-9._/-]*\.(ya?ml)$", RegexOptions.Compiled);
    private static readonly Regex BranchName = new(
        @"^[A-Za-z0-9][A-Za-z0-9/_.-]*$", RegexOptions.Compiled);

    public bool CanHandle(GitUrlInfo url) => url.Provider == "github";

    public static string? PathProblem(string? path)
    {
        var value = (path ?? string.Empty).Trim();
        if (value.Length == 0) return "Choose a file name, for example docker-compose.yml.";
        if (value.StartsWith('/') || value.Contains("..", StringComparison.Ordinal))
            return "Use a path inside the repository, without a leading slash or '..'.";
        return RepoPath.IsMatch(value) ? null : "A deploy file must end in .yml or .yaml.";
    }

    public async Task<GitSeedResult> SeedAsync(
        GitUrlInfo url, string token, string path, string content, string branch,
        GitSeedMode mode, string commitMessage, CancellationToken ct = default)
    {
        if (PathProblem(path) is { } pathProblem) throw new GitProviderException(pathProblem);
        if (string.IsNullOrWhiteSpace(content)) throw new GitProviderException("There is nothing to add.");
        if (!BranchName.IsMatch(branch) || branch.Contains(".."))
            throw new GitProviderException("Choose a valid branch name.");

        var repo = await SendAsync(HttpMethod.Get, $"repos/{Escape(url.Owner)}/{Escape(url.Name)}", null, token, ct);
        var baseBranch = string.IsNullOrWhiteSpace(branch)
            ? (repo.RootElement.TryGetProperty("default_branch", out var d) ? d.GetString() ?? "main" : "main")
            : branch.Trim();

        JsonDocument head;
        try { head = await SendAsync(HttpMethod.Get, $"repos/{Escape(url.Owner)}/{Escape(url.Name)}/git/ref/heads/{EscapePath(baseBranch)}", null, token, ct); }
        catch (GitProviderException ex) when (ex.Status == HttpStatusCode.NotFound)
        {
            throw new GitProviderException($"The branch '{baseBranch}' was not found. Check it, then try again.", HttpStatusCode.NotFound);
        }

        var headSha = head.RootElement.GetProperty("object").GetProperty("sha").GetString()
            ?? throw new GitProviderException("GitHub did not return the branch's commit.");

        // A file that already exists is somebody's work. Stop before writing anything.
        var exists = await ExistsAsync(url, token, path, baseBranch, ct);
        if (exists)
            throw new GitProviderException($"'{path}' already exists on '{baseBranch}'. ShipRight will not overwrite it; choose another name.", HttpStatusCode.Conflict);

        var commit = await SendAsync(HttpMethod.Get, $"repos/{Escape(url.Owner)}/{Escape(url.Name)}/git/commits/{Escape(headSha)}", null, token, ct);
        var treeSha = commit.RootElement.GetProperty("tree").GetProperty("sha").GetString()
            ?? throw new GitProviderException("GitHub did not return the branch's tree.");

        var blob = await SendAsync(HttpMethod.Post, $"repos/{Escape(url.Owner)}/{Escape(url.Name)}/git/blobs", new
        {
            content,
            encoding = "utf-8",
        }, token, ct);
        var blobSha = blob.RootElement.GetProperty("sha").GetString()
            ?? throw new GitProviderException("GitHub did not store the file.");

        var tree = await SendAsync(HttpMethod.Post, $"repos/{Escape(url.Owner)}/{Escape(url.Name)}/git/trees", new
        {
            base_tree = treeSha,
            tree = new[] { new { path, mode = "100644", type = "blob", sha = blobSha } },
        }, token, ct);
        var newTreeSha = tree.RootElement.GetProperty("sha").GetString()
            ?? throw new GitProviderException("GitHub did not build the new tree.");

        var message = string.IsNullOrWhiteSpace(commitMessage)
            ? $"Add {path}"
            : commitMessage.Trim();
        var made = await SendAsync(HttpMethod.Post, $"repos/{Escape(url.Owner)}/{Escape(url.Name)}/git/commits", new
        {
            message,
            tree = newTreeSha,
            parents = new[] { headSha },
        }, token, ct);
        var newCommit = made.RootElement.GetProperty("sha").GetString()
            ?? throw new GitProviderException("GitHub did not create the commit.");

        if (mode == GitSeedMode.Commit)
        {
            await SendAsync(HttpMethod.Patch,
                $"repos/{Escape(url.Owner)}/{Escape(url.Name)}/git/refs/heads/{EscapePath(baseBranch)}",
                new { sha = newCommit, force = false }, token, ct);
            return new GitSeedResult("Commit", baseBranch, newCommit, path, null);
        }

        var headBranch = $"shipright/add-{Slug(Path.GetFileNameWithoutExtension(path))}-{newCommit[..Math.Min(8, newCommit.Length)]}";
        await SendAsync(HttpMethod.Post, $"repos/{Escape(url.Owner)}/{Escape(url.Name)}/git/refs", new
        {
            @ref = $"refs/heads/{headBranch}",
            sha = newCommit,
        }, token, ct);

        var pull = await SendAsync(HttpMethod.Post, $"repos/{Escape(url.Owner)}/{Escape(url.Name)}/pulls", new
        {
            title = message,
            head = headBranch,
            @base = baseBranch,
            body = "ShipRight added a deploy file so this project can be built and run. Review it, then merge when you are ready.",
        }, token, ct);

        var prUrl = pull.RootElement.TryGetProperty("html_url", out var html) ? html.GetString() : null;
        return new GitSeedResult("PullRequest", headBranch, newCommit, path, prUrl);
    }

    private async Task<bool> ExistsAsync(
        GitUrlInfo url, string token, string path, string branch, CancellationToken ct)
    {
        try
        {
            await SendAsync(HttpMethod.Get,
                $"repos/{Escape(url.Owner)}/{Escape(url.Name)}/contents/{EscapePath(path)}?ref={Escape(branch)}",
                null, token, ct);
            return true;
        }
        catch (GitProviderException ex) when (ex.Status == HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    private async Task<JsonDocument> SendAsync(
        HttpMethod method, string relative, object? body, string token, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(method, relative);
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.UserAgent.ParseAdd("ShipRight");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        if (!string.IsNullOrWhiteSpace(token))
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Trim());
        if (body is not null)
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

        using var response = await http.SendAsync(request, ct);
        var text = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw new GitProviderException(Explain(response.StatusCode, text), response.StatusCode);
        return JsonDocument.Parse(string.IsNullOrWhiteSpace(text) ? "{}" : text);
    }

    private static string Explain(HttpStatusCode status, string body)
    {
        string? message = null;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("message", out var m)) message = m.GetString();
        }
        catch (JsonException) { /* GitHub did not send JSON */ }

        var detail = string.IsNullOrWhiteSpace(message) ? "" : $" GitHub said: {message}.";
        return status switch
        {
            HttpStatusCode.Unauthorized => "GitHub refused the sign-in. Check the token and try again.",
            HttpStatusCode.Forbidden => "GitHub refused write access. The token needs Contents: write, and Pull requests: write for a pull request." + detail,
            HttpStatusCode.NotFound => "That repository, branch or file was not found." + detail,
            HttpStatusCode.Conflict => "The branch moved while ShipRight was writing. Try again, or use a pull request." + detail,
            HttpStatusCode.UnprocessableEntity => "GitHub refused the change. The branch may be protected, or the file may already exist." + detail,
            _ => $"GitHub answered {(int)status}. Try again in a moment." + detail,
        };
    }

    private static string Escape(string value) => Uri.EscapeDataString(value);
    private static string EscapePath(string value) => string.Join("/", value.Split('/').Select(Uri.EscapeDataString));
    private static string Slug(string value) =>
        Regex.Replace(value.ToLowerInvariant(), "[^a-z0-9]+", "-").Trim('-') is { Length: > 0 } slug ? slug : "compose";
}
