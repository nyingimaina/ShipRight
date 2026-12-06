using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.RegularExpressions;

namespace ShipRight.Modules.Git;

public enum GitProbeOutcome
{
    /// <summary>A git repository answered, and the token (if any) was accepted.</summary>
    Reachable,
    /// <summary>It answered, but asked for a sign-in the token did not satisfy.</summary>
    NeedsAuth,
    /// <summary>It answered, but no git repository was found at that address.</summary>
    NotFound,
    /// <summary>No answer: wrong address, DNS, TLS or a timeout.</summary>
    Unreachable,
    /// <summary>The address is not one this probe can test (SSH, or not an address at all).</summary>
    Unsupported,
}

public sealed record GitProbeResult(GitProbeOutcome Outcome, string Host, string? Detail = null);

public interface IGitProbe
{
    Task<GitProbeResult> ProbeAsync(string url, string? token, CancellationToken ct = default);
}

/// <summary>
/// Answers "is this a git repository, and can the token see it?" for any host, without cloning and without a git
/// binary: one read-only request to git's smart-HTTP discovery endpoint. It is only used when ShipRight has no
/// provider for the address, so a supported host never pays for an extra round trip.
/// </summary>
public sealed class GitProbe(HttpClient http) : IGitProbe
{
    private static readonly Regex Address = new(
        @"^https?://[^\s]+$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public async Task<GitProbeResult> ProbeAsync(string url, string? token, CancellationToken ct = default)
    {
        var value = (url ?? string.Empty).Trim();
        var host = HostOf(value);

        if (!Address.IsMatch(value))
            return new(GitProbeOutcome.Unsupported, host);
        if (!value.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return new(GitProbeOutcome.Unsupported, host);

        var address = value.TrimEnd('/');
        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get, address + "/info/refs?service=git-upload-pack");
            request.Headers.Accept.ParseAdd("application/x-git-upload-pack-advertisement");
            if (!string.IsNullOrWhiteSpace(token))
            {
                // Any non-empty user name with the token as the password is accepted by the hosts people use.
                var basic = Convert.ToBase64String(Encoding.ASCII.GetBytes("token:" + token.Trim()));
                request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);
            }

            using var response = await http.SendAsync(
                request, HttpCompletionOption.ResponseHeadersRead, ct);

            return response.StatusCode switch
            {
                HttpStatusCode.OK => await IsGitAdvertisement(response, ct)
                    ? new(GitProbeOutcome.Reachable, host)
                    : new(GitProbeOutcome.NotFound, host),
                HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden =>
                    new(GitProbeOutcome.NeedsAuth, host),
                HttpStatusCode.NotFound or HttpStatusCode.Gone =>
                    new(GitProbeOutcome.NotFound, host),
                _ => new(GitProbeOutcome.Unreachable, host, $"answered {(int)response.StatusCode}"),
            };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // The client's own timeout, not the caller giving up.
            return new(GitProbeOutcome.Unreachable, host, "timed out");
        }
        catch (HttpRequestException ex)
        {
            return new(GitProbeOutcome.Unreachable, host, ex.Message);
        }
    }

    /// <summary>A git server answers with the upload-pack advertisement; anything else (a login page, a website) is not a repository.</summary>
    private static async Task<bool> IsGitAdvertisement(HttpResponseMessage response, CancellationToken ct)
    {
        var type = response.Content.Headers.ContentType?.MediaType ?? string.Empty;
        if (type.Contains("git-upload-pack", StringComparison.OrdinalIgnoreCase)) return true;

        // Only the first line matters. A big repository's advertisement can be many megabytes, so the response is
        // opened with ResponseHeadersRead and only this small prefix is read; the rest is never downloaded.
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        var buffer = new byte[64];
        var read = await stream.ReadAsync(buffer, ct);
        return Encoding.ASCII.GetString(buffer, 0, read).StartsWith("# service=git-upload-pack", StringComparison.Ordinal);
    }

    private static string HostOf(string value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) ? uri.Host : string.Empty;
}

/// <summary>Used where no network probe is wanted: unit tests, and any host that must not make outbound calls.</summary>
public sealed class NoGitProbe : IGitProbe
{
    public Task<GitProbeResult> ProbeAsync(string url, string? token, CancellationToken ct = default) =>
        Task.FromResult(new GitProbeResult(GitProbeOutcome.Unsupported, string.Empty));
}
