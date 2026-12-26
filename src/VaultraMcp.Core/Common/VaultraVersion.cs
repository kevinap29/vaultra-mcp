using System.Globalization;
using System.Reflection;

namespace VaultraMcp.Core.Common;

public readonly record struct SemVer(int Major, int Minor, int Patch, string? Prerelease = null)
    : IComparable<SemVer>
{
    public string? NormalizedPrerelease => string.IsNullOrWhiteSpace(Prerelease) ? null : Prerelease;

    public int CompareTo(SemVer other)
    {
        var majorCmp = Major.CompareTo(other.Major);
        if (majorCmp != 0) return majorCmp;

        var minorCmp = Minor.CompareTo(other.Minor);
        if (minorCmp != 0) return minorCmp;

        var patchCmp = Patch.CompareTo(other.Patch);
        if (patchCmp != 0) return patchCmp;

        var leftPre = NormalizedPrerelease;
        var rightPre = other.NormalizedPrerelease;

        if (leftPre is null && rightPre is null) return 0;
        if (leftPre is null) return 1;  // Stable > prerelease (e.g., 1.0.0 > 1.0.0-rc.1)
        if (rightPre is null) return -1;

        var leftParts = leftPre.Split('.');
        var rightParts = rightPre.Split('.');
        var minLen = Math.Min(leftParts.Length, rightParts.Length);

        for (var i = 0; i < minLen; i++)
        {
            var lp = leftParts[i];
            var rp = rightParts[i];
            if (string.Equals(lp, rp, StringComparison.Ordinal))
            {
                continue;
            }

            var leftIsNum = TryParseUnsignedNumericIdentifier(lp, out var leftNum);
            var rightIsNum = TryParseUnsignedNumericIdentifier(rp, out var rightNum);

            if (leftIsNum && rightIsNum)
            {
                return leftNum.CompareTo(rightNum);
            }

            if (leftIsNum != rightIsNum)
            {
                // SemVer 2.0.0 §11.4.3: numeric identifiers always have lower precedence than non-numeric.
                return leftIsNum ? -1 : 1;
            }

            return string.CompareOrdinal(lp, rp);
        }

        return leftParts.Length.CompareTo(rightParts.Length);
    }

    public static bool operator <(SemVer left, SemVer right) => left.CompareTo(right) < 0;
    public static bool operator <=(SemVer left, SemVer right) => left.CompareTo(right) <= 0;
    public static bool operator >(SemVer left, SemVer right) => left.CompareTo(right) > 0;
    public static bool operator >=(SemVer left, SemVer right) => left.CompareTo(right) >= 0;

    public override string ToString() =>
        NormalizedPrerelease is null
            ? $"{Major}.{Minor}.{Patch}"
            : $"{Major}.{Minor}.{Patch}-{NormalizedPrerelease}";

    private static bool TryParseUnsignedNumericIdentifier(string value, out ulong number)
    {
        if (string.IsNullOrEmpty(value))
        {
            number = 0;
            return false;
        }

        foreach (var ch in value)
        {
            if (ch is < '0' or > '9')
            {
                number = 0;
                return false;
            }
        }

        return ulong.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out number);
    }
}

/// <summary>
/// Single runtime source of truth for the Vaultra MCP SemVer version, derived from
/// <c>Directory.Build.props</c> (and overridable via <c>-p:Version=...</c> during release builds).
/// </summary>
public static class VaultraVersion
{
    public const string FallbackVersion = "1.0.2";

    public static string Current { get; } = ResolveVersion(typeof(VaultraVersion).Assembly);

    public static string NormalizeVersion(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return FallbackVersion;
        }

        var trimmed = NormalizeInformationalVersion(raw);
        if (trimmed.StartsWith('v') || trimmed.StartsWith('V'))
        {
            trimmed = trimmed[1..].Trim();
        }

        if (string.IsNullOrEmpty(trimmed) ||
            string.Equals(trimmed, "0.0.0", StringComparison.Ordinal) ||
            string.Equals(trimmed, "0.0.0.0", StringComparison.Ordinal))
        {
            return FallbackVersion;
        }

        return trimmed;
    }

    public static bool TryParseSemVer(string? raw, out SemVer parsed)
    {
        parsed = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var text = raw.Trim();
        if (text.StartsWith('v') || text.StartsWith('V'))
        {
            text = text[1..];
        }

        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var plusIdx = text.IndexOf('+');
        if (plusIdx >= 0)
        {
            var buildMeta = text[(plusIdx + 1)..];
            if (string.IsNullOrEmpty(buildMeta) || !AreValidIdentifierChars(buildMeta))
            {
                return false;
            }

            text = text[..plusIdx];
        }

        string core;
        string? prerelease = null;
        var dashIdx = text.IndexOf('-');
        if (dashIdx >= 0)
        {
            core = text[..dashIdx];
            prerelease = text[(dashIdx + 1)..];
            if (!IsValidPrerelease(prerelease))
            {
                return false;
            }
        }
        else
        {
            core = text;
        }

        var parts = core.Split('.');
        if (parts.Length != 3)
        {
            return false;
        }

        if (!TryParseCoreComponent(parts[0], out var major) ||
            !TryParseCoreComponent(parts[1], out var minor) ||
            !TryParseCoreComponent(parts[2], out var patch))
        {
            return false;
        }

        parsed = new SemVer(major, minor, patch, prerelease);
        return true;
    }

    internal static string ResolveVersion(Assembly assembly)
    {
        var infoVersion = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
            ?.InformationalVersion;

        if (!string.IsNullOrWhiteSpace(infoVersion))
        {
            var normalized = NormalizeInformationalVersion(infoVersion);
            if (!string.IsNullOrEmpty(normalized))
            {
                return normalized;
            }
        }

        var assemblyVersion = assembly.GetName().Version;
        if (assemblyVersion is not null)
        {
            var patch = Math.Max(0, assemblyVersion.Build);
            return $"{assemblyVersion.Major}.{assemblyVersion.Minor}.{patch}";
        }

        return FallbackVersion;
    }

    internal static string NormalizeInformationalVersion(string? rawVersion)
    {
        if (string.IsNullOrWhiteSpace(rawVersion))
        {
            return string.Empty;
        }

        var trimmed = rawVersion.Trim();
        var plusIdx = trimmed.IndexOf('+');
        if (plusIdx >= 0)
        {
            trimmed = trimmed[..plusIdx].Trim();
        }

        return trimmed;
    }

    private static bool TryParseCoreComponent(string segment, out int value)
    {
        value = 0;
        if (string.IsNullOrEmpty(segment))
        {
            return false;
        }

        foreach (var ch in segment)
        {
            if (ch is < '0' or > '9')
            {
                return false;
            }
        }

        return int.TryParse(segment, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    private static bool IsValidPrerelease(string prerelease)
    {
        if (string.IsNullOrEmpty(prerelease))
        {
            return false;
        }

        var segments = prerelease.Split('.');
        foreach (var seg in segments)
        {
            if (string.IsNullOrEmpty(seg) || !AreValidIdentifierChars(seg))
            {
                return false;
            }
        }

        return true;
    }

    private static bool AreValidIdentifierChars(string value)
    {
        foreach (var ch in value)
        {
            var isValid = (ch is >= '0' and <= '9') ||
                          (ch is >= 'A' and <= 'Z') ||
                          (ch is >= 'a' and <= 'z') ||
                          ch == '-' ||
                          ch == '.';
            if (!isValid)
            {
                return false;
            }
        }

        return true;
    }
}
