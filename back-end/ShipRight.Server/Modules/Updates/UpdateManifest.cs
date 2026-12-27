using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace ShipRight.Modules.Updates;

/// <summary>The signed update manifest (latest.json) published with each GitHub release.</summary>
public sealed record UpdateInfo(string Version, string Notes, string Url, string Sha256, long Size);

/// <summary>
/// Trust for the update feed: the manifest is signed with the maintainer's ECDSA P-256 key and the public key below
/// is the only anchor built into the app. A manifest that does not verify is refused, whatever it says; the installer
/// URL must point into this project's releases over HTTPS, and the installer's size and SHA-256 must match.
/// </summary>
public static class UpdateManifest
{
    public const string FeedBase = "https://github.com/nyingimaina/ShipRight/releases/latest/download";
    public const string ReleasesDownloadPrefix = "https://github.com/nyingimaina/ShipRight/releases/download/";

    /// <summary>ECDSA P-256 public key (SubjectPublicKeyInfo DER, base64). The private key stays off the repository.</summary>
    public const string PublicKeySpkiB64 = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAE/ZpLoQH4yK3kui5RIONQ+mBec/hQpJurxENlqF7B6pIWpYioBoZg+OTl7e7w2X7Fq9GVLeNd5eNTUB3rMztEpA==";

    public const long MaxInstallerBytes = 300L * 1024 * 1024;
    public const int MaxManifestBytes = 64 * 1024;
    public const int MaxNotesChars = 8000;

    private static readonly Regex Sha256Shape = new("^[a-f0-9]{64}$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string CurrentVersion()
    {
        var raw = typeof(UpdateManifest).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrWhiteSpace(raw)) return "0.0.0";
        var plus = raw.IndexOf('+');
        return (plus >= 0 ? raw[..plus] : raw).Trim();
    }

    /// <summary>(major, minor, patch, isPrerelease), or null when the text is not a version.</summary>
    public static (int Major, int Minor, int Patch, bool Prerelease)? ParseVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var s = text.Trim().TrimStart('v', 'V');
        var dash = s.IndexOf('-');
        var core = dash >= 0 ? s[..dash] : s;
        var prerelease = dash >= 0;
        // A build metadata suffix does not change which version it is.
        var plus = core.IndexOf('+');
        if (plus >= 0) core = core[..plus];
        var parts = core.Split('.');
        if (parts.Length is < 2 or > 3) return null;
        if (!int.TryParse(parts[0], out var major) || !int.TryParse(parts[1], out var minor)) return null;
        var patch = 0;
        if (parts.Length == 3 && !int.TryParse(parts[2], out patch)) return null;
        return (major, minor, patch, prerelease);
    }

    /// <summary>True only when candidate is strictly newer than current (a pre-release is never newer than the same stable version).</summary>
    public static bool IsNewer(string current, string candidate)
    {
        if (ParseVersion(current) is not { } c || ParseVersion(candidate) is not { } n) return false;
        if ((n.Major, n.Minor, n.Patch) != (c.Major, c.Minor, c.Patch))
            return (n.Major, n.Minor, n.Patch).CompareTo((c.Major, c.Minor, c.Patch)) > 0;
        return c.Prerelease && !n.Prerelease;
    }

    public static bool VerifySignature(byte[] data, string signatureBase64, string publicKeySpkiBase64)
    {
        try
        {
            var key = Convert.FromBase64String(publicKeySpkiBase64.Trim());
            var signature = Convert.FromBase64String(signatureBase64.Trim());
            if (signature.Length != 64) return false;
            using var ecdsa = ECDsa.Create();
            ecdsa.ImportSubjectPublicKeyInfo(key, out _);
            return ecdsa.VerifyData(data, signature, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        }
        catch
        {
            return false;
        }
    }

    public static (UpdateInfo? Info, string? Error) VerifyAndParse(
        byte[] manifestBytes, byte[] signatureBytes, string feedBase, string publicKeySpkiBase64 = PublicKeySpkiB64)
    {
        if (manifestBytes.Length == 0) return (null, "No update information was found.");
        if (manifestBytes.Length > MaxManifestBytes) return (null, "The update information is unexpectedly large and was refused.");

        string signature;
        try { signature = global::System.Text.Encoding.UTF8.GetString(signatureBytes); }
        catch { return (null, "The update signature is not valid, so the update was refused."); }
        if (!VerifySignature(manifestBytes, signature, publicKeySpkiBase64))
            return (null, "The update signature is not valid, so the update was refused.");

        UpdateInfo? info;
        try
        {
            var json = manifestBytes.AsSpan();
            // Tolerate a UTF-8 BOM written by Windows tools.
            if (json.Length >= 3 && json[0] == 0xEF && json[1] == 0xBB && json[2] == 0xBF) json = json[3..];
            var dto = JsonSerializer.Deserialize<ManifestDto>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            if (dto is null) return (null, "The update information is not valid.");
            info = new UpdateInfo(dto.Version?.Trim() ?? string.Empty, dto.Notes ?? string.Empty, dto.Url?.Trim() ?? string.Empty,
                (dto.Sha256 ?? string.Empty).Trim().ToLowerInvariant(), dto.Size);
        }
        catch (JsonException)
        {
            return (null, "The update information is not valid.");
        }

        if (ParseVersion(info.Version) is null) return (null, $"The update has an invalid version \"{info.Version}\".");
        if (!Sha256Shape.IsMatch(info.Sha256)) return (null, "The update has an invalid checksum.");
        if (info.Size <= 0 || info.Size > MaxInstallerBytes) return (null, "The update has an invalid size.");
        if (info.Notes.Length > MaxNotesChars) info = info with { Notes = info.Notes[..MaxNotesChars] };
        if (!UrlAllowed(info.Url, AllowedPrefixes(feedBase)))
            return (null, "The update points outside this project's releases and was refused.");
        return (info, null);
    }

    /// <summary>Where an installer URL may point: the official releases, plus the configured feed base (tests/local mirror).</summary>
    public static IReadOnlyList<string> AllowedPrefixes(string feedBase)
    {
        var prefixes = new List<string> { ReleasesDownloadPrefix };
        var baseTrim = (feedBase ?? string.Empty).Trim().TrimEnd('/');
        if (baseTrim.Length > 0 && !string.Equals(baseTrim + "/", ReleasesDownloadPrefix, StringComparison.OrdinalIgnoreCase))
            prefixes.Add(baseTrim + "/");
        return prefixes;
    }

    public static bool UrlAllowed(string url, IReadOnlyList<string> allowedPrefixes)
    {
        if (string.IsNullOrWhiteSpace(url)) return false;
        if (url.Contains("..", StringComparison.Ordinal) || url.Contains('@') || url.Any(char.IsWhiteSpace)) return false;
        if (!url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return false;
        if (!url.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return false;
        return allowedPrefixes.Any(p => url.StartsWith(p, StringComparison.OrdinalIgnoreCase));
    }

    private sealed record ManifestDto(string? Version, string? Notes, string? Url, string? Sha256, long Size);
}
