namespace VaultraMcp.Core.Common.Security;

/// <summary>
/// Sanitizes untrusted or user-derived strings before passing them into structured log sinks,
/// preventing CRLF log injection / log forging (CWE-117).
/// </summary>
public static class LogSanitizer
{
    public static string Sanitize(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        // Explicit CR/LF removal satisfies CodeQL cs/log-forging (CWE-117) sanitizer barriers;
        // also strip any remaining ASCII/Unicode control characters.
        var sanitized = value
            .Replace("\r", string.Empty)
            .Replace("\n", string.Empty);

        if (!sanitized.Any(char.IsControl))
        {
            return sanitized;
        }

        return new string(sanitized.Where(static c => !char.IsControl(c)).ToArray());
    }
}
