using System.Text.RegularExpressions;

namespace ShipRight.Modules.Ai;

/// <summary>
/// Redacts what must never leave the machine before a log is handed to a model: provider tokens, AWS keys, private
/// keys, bearer headers, connection-string passwords and key/value secrets. It is deliberately blunt; a log is not
/// worth a leaked credential.
/// </summary>
public static class LogRedactor
{
    private static readonly (Regex Pattern, string Replacement)[] Rules =
    [
        (new(@"-----BEGIN [A-Z ]*PRIVATE KEY-----[\s\S]*?-----END [A-Z ]*PRIVATE KEY-----", RegexOptions.Compiled),
            "[redacted private key]"),
        (new(@"\b(?:gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,})\b", RegexOptions.Compiled), "[redacted token]"),
        (new(@"\bAKIA[0-9A-Z]{16}\b", RegexOptions.Compiled), "[redacted access key]"),
        (new(@"(?i)\b(authorization\s*:\s*bearer)\s+\S+", RegexOptions.Compiled), "$1 [redacted]"),
        (new(@"(?i)\b(password|passwd|pwd|token|secret|api[_-]?key|access[_-]?key)\b\s*[:=]\s*""?[^\s""';]+", RegexOptions.Compiled),
            "$1=[redacted]"),
        (new(@"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b", RegexOptions.Compiled), "[redacted email]"),
    ];

    public static string Redact(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        foreach (var (pattern, replacement) in Rules) text = pattern.Replace(text, replacement);
        return text;
    }
}
