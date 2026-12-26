using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using VaultraMcp.Core.Common;
using VaultraMcp.Core.Common.Security;

namespace VaultraMcp.Server;

/// <summary>
/// Hardened GitHub Releases self-updater (<c>vaultra update</c>) with fail-closed SHA-256 verification,
/// env-var-only GitHub token precedence, host-scoped authorization with CDN header stripping,
/// and atomic multi-file runtime bundle replacement (<c>vaultra</c>, native libs, <c>wwwroot/**</c>,
/// <c>db/migrations/*.sql</c>, <c>appsettings.json</c>, and <c>.vaultra-bundle-manifest.json</c>).
/// </summary>
public static partial class SelfUpdateCommand
{
    public const string DefaultRepository = "kevinap29/vaultra";
    public const string ChecksumsAssetName = "SHA256SUMS.txt";
    public const string BundleManifestFileName = ".vaultra-bundle-manifest.json";
    public const long MaxArchiveBytes = 200L * 1024 * 1024;
    public const long MaxExtractedBytes = 500L * 1024 * 1024;
    public const int MaxArchiveEntries = 1000;
    public const long MaxChecksumsBytes = 1L * 1024 * 1024;
    public const long MaxReleaseMetadataBytes = 2L * 1024 * 1024;

    private const int MaxRedirects = 5;
    private const string GitHubApiHost = "api.github.com";
    private const string GitHubApiVersion = "2022-11-28";
    private const string MigrationsRelativePrefix = "db/migrations/";

    private const string PrivateRepo404Hint =
        "Hint: If this is a private repository, set VAULTRA_GITHUB_TOKEN (or GITHUB_TOKEN / GH_TOKEN) to a fine-grained PAT with 'Contents: Read-only' permission.";
    private const string AuthenticatedRepo404Hint =
        "Hint: Verify that your GitHub token has 'Contents: Read-only' access to this repository and that the requested release exists.";
    private const string InvalidGitHubTokenHint =
        "Hint: Verify that your GitHub token is valid, not expired, and has 'Contents: Read-only' access to this repository.";

    internal static readonly string[] GitHubTokenEnvVars =
    [
        "VAULTRA_GITHUB_TOKEN",
        "GITHUB_TOKEN",
        "GH_TOKEN"
    ];

    private static readonly JsonSerializerOptions BundleManifestJsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true
    };

    private static readonly HashSet<string> TrustedHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        GitHubApiHost,
        "github.com",
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com"
    };

    private static readonly HashSet<string> TrustedRedirectHosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "objects.githubusercontent.com",
        "release-assets.githubusercontent.com",
        "github.com"
    };

    [GeneratedRegex(@"^v?[0-9]+\.[0-9]+\.[0-9]+(?:-[0-9A-Za-z.-]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex ReleaseTagRegex();

    [GeneratedRegex(@"^\s*([0-9a-fA-F]{64})\s+[\*]?(\./)?([^\s]+)\s*$", RegexOptions.CultureInvariant)]
    private static partial Regex ChecksumLineRegex();

    [GeneratedRegex(@"\b(?:github_pat_[A-Za-z0-9_]+|gh[pousr]_[A-Za-z0-9_]+)\b", RegexOptions.CultureInvariant)]
    private static partial Regex GitHubTokenPattern();

    [GeneratedRegex(@"\?[^\s'""]+", RegexOptions.CultureInvariant)]
    private static partial Regex QueryStringPattern();

    private sealed class ParsedArgs
    {
        public bool ShowHelp { get; set; }
        public bool CheckOnly { get; set; }
        public bool Yes { get; set; }
        public string? RequestedVersion { get; set; }
    }

    internal sealed record OperationOutcome(bool Success, string? Error = null);

    internal sealed record ExtractionOutcome(
        bool Success,
        IReadOnlyList<string> BundleFiles,
        int MigrationCount = 0,
        string? Error = null);

    private sealed record BundleManifest(int SchemaVersion, IReadOnlyList<string> Files);

    private sealed class SelfUpdateSafeException(string message) : Exception(message);

    public static void CleanupStaleBackupBinary(string? exePathOverride = null)
    {
        try
        {
            var exePath = string.IsNullOrWhiteSpace(exePathOverride)
                ? Environment.ProcessPath
                : exePathOverride;
            if (string.IsNullOrWhiteSpace(exePath))
            {
                return;
            }

            var backupPath = exePath + ".old";
            if (File.Exists(backupPath))
            {
                try { File.Delete(backupPath); } catch { }
            }

            var directory = Path.GetDirectoryName(exePath);
            var fileName = Path.GetFileName(exePath);
            if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
            {
                if (!string.IsNullOrWhiteSpace(fileName))
                {
                    foreach (var staleBackup in Directory.EnumerateFiles(directory, $"{fileName}.*.old"))
                    {
                        try { File.Delete(staleBackup); } catch { }
                    }
                }

                if (!IsUnsafeTargetDirectory(directory))
                {
                    foreach (var dirPattern in new[] { ".old-*", ".staging-*" })
                    {
                        foreach (var staleDir in Directory.EnumerateDirectories(directory, dirPattern))
                        {
                            DeleteDirectoryNoFollow(staleDir);
                        }
                    }
                }

                var migrationsDir = Path.Combine(directory, "db", "migrations");
                if (Directory.Exists(migrationsDir) && !IsUnsafeTargetDirectory(migrationsDir))
                {
                    foreach (var dirPattern in new[] { ".old-*", ".staging-*" })
                    {
                        foreach (var staleDir in Directory.EnumerateDirectories(migrationsDir, dirPattern))
                        {
                            DeleteDirectoryNoFollow(staleDir);
                        }
                    }
                }
            }
        }
        catch
        {
            // Best-effort cleanup on startup; never interrupt CLI or MCP execution.
        }
    }

    public static bool IsTrustedGitHubUrl(string? rawUrl, out Uri? uri) =>
        IsTrustedUrlForHosts(rawUrl, TrustedHosts, out uri);

    public static bool IsTrustedRedirectUrl(string? rawUrl, out Uri? uri) =>
        IsTrustedUrlForHosts(rawUrl, TrustedRedirectHosts, out uri);

    private static bool IsTrustedUrlForHosts(string? rawUrl, HashSet<string> allowedHosts, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            return false;
        }

        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var parsed))
        {
            return false;
        }

        if (!string.Equals(parsed.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.IsNullOrEmpty(parsed.UserInfo) || !parsed.IsDefaultPort)
        {
            return false;
        }

        if (!allowedHosts.Contains(parsed.Host))
        {
            return false;
        }

        uri = parsed;
        return true;
    }

    public static string GetCurrentRid()
    {
        if (OperatingSystem.IsWindows())
        {
            return "win-x64";
        }

        if (OperatingSystem.IsMacOS())
        {
            return RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "osx-arm64" : "osx-x64";
        }

        return RuntimeInformation.OSArchitecture == Architecture.Arm64 ? "linux-arm64" : "linux-x64";
    }

    public static bool IsSupportedRid(string? rid)
    {
        if (string.IsNullOrWhiteSpace(rid))
        {
            return false;
        }

        return rid.Trim().ToLowerInvariant() is "win-x64" or "linux-x64" or "linux-arm64" or "osx-arm64";
    }

    public static bool TryGetAssetInfo(
        string rid,
        string releaseTag,
        out string assetName,
        out string binaryName,
        out bool isZip)
    {
        assetName = string.Empty;
        binaryName = string.Empty;
        isZip = false;

        if (string.IsNullOrWhiteSpace(rid) || string.IsNullOrWhiteSpace(releaseTag))
        {
            return false;
        }

        var trimmedTag = releaseTag.Trim();
        if (!ReleaseTagRegex().IsMatch(trimmedTag) || !VaultraVersion.TryParseSemVer(trimmedTag, out _))
        {
            return false;
        }

        var normalizedTag = trimmedTag.StartsWith('v') || trimmedTag.StartsWith('V')
            ? "v" + trimmedTag[1..]
            : "v" + trimmedTag;

        switch (rid.Trim().ToLowerInvariant())
        {
            case "win-x64":
                assetName = $"vaultra-{normalizedTag}-win-x64.zip";
                binaryName = "vaultra.exe";
                isZip = true;
                return true;
            case "linux-x64":
                assetName = $"vaultra-{normalizedTag}-linux-x64.tar.gz";
                binaryName = "vaultra";
                isZip = false;
                return true;
            case "linux-arm64":
                assetName = $"vaultra-{normalizedTag}-linux-arm64.tar.gz";
                binaryName = "vaultra";
                isZip = false;
                return true;
            case "osx-arm64":
                assetName = $"vaultra-{normalizedTag}-osx-arm64.tar.gz";
                binaryName = "vaultra";
                isZip = false;
                return true;
            default:
                return false;
        }
    }

    public static bool TryParseChecksumForAsset(string checksumsText, string assetName, out byte[] expectedHash)
    {
        expectedHash = [];
        if (string.IsNullOrWhiteSpace(checksumsText) || string.IsNullOrWhiteSpace(assetName))
        {
            return false;
        }

        using var reader = new StringReader(checksumsText);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var match = ChecksumLineRegex().Match(line);
            if (!match.Success)
            {
                continue;
            }

            var fileName = match.Groups[3].Value;
            if (!string.Equals(fileName, assetName, StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                var bytes = Convert.FromHexString(match.Groups[1].Value);
                if (bytes.Length == 32)
                {
                    expectedHash = bytes;
                    return true;
                }
            }
            catch
            {
                return false;
            }
        }

        return false;
    }

    public static bool IsUnsafeArchiveEntryName(string? entryName)
    {
        if (string.IsNullOrWhiteSpace(entryName))
        {
            return true;
        }

        if (entryName.Contains('\0') || entryName.Any(char.IsControl))
        {
            return true;
        }

        if (entryName.StartsWith('/') || entryName.StartsWith('\\') || Path.IsPathRooted(entryName))
        {
            return true;
        }

        if (entryName.Contains(':'))
        {
            return true;
        }

        var segments = entryName.Split(['/', '\\'], StringSplitOptions.None);
        foreach (var seg in segments)
        {
            if (seg == "..")
            {
                return true;
            }
        }

        return false;
    }

    public static string? ResolveGitHubToken(Func<string, string?>? envReader = null, string? overrideToken = null)
    {
        if (overrideToken is not null)
        {
            return overrideToken.Length == 0 ? null : overrideToken;
        }

        var readEnv = envReader ?? Environment.GetEnvironmentVariable;
        foreach (var envVar in GitHubTokenEnvVars)
        {
            var value = readEnv(envVar);
            if (!string.IsNullOrEmpty(value))
            {
                return value;
            }
        }

        return null;
    }

    public static bool IsValidGitHubToken(string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return false;
        }

        foreach (var ch in token)
        {
            if (char.IsControl(ch) || char.IsWhiteSpace(ch) || ch < 0x21 || ch > 0x7E)
            {
                return false;
            }
        }

        return true;
    }

    public static string SanitizeError(Exception ex, string? secret = null, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ex);

        if (ex is SelfUpdateSafeException safeEx)
        {
            return SanitizeText(safeEx.Message, secret);
        }

        if (ex is HttpRequestException httpEx)
        {
            return httpEx.StatusCode is { } statusCode
                ? $"GitHub returned HTTP {(int)statusCode}."
                : "Network request to GitHub failed.";
        }

        if (ex is OperationCanceledException)
        {
            return ct.IsCancellationRequested
                ? "Update operation was cancelled."
                : "GitHub request timed out.";
        }

        if (ex is JsonException)
        {
            return "Invalid JSON response from GitHub Releases API.";
        }

        if (ex is UnauthorizedAccessException)
        {
            return "Permission denied while updating local installation files.";
        }

        if (ex is IOException)
        {
            return "File system I/O error while updating local installation files.";
        }

        if (ex is InvalidDataException)
        {
            return "Downloaded release archive is corrupted or invalid.";
        }

        return $"Unexpected error ({ex.GetType().Name}).";
    }

    public static string SanitizeText(string? message, string? secret = null)
    {
        if (string.IsNullOrEmpty(message))
        {
            return string.Empty;
        }

        var sanitized = message;
        if (!string.IsNullOrEmpty(secret))
        {
            sanitized = sanitized.Replace(secret, "[REDACTED]", StringComparison.Ordinal);
        }

        sanitized = CryptoTokenHelper.RedactSecrets(sanitized);
        sanitized = GitHubTokenPattern().Replace(sanitized, "[REDACTED]");
        sanitized = QueryStringPattern().Replace(sanitized, string.Empty);
        return sanitized;
    }

    public static async Task<int> ExecuteAsync(
        string[] args,
        TextWriter? stdout = null,
        TextWriter? stderr = null,
        CancellationToken ct = default,
        HttpMessageHandler? httpHandler = null,
        string? currentVersionOverride = null,
        string? targetExecutablePathOverride = null,
        string? targetRidOverride = null,
        string? githubTokenOverride = null,
        Func<string, string?>? envReader = null,
        TextReader? stdin = null)
    {
        var outWriter = stdout ?? Console.Out;
        var errWriter = stderr ?? Console.Error;

        if (!TryParseArgs(args, out var parsed, out var parseError))
        {
            errWriter.WriteLine(parseError);
            WriteUsage(errWriter);
            return 1;
        }

        if (parsed.ShowHelp)
        {
            WriteUsage(outWriter);
            return 0;
        }

        var currentVersionText = VaultraVersion.NormalizeVersion(currentVersionOverride ?? VaultraVersion.Current);
        if (!VaultraVersion.TryParseSemVer(currentVersionText, out var currentSemVer))
        {
            errWriter.WriteLine($"Current Vaultra version '{currentVersionText}' is not a valid SemVer.");
            return 1;
        }

        string? normalizedRequestedTag = null;
        if (!string.IsNullOrWhiteSpace(parsed.RequestedVersion))
        {
            var rawTag = parsed.RequestedVersion.Trim();
            if (!ReleaseTagRegex().IsMatch(rawTag) || !VaultraVersion.TryParseSemVer(rawTag, out _))
            {
                errWriter.WriteLine($"Invalid --version value '{rawTag}'. Expected SemVer like v1.0.1.");
                return 1;
            }

            normalizedRequestedTag = rawTag.StartsWith('v') || rawTag.StartsWith('V')
                ? "v" + rawTag[1..]
                : "v" + rawTag;
        }

        var rid = string.IsNullOrWhiteSpace(targetRidOverride) ? GetCurrentRid() : targetRidOverride.Trim();
        if (!IsSupportedRid(rid))
        {
            errWriter.WriteLine($"Unsupported platform RID '{rid}'. Supported: win-x64, linux-x64, linux-arm64, osx-arm64.");
            return 1;
        }

        var githubToken = ResolveGitHubToken(envReader, githubTokenOverride);
        if (githubToken is not null && !IsValidGitHubToken(githubToken))
        {
            errWriter.WriteLine(
                "Invalid GitHub token: token must not contain control characters, whitespace, or non-ASCII characters.");
            return 1;
        }

        var apiUrl = normalizedRequestedTag is null
            ? $"https://{GitHubApiHost}/repos/{DefaultRepository}/releases/latest"
            : $"https://{GitHubApiHost}/repos/{DefaultRepository}/releases/tags/{normalizedRequestedTag}";

        using var ownsHandler = httpHandler is null
            ? new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(15) }
            : null;

        using var httpClient = new HttpClient(httpHandler ?? ownsHandler!, disposeHandler: false)
        {
            Timeout = TimeSpan.FromMinutes(3)
        };
        httpClient.DefaultRequestHeaders.UserAgent.Clear();
        httpClient.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("vaultra", currentSemVer.ToString()));

        // Step 1: Fetch GitHub Release JSON
        byte[] releaseBytes;
        try
        {
            if (!IsTrustedGitHubUrl(apiUrl, out var apiUri) || apiUri is null)
            {
                errWriter.WriteLine("Untrusted release API URL.");
                return 1;
            }

            releaseBytes = await DownloadBytesTrustedAsync(
                httpClient,
                apiUri,
                MaxReleaseMetadataBytes,
                ct,
                acceptMediaType: "application/vnd.github+json",
                githubToken: githubToken).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            errWriter.WriteLine($"Failed to fetch release metadata from GitHub: {SanitizeError(ex, githubToken, ct)}");
            WriteGitHubAuthHintIfApplicable(
                errWriter,
                ex.StatusCode,
                hasToken: githubToken is not null,
                includePrivateRepo404Hint: true);
            return 1;
        }
        catch (Exception ex)
        {
            errWriter.WriteLine($"Failed to fetch release metadata from GitHub: {SanitizeError(ex, githubToken, ct)}");
            return 1;
        }

        string tagName;
        string? htmlUrl;
        var parsedAssets = new List<(string Name, string? ApiUrl, string? BrowserUrl)>();

        try
        {
            using var doc = JsonDocument.Parse(releaseBytes);
            var root = doc.RootElement;

            tagName = root.TryGetProperty("tag_name", out var tagProp) && tagProp.ValueKind == JsonValueKind.String
                ? tagProp.GetString() ?? string.Empty
                : string.Empty;
            htmlUrl = root.TryGetProperty("html_url", out var htmlProp) && htmlProp.ValueKind == JsonValueKind.String
                ? htmlProp.GetString()
                : null;

            if (root.TryGetProperty("assets", out var assetsProp) && assetsProp.ValueKind == JsonValueKind.Array)
            {
                foreach (var asset in assetsProp.EnumerateArray())
                {
                    var name = asset.TryGetProperty("name", out var nProp) && nProp.ValueKind == JsonValueKind.String
                        ? nProp.GetString()
                        : null;
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    var apiAssetUrl = asset.TryGetProperty("url", out var apiUrlProp) && apiUrlProp.ValueKind == JsonValueKind.String
                        ? apiUrlProp.GetString()
                        : null;
                    var browserUrl = asset.TryGetProperty("browser_download_url", out var browserUrlProp) && browserUrlProp.ValueKind == JsonValueKind.String
                        ? browserUrlProp.GetString()
                        : null;

                    parsedAssets.Add((name, apiAssetUrl, browserUrl));
                }
            }
        }
        catch (Exception ex)
        {
            errWriter.WriteLine($"Failed to parse GitHub release metadata: {SanitizeError(ex, githubToken, ct)}");
            return 1;
        }

        // Step 2: Validate tag_name & SemVer comparison
        if (!ReleaseTagRegex().IsMatch(tagName.Trim()) || !VaultraVersion.TryParseSemVer(tagName, out var latestSemVer))
        {
            errWriter.WriteLine($"Release metadata returned invalid tag_name '{tagName}'.");
            return 1;
        }

        var cmp = latestSemVer.CompareTo(currentSemVer);
        if (parsed.CheckOnly)
        {
            outWriter.WriteLine($"Current version : v{currentSemVer}");
            outWriter.WriteLine($"Latest version  : v{latestSemVer}");
            if (!string.IsNullOrWhiteSpace(htmlUrl))
            {
                outWriter.WriteLine($"Release URL     : {htmlUrl}");
            }

            outWriter.WriteLine(cmp > 0
                ? $"Update available: v{currentSemVer} -> v{latestSemVer}. Run 'vaultra update' to install."
                : $"Vaultra is up to date (v{currentSemVer}).");
            return 0;
        }

        if (normalizedRequestedTag is null && cmp <= 0)
        {
            outWriter.WriteLine($"Vaultra is already up to date (v{currentSemVer}).");
            return 0;
        }

        if (!TryGetAssetInfo(rid, tagName, out var assetName, out var binaryName, out var isZip))
        {
            errWriter.WriteLine($"Unable to resolve release asset name for RID '{rid}' and tag '{tagName}'.");
            return 1;
        }

        string? assetApiUrl = null;
        string? assetBrowserUrl = null;
        string? checksumsApiUrl = null;
        string? checksumsBrowserUrl = null;

        foreach (var (name, apiAssetUrl, browserUrl) in parsedAssets)
        {
            if (string.Equals(name, assetName, StringComparison.Ordinal))
            {
                assetApiUrl = apiAssetUrl;
                assetBrowserUrl = browserUrl;
            }
            else if (string.Equals(name, ChecksumsAssetName, StringComparison.Ordinal))
            {
                checksumsApiUrl = apiAssetUrl;
                checksumsBrowserUrl = browserUrl;
            }
        }

        // Step 3: Select asset URLs (API URL when token set for private repos, browser URL for public) and validate allowlist (Fail-Closed)
        var hasGitHubToken = githubToken is not null;
        var assetDownloadUrl = hasGitHubToken
            ? (!string.IsNullOrWhiteSpace(assetApiUrl) ? assetApiUrl : assetBrowserUrl)
            : assetBrowserUrl;
        var checksumsDownloadUrl = hasGitHubToken
            ? (!string.IsNullOrWhiteSpace(checksumsApiUrl) ? checksumsApiUrl : checksumsBrowserUrl)
            : checksumsBrowserUrl;
        var assetAcceptMediaType = hasGitHubToken ? "application/octet-stream" : null;

        if (string.IsNullOrWhiteSpace(assetDownloadUrl))
        {
            errWriter.WriteLine($"Release '{tagName}' does not contain required asset '{assetName}'.");
            return 1;
        }

        if (string.IsNullOrWhiteSpace(checksumsDownloadUrl))
        {
            errWriter.WriteLine($"Release '{tagName}' is missing mandatory '{ChecksumsAssetName}'. Aborting update (fail-closed).");
            return 1;
        }

        if (!IsTrustedGitHubUrl(assetDownloadUrl, out var assetUri) || assetUri is null)
        {
            errWriter.WriteLine("Rejected untrusted asset download URL.");
            return 1;
        }

        if (!IsTrustedGitHubUrl(checksumsDownloadUrl, out var checksumsUri) || checksumsUri is null)
        {
            errWriter.WriteLine($"Rejected untrusted {ChecksumsAssetName} download URL.");
            return 1;
        }

        // Resolve target executable path BEFORE confirmation/downloading
        var targetExePath = ResolveTargetExecutablePath(targetExecutablePathOverride, out var targetError);
        if (targetExePath is null)
        {
            errWriter.WriteLine(targetError);
            return 1;
        }

        if (!parsed.Yes)
        {
            outWriter.Write($"Update vaultra from v{currentSemVer} to v{latestSemVer}? [y/N]: ");
            var response = await (stdin ?? Console.In).ReadLineAsync(ct).ConfigureAwait(false);
            var trimmed = response?.Trim();
            if (!string.Equals(trimmed, "y", StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(trimmed, "yes", StringComparison.OrdinalIgnoreCase))
            {
                outWriter.WriteLine("Update cancelled. Re-run with --yes to confirm non-interactive updates.");
                return 0;
            }
        }

        var tempDir = Path.Combine(Path.GetTempPath(), $"vaultra-update-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var archivePath = Path.Combine(tempDir, assetName);
            var stagedBundleDir = Path.Combine(tempDir, "bundle");

            // Step 4: Download SHA256SUMS.txt + Archive with strict size caps & redirect host allowlist
            outWriter.WriteLine($"Downloading {assetName} (v{latestSemVer})...");
            var checksumsBytes = await DownloadBytesTrustedAsync(
                httpClient,
                checksumsUri,
                MaxChecksumsBytes,
                ct,
                acceptMediaType: assetAcceptMediaType,
                githubToken: githubToken).ConfigureAwait(false);
            var checksumsText = Encoding.UTF8.GetString(checksumsBytes);

            if (!TryParseChecksumForAsset(checksumsText, assetName, out var expectedHash))
            {
                errWriter.WriteLine($"SHA-256 checksum entry for '{assetName}' was not found in {ChecksumsAssetName}. Aborting update.");
                return 1;
            }

            await DownloadToFileTrustedAsync(
                httpClient,
                assetUri,
                archivePath,
                MaxArchiveBytes,
                ct,
                acceptMediaType: assetAcceptMediaType,
                githubToken: githubToken).ConfigureAwait(false);

            // Step 5: Constant-time SHA-256 verification (Fail-Closed)
            byte[] actualHash;
            await using (var archiveStream = File.OpenRead(archivePath))
            {
                actualHash = await SHA256.HashDataAsync(archiveStream, ct).ConfigureAwait(false);
            }

            if (!CryptographicOperations.FixedTimeEquals(actualHash, expectedHash))
            {
                errWriter.WriteLine(
                    $"SHA-256 verification FAILED for '{assetName}'! Expected '{Convert.ToHexStringLower(expectedHash)}', got '{Convert.ToHexStringLower(actualHash)}'.");
                return 1;
            }

            outWriter.WriteLine($"SHA-256 verified: {Convert.ToHexStringLower(actualHash)}");

            // Step 6: Safe Extraction of full runtime bundle (binary, native libs, wwwroot/**, db/migrations/*.sql, appsettings.json)
            var extraction = isZip
                ? await ExtractReleaseAssetsFromZipAsync(archivePath, binaryName, stagedBundleDir, ct).ConfigureAwait(false)
                : await ExtractReleaseAssetsFromTarGzAsync(archivePath, binaryName, stagedBundleDir, ct).ConfigureAwait(false);

            if (!extraction.Success)
            {
                errWriter.WriteLine(extraction.Error);
                return 1;
            }

            // Step 7: Atomic Swap of full runtime bundle + .vaultra-bundle-manifest.json with full rollback on failure
            var swapResult = await AtomicSwapBundleAsync(
                stagedBundleDir,
                targetExePath,
                allowMacOsCodesign: targetExecutablePathOverride is null,
                ct).ConfigureAwait(false);

            if (!swapResult.Success)
            {
                errWriter.WriteLine(swapResult.Error);
                return 1;
            }

            outWriter.WriteLine($"Updated vaultra to v{latestSemVer} at: {targetExePath}");
            var targetDir = Path.GetDirectoryName(targetExePath) ?? string.Empty;
            outWriter.WriteLine($"Synced {extraction.BundleFiles.Count} bundle file(s) ({extraction.MigrationCount} SQL migration(s)) to: {targetDir}");

            return 0;
        }
        catch (HttpRequestException ex)
        {
            errWriter.WriteLine($"Update failed: {SanitizeError(ex, githubToken, ct)}");
            WriteGitHubAuthHintIfApplicable(
                errWriter,
                ex.StatusCode,
                hasToken: githubToken is not null,
                includePrivateRepo404Hint: false);
            return 1;
        }
        catch (Exception ex)
        {
            errWriter.WriteLine($"Update failed: {SanitizeError(ex, githubToken, ct)}");
            return 1;
        }
        finally
        {
            DeleteDirectoryNoFollow(tempDir);
        }
    }

    private static void WriteGitHubAuthHintIfApplicable(
        TextWriter errWriter,
        HttpStatusCode? statusCode,
        bool hasToken,
        bool includePrivateRepo404Hint)
    {
        if (statusCode == HttpStatusCode.NotFound)
        {
            if (hasToken)
            {
                errWriter.WriteLine(AuthenticatedRepo404Hint);
            }
            else if (includePrivateRepo404Hint)
            {
                errWriter.WriteLine(PrivateRepo404Hint);
            }

            return;
        }

        if (hasToken && statusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            errWriter.WriteLine(InvalidGitHubTokenHint);
        }
    }

    private static async Task<byte[]> DownloadBytesTrustedAsync(
        HttpClient client,
        Uri initialUri,
        long maxBytes,
        CancellationToken ct,
        string? acceptMediaType = null,
        string? githubToken = null)
    {
        using var response = await SendTrustedGetAsync(
            client,
            initialUri,
            ct,
            acceptMediaType,
            githubToken).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        using var ms = new MemoryStream();
        await CopyWithLimitAsync(stream, ms, maxBytes, ct).ConfigureAwait(false);
        return ms.ToArray();
    }

    private static async Task DownloadToFileTrustedAsync(
        HttpClient client,
        Uri initialUri,
        string destinationPath,
        long maxBytes,
        CancellationToken ct,
        string? acceptMediaType = null,
        string? githubToken = null)
    {
        using var response = await SendTrustedGetAsync(
            client,
            initialUri,
            ct,
            acceptMediaType,
            githubToken).ConfigureAwait(false);
        await using var stream = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var fs = new FileStream(destinationPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await CopyWithLimitAsync(stream, fs, maxBytes, ct).ConfigureAwait(false);
    }

    private static async Task<HttpResponseMessage> SendTrustedGetAsync(
        HttpClient client,
        Uri initialUri,
        CancellationToken ct,
        string? acceptMediaType = null,
        string? githubToken = null)
    {
        var currentUri = initialUri;
        for (var hop = 0; hop <= MaxRedirects; hop++)
        {
            Uri? validatedUri;
            if (hop == 0)
            {
                if (!IsTrustedGitHubUrl(currentUri.AbsoluteUri, out validatedUri) || validatedUri is null)
                {
                    throw new SelfUpdateSafeException("Rejected untrusted download URL.");
                }
            }
            else
            {
                if (!IsTrustedRedirectUrl(currentUri.AbsoluteUri, out validatedUri) || validatedUri is null)
                {
                    throw new SelfUpdateSafeException("Rejected redirect to untrusted host.");
                }
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, validatedUri);

            // Attach GitHub API credentials and headers ONLY on the initial request to https://api.github.com.
            // Redirect hops to GitHub CDN hosts (objects.githubusercontent.com, release-assets.githubusercontent.com, github.com)
            // NEVER receive Authorization, Accept, or X-GitHub-Api-Version headers.
            var isInitialGitHubApiHop = hop == 0 &&
                                        string.Equals(validatedUri.Host, GitHubApiHost, StringComparison.OrdinalIgnoreCase);
            if (isInitialGitHubApiHop)
            {
                request.Headers.TryAddWithoutValidation("X-GitHub-Api-Version", GitHubApiVersion);
                if (!string.IsNullOrEmpty(githubToken))
                {
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", githubToken);
                }

                if (!string.IsNullOrWhiteSpace(acceptMediaType))
                {
                    request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(acceptMediaType));
                }
            }

            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);

            if (IsRedirectStatusCode(response.StatusCode))
            {
                var location = response.Headers.Location;
                response.Dispose();

                if (location is null)
                {
                    throw new SelfUpdateSafeException("GitHub redirect response was missing a Location header.");
                }

                var nextUri = location.IsAbsoluteUri ? location : new Uri(validatedUri, location);
                if (!IsTrustedRedirectUrl(nextUri.AbsoluteUri, out var validatedNext) || validatedNext is null)
                {
                    throw new SelfUpdateSafeException("Rejected redirect to untrusted host.");
                }

                currentUri = validatedNext;
                continue;
            }

            if (!response.IsSuccessStatusCode)
            {
                var statusCode = response.StatusCode;
                response.Dispose();
                throw new HttpRequestException(
                    $"GitHub returned HTTP {(int)statusCode}.",
                    inner: null,
                    statusCode: statusCode);
            }

            return response;
        }

        throw new SelfUpdateSafeException($"Exceeded maximum redirect limit ({MaxRedirects}).");
    }

    private static bool IsRedirectStatusCode(HttpStatusCode statusCode) =>
        statusCode is HttpStatusCode.MovedPermanently
            or HttpStatusCode.Found
            or HttpStatusCode.SeeOther
            or HttpStatusCode.TemporaryRedirect
            or HttpStatusCode.PermanentRedirect;

    private static async Task CopyWithLimitAsync(Stream source, Stream destination, long maxBytes, CancellationToken ct) =>
        _ = await CopyWithLimitAndCountAsync(source, destination, maxBytes, ct).ConfigureAwait(false);

    private static async Task<long> CopyWithLimitAndCountAsync(Stream source, Stream destination, long maxBytes, CancellationToken ct)
    {
        var buffer = new byte[81920];
        long totalRead = 0;

        while (true)
        {
            var read = await source.ReadAsync(buffer.AsMemory(), ct).ConfigureAwait(false);
            if (read == 0)
            {
                break;
            }

            totalRead += read;
            if (totalRead > maxBytes)
            {
                throw new SelfUpdateSafeException($"Downloaded payload exceeded maximum allowed size of {maxBytes} bytes.");
            }

            await destination.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        }

        return totalRead;
    }

    internal static async Task<ExtractionOutcome> ExtractReleaseAssetsFromZipAsync(
        string zipPath,
        string expectedBinaryName,
        string stagedBundleDir,
        CancellationToken ct)
    {
        await using var fs = File.OpenRead(zipPath);
        using var archive = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

        if (archive.Entries.Count == 0)
        {
            return new ExtractionOutcome(false, [], 0, "Release archive is empty.");
        }

        if (archive.Entries.Count > MaxArchiveEntries)
        {
            return new ExtractionOutcome(
                false,
                [],
                0,
                $"Archive rejected: entry count ({archive.Entries.Count}) exceeds maximum allowed ({MaxArchiveEntries}).");
        }

        var seenNormalizedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var fileEntries = new List<(ZipArchiveEntry Entry, string NormalizedPath)>(archive.Entries.Count);
        var hasBinary = false;
        var migrationCount = 0;
        long declaredTotalBytes = 0;

        // Pass 1: Validate EVERY entry before writing anything (Zip-Slip, symlink, reserved names, caps, duplicates)
        foreach (var entry in archive.Entries)
        {
            if (IsUnsafeArchiveEntryName(entry.FullName))
            {
                return new ExtractionOutcome(false, [], 0, "Archive rejected by Zip-Slip guard: unsafe entry path.");
            }

            var unixMode = (entry.ExternalAttributes >> 16) & 0xF000;
            if (unixMode == 0xA000)
            {
                return new ExtractionOutcome(false, [], 0, "Archive rejected: symbolic link entries are not permitted.");
            }

            var isDirEntry = entry.FullName.EndsWith('/') || entry.FullName.EndsWith('\\');
            var normalized = NormalizeArchiveEntryName(entry.FullName).TrimEnd('/');
            if (string.IsNullOrWhiteSpace(normalized) ||
                (isDirEntry && string.Equals(normalized, ".", StringComparison.Ordinal)))
            {
                if (isDirEntry)
                {
                    continue;
                }

                return new ExtractionOutcome(false, [], 0, "Archive rejected by Zip-Slip guard: invalid empty entry.");
            }

            if (HasUnsafeNormalizedSegments(normalized) || IsReservedBundlePath(normalized))
            {
                return new ExtractionOutcome(false, [], 0, "Archive rejected: unsafe or reserved bundle entry path.");
            }

            if (isDirEntry)
            {
                if (string.Equals(normalized, expectedBinaryName, StringComparison.OrdinalIgnoreCase))
                {
                    return new ExtractionOutcome(false, [], 0, $"Archive entry for '{expectedBinaryName}' is a directory, expected binary file.");
                }

                continue;
            }

            if (!seenNormalizedPaths.Add(normalized))
            {
                return new ExtractionOutcome(false, [], 0, $"Archive contains duplicate bundle entry '{normalized}'.");
            }

            if (entry.Length < 0 || declaredTotalBytes > MaxExtractedBytes - entry.Length)
            {
                return new ExtractionOutcome(false, [], 0, $"Archive rejected: extracted size exceeds maximum allowed ({MaxExtractedBytes} bytes).");
            }

            declaredTotalBytes += entry.Length;

            if (string.Equals(normalized, expectedBinaryName, StringComparison.Ordinal))
            {
                hasBinary = true;
            }
            else if (TryGetSafeMigrationFileName(normalized, out _))
            {
                migrationCount++;
            }

            fileEntries.Add((entry, normalized));
        }

        if (!hasBinary)
        {
            return new ExtractionOutcome(false, [], 0, $"Archive did not contain required binary '{expectedBinaryName}'.");
        }

        if (migrationCount == 0)
        {
            return new ExtractionOutcome(false, [], 0, "Archive did not contain required 'db/migrations/*.sql' files.");
        }

        Directory.CreateDirectory(stagedBundleDir);
        var fullStagedRoot = Path.GetFullPath(stagedBundleDir);
        var fullStagedRootWithSep = fullStagedRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullStagedRoot
            : fullStagedRoot + Path.DirectorySeparatorChar;
        var pathCmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        long totalExtracted = 0;
        var manifestFiles = new List<string>(fileEntries.Count);

        foreach (var (entry, normalized) in fileEntries)
        {
            var relOsPath = normalized.Replace('/', Path.DirectorySeparatorChar);
            var destPath = Path.GetFullPath(Path.Combine(fullStagedRoot, relOsPath));
            if (!destPath.StartsWith(fullStagedRootWithSep, pathCmp))
            {
                return new ExtractionOutcome(false, [], 0, "Archive rejected by Zip-Slip guard: resolved path escapes staging directory.");
            }

            var parentDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrWhiteSpace(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            var remainingBudget = MaxExtractedBytes - totalExtracted;
            await using var entryStream = entry.Open();
            await using var outStream = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
            totalExtracted += await CopyWithLimitAndCountAsync(entryStream, outStream, remainingBudget, ct).ConfigureAwait(false);
            manifestFiles.Add(normalized);
        }

        manifestFiles.Sort(StringComparer.OrdinalIgnoreCase);
        await WriteBundleManifestAsync(Path.Combine(fullStagedRoot, BundleManifestFileName), manifestFiles, ct).ConfigureAwait(false);

        return new ExtractionOutcome(true, manifestFiles, migrationCount);
    }

    internal static async Task<ExtractionOutcome> ExtractReleaseAssetsFromTarGzAsync(
        string tarGzPath,
        string expectedBinaryName,
        string stagedBundleDir,
        CancellationToken ct)
    {
        await using var fs = File.OpenRead(tarGzPath);
        await using var gzip = new GZipStream(fs, CompressionMode.Decompress, leaveOpen: false);
        await using var reader = new TarReader(gzip, leaveOpen: false);

        Directory.CreateDirectory(stagedBundleDir);
        var fullStagedRoot = Path.GetFullPath(stagedBundleDir);
        var fullStagedRootWithSep = fullStagedRoot.EndsWith(Path.DirectorySeparatorChar)
            ? fullStagedRoot
            : fullStagedRoot + Path.DirectorySeparatorChar;
        var pathCmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        var entryCount = 0;
        var hasBinary = false;
        var migrationCount = 0;
        long totalExtracted = 0;
        var seenNormalizedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var manifestFiles = new List<string>();

        // Drain and inspect EVERY entry so trailing Tar-Slip / symlink / special entries are always caught before swap
        while (await reader.GetNextEntryAsync(copyData: false, ct).ConfigureAwait(false) is { } entry)
        {
            if (entry.EntryType is TarEntryType.GlobalExtendedAttributes or TarEntryType.ExtendedAttributes)
            {
                continue;
            }

            entryCount++;
            if (entryCount > MaxArchiveEntries)
            {
                return new ExtractionOutcome(
                    false,
                    [],
                    0,
                    $"Archive rejected: entry count exceeds maximum allowed ({MaxArchiveEntries}).");
            }

            if (IsUnsafeArchiveEntryName(entry.Name))
            {
                return new ExtractionOutcome(false, [], 0, "Archive rejected by Tar-Slip guard: unsafe tar entry path.");
            }

            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.Directory))
            {
                return new ExtractionOutcome(false, [], 0, "Archive rejected: symbolic link, hard link, or special entries are not permitted.");
            }

            var isDirEntry = entry.EntryType == TarEntryType.Directory;
            if (!isDirEntry && (entry.Name.EndsWith('/') || entry.Name.EndsWith('\\')))
            {
                return new ExtractionOutcome(false, [], 0, "Archive rejected by Tar-Slip guard: non-directory entry cannot end with a path separator.");
            }

            var normalized = NormalizeArchiveEntryName(entry.Name).TrimEnd('/');
            if (string.IsNullOrWhiteSpace(normalized) ||
                (isDirEntry && string.Equals(normalized, ".", StringComparison.Ordinal)))
            {
                if (isDirEntry)
                {
                    continue;
                }

                return new ExtractionOutcome(false, [], 0, "Archive rejected by Tar-Slip guard: invalid empty entry.");
            }

            if (HasUnsafeNormalizedSegments(normalized) || IsReservedBundlePath(normalized))
            {
                return new ExtractionOutcome(false, [], 0, "Archive rejected: unsafe or reserved bundle entry path.");
            }

            if (isDirEntry)
            {
                if (string.Equals(normalized, expectedBinaryName, StringComparison.OrdinalIgnoreCase))
                {
                    return new ExtractionOutcome(false, [], 0, $"Archive entry for '{expectedBinaryName}' is a directory, expected binary file.");
                }

                continue;
            }

            if (!seenNormalizedPaths.Add(normalized))
            {
                return new ExtractionOutcome(false, [], 0, $"Archive contains duplicate bundle entry '{normalized}'.");
            }

            if (entry.Length < 0 || entry.Length > MaxExtractedBytes - totalExtracted)
            {
                return new ExtractionOutcome(false, [], 0, $"Archive rejected: extracted size exceeds maximum allowed ({MaxExtractedBytes} bytes).");
            }

            var relOsPath = normalized.Replace('/', Path.DirectorySeparatorChar);
            var destPath = Path.GetFullPath(Path.Combine(fullStagedRoot, relOsPath));
            if (!destPath.StartsWith(fullStagedRootWithSep, pathCmp))
            {
                return new ExtractionOutcome(false, [], 0, "Archive rejected by Tar-Slip guard: resolved path escapes staging directory.");
            }

            var parentDir = Path.GetDirectoryName(destPath);
            if (!string.IsNullOrWhiteSpace(parentDir))
            {
                Directory.CreateDirectory(parentDir);
            }

            var remainingBudget = MaxExtractedBytes - totalExtracted;
            await using (var outStream = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                if (entry.DataStream is not null)
                {
                    totalExtracted += await CopyWithLimitAndCountAsync(entry.DataStream, outStream, remainingBudget, ct).ConfigureAwait(false);
                }
                else if (entry.Length > 0)
                {
                    return new ExtractionOutcome(false, [], 0, $"Archive entry '{normalized}' has no data stream.");
                }
            }

            if (string.Equals(normalized, expectedBinaryName, StringComparison.Ordinal))
            {
                hasBinary = true;
            }
            else if (TryGetSafeMigrationFileName(normalized, out _))
            {
                migrationCount++;
            }

            manifestFiles.Add(normalized);
        }

        if (manifestFiles.Count == 0)
        {
            return new ExtractionOutcome(false, [], 0, "Release archive is empty.");
        }

        if (!hasBinary)
        {
            return new ExtractionOutcome(false, [], 0, $"Archive did not contain required binary '{expectedBinaryName}'.");
        }

        if (migrationCount == 0)
        {
            return new ExtractionOutcome(false, [], 0, "Archive did not contain required 'db/migrations/*.sql' files.");
        }

        manifestFiles.Sort(StringComparer.OrdinalIgnoreCase);
        await WriteBundleManifestAsync(Path.Combine(fullStagedRoot, BundleManifestFileName), manifestFiles, ct).ConfigureAwait(false);

        return new ExtractionOutcome(true, manifestFiles, migrationCount);
    }

    internal static bool TryGetSafeMigrationFileName(string normalizedArchivePath, out string fileName)
    {
        fileName = string.Empty;
        if (string.IsNullOrWhiteSpace(normalizedArchivePath))
        {
            return false;
        }

        if (!normalizedArchivePath.StartsWith(MigrationsRelativePrefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var remainder = normalizedArchivePath[MigrationsRelativePrefix.Length..];
        if (string.IsNullOrWhiteSpace(remainder) ||
            remainder.Contains('/') ||
            remainder.Contains('\\') ||
            remainder.Contains("..", StringComparison.Ordinal) ||
            !remainder.EndsWith(".sql", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        fileName = remainder;
        return true;
    }

    private static string NormalizeArchiveEntryName(string entryName)
    {
        var normalized = entryName.Replace('\\', '/');
        while (normalized.StartsWith("./", StringComparison.Ordinal))
        {
            normalized = normalized[2..];
        }

        return normalized;
    }

    private static bool HasUnsafeNormalizedSegments(string normalizedPath)
    {
        var segments = normalizedPath.Split('/');
        foreach (var segment in segments)
        {
            if (string.IsNullOrEmpty(segment) || segment is "." or "..")
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsReservedBundlePath(string normalizedPath)
    {
        if (string.Equals(normalizedPath, BundleManifestFileName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var firstSegment = normalizedPath.Split('/')[0];
        return firstSegment.StartsWith(".old-", StringComparison.OrdinalIgnoreCase) ||
               firstSegment.StartsWith(".staging-", StringComparison.OrdinalIgnoreCase);
    }

    private static Task WriteBundleManifestAsync(string manifestPath, IReadOnlyList<string> files, CancellationToken ct)
    {
        var manifestJson = JsonSerializer.Serialize(new BundleManifest(1, files), BundleManifestJsonOptions);
        return File.WriteAllTextAsync(
            manifestPath,
            manifestJson,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            ct);
    }

    internal static async Task<IReadOnlyList<string>?> ReadBundleManifestFilesAsync(string manifestPath, CancellationToken ct)
    {
        if (!File.Exists(manifestPath))
        {
            return null;
        }

        try
        {
            var json = await File.ReadAllTextAsync(manifestPath, ct).ConfigureAwait(false);
            var parsed = JsonSerializer.Deserialize<BundleManifest>(json, BundleManifestJsonOptions);
            if (parsed?.Files is null)
            {
                return null;
            }

            var valid = new List<string>(parsed.Files.Count);
            foreach (var raw in parsed.Files)
            {
                if (IsUnsafeArchiveEntryName(raw))
                {
                    continue;
                }

                var normalized = NormalizeArchiveEntryName(raw).TrimEnd('/');
                if (string.IsNullOrWhiteSpace(normalized) ||
                    HasUnsafeNormalizedSegments(normalized) ||
                    IsReservedBundlePath(normalized))
                {
                    continue;
                }

                valid.Add(normalized);
            }

            return valid;
        }
        catch
        {
            return null;
        }
    }

    internal static async Task<OperationOutcome> AtomicSwapBundleAsync(
        string stagedBundleDir,
        string targetExePath,
        bool allowMacOsCodesign,
        CancellationToken ct,
        Action<string>? beforeMoveStagedFile = null)
    {
        var targetInstallDir = Path.GetDirectoryName(targetExePath);
        var binaryName = Path.GetFileName(targetExePath);
        if (string.IsNullOrWhiteSpace(targetInstallDir) ||
            string.IsNullOrWhiteSpace(binaryName) ||
            IsUnsafeTargetDirectory(targetInstallDir))
        {
            return new OperationOutcome(false, "Refusing to update bundle in an unsafe system or root directory.");
        }

        var fullTargetDir = Path.GetFullPath(targetInstallDir);
        var fullTargetDirWithSep = fullTargetDir.EndsWith(Path.DirectorySeparatorChar)
            ? fullTargetDir
            : fullTargetDir + Path.DirectorySeparatorChar;
        var fullStagedDir = Path.GetFullPath(stagedBundleDir);
        var pathCmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        var newManifestFiles = await ReadBundleManifestFilesAsync(
            Path.Combine(fullStagedDir, BundleManifestFileName),
            ct).ConfigureAwait(false);
        if (newManifestFiles is null || newManifestFiles.Count == 0)
        {
            return new OperationOutcome(false, $"Staged bundle is missing valid '{BundleManifestFileName}'.");
        }

        if (!newManifestFiles.Any(f => string.Equals(f, binaryName, StringComparison.Ordinal)))
        {
            return new OperationOutcome(false, $"Staged bundle manifest does not contain required binary '{binaryName}'.");
        }

        Directory.CreateDirectory(fullTargetDir);

        var swapId = Guid.NewGuid().ToString("N")[..12];
        var localStagingDir = Path.Combine(fullTargetDir, $".staging-{swapId}");
        var backupDir = Path.Combine(fullTargetDir, $".old-{swapId}");
        Directory.CreateDirectory(localStagingDir);
        Directory.CreateDirectory(backupDir);

        var movedToBackup = new List<string>();
        var movedToTarget = new List<string>();
        var swapped = false;

        try
        {
            // Stage all bundle files + manifest onto the SAME volume as targetInstallDir so File.Move is an atomic rename
            var stagedEntries = new List<string>(newManifestFiles.Count + 1);
            stagedEntries.AddRange(newManifestFiles);
            stagedEntries.Add(BundleManifestFileName);

            foreach (var rel in stagedEntries)
            {
                ct.ThrowIfCancellationRequested();
                var relOs = rel.Replace('/', Path.DirectorySeparatorChar);
                var src = Path.GetFullPath(Path.Combine(fullStagedDir, relOs));
                var dst = Path.GetFullPath(Path.Combine(localStagingDir, relOs));
                var dstParent = Path.GetDirectoryName(dst);
                if (!string.IsNullOrWhiteSpace(dstParent))
                {
                    Directory.CreateDirectory(dstParent);
                }

                File.Copy(src, dst, overwrite: true);
            }

            var stagedBinary = Path.GetFullPath(Path.Combine(localStagingDir, binaryName));
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(
                    stagedBinary,
                    UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                    UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                    UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            }

            if (allowMacOsCodesign && OperatingSystem.IsMacOS())
            {
                await TryAdHocCodesignMacOsAsync(stagedBinary, ct).ConfigureAwait(false);
            }

            // Determine ONLY files owned by Vaultra (previous manifest + colliding new bundle files + binary + manifest).
            // User data/config files (vaultra.json, .env, data/, models/, vault/) are NEVER added or touched.
            var ownedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                binaryName,
                BundleManifestFileName
            };

            var previousManifestFiles = await ReadBundleManifestFilesAsync(
                Path.Combine(fullTargetDir, BundleManifestFileName),
                ct).ConfigureAwait(false);
            if (previousManifestFiles is not null)
            {
                foreach (var rel in previousManifestFiles)
                {
                    ownedPaths.Add(rel);
                }
            }

            foreach (var rel in newManifestFiles)
            {
                ownedPaths.Add(rel);
            }

            // Phase 1: Move existing Vaultra-owned files into sibling .old-<swapId> backup dir
            // (On Windows, moving a running vaultra.exe into same-volume .old-<swapId> succeeds via atomic NTFS rename.)
            foreach (var rel in ownedPaths)
            {
                ct.ThrowIfCancellationRequested();
                var relOs = rel.Replace('/', Path.DirectorySeparatorChar);
                var targetFile = Path.GetFullPath(Path.Combine(fullTargetDir, relOs));
                if (!targetFile.StartsWith(fullTargetDirWithSep, pathCmp) || !File.Exists(targetFile))
                {
                    continue;
                }

                var backupFile = Path.GetFullPath(Path.Combine(backupDir, relOs));
                var backupParent = Path.GetDirectoryName(backupFile);
                if (!string.IsNullOrWhiteSpace(backupParent))
                {
                    Directory.CreateDirectory(backupParent);
                }

                File.Move(targetFile, backupFile, overwrite: true);
                movedToBackup.Add(rel);
            }

            // Phase 2: Move staged new bundle files + updated manifest into targetInstallDir
            foreach (var rel in stagedEntries)
            {
                ct.ThrowIfCancellationRequested();
                beforeMoveStagedFile?.Invoke(rel);

                var relOs = rel.Replace('/', Path.DirectorySeparatorChar);
                var stagedFile = Path.GetFullPath(Path.Combine(localStagingDir, relOs));
                var targetFile = Path.GetFullPath(Path.Combine(fullTargetDir, relOs));
                var targetParent = Path.GetDirectoryName(targetFile);
                if (!string.IsNullOrWhiteSpace(targetParent))
                {
                    Directory.CreateDirectory(targetParent);
                }

                File.Move(stagedFile, targetFile, overwrite: true);
                movedToTarget.Add(rel);
            }

            // Clean up any now-empty subdirectories left behind by pruned previous-manifest files
            CleanupEmptyParentDirectories(fullTargetDir, movedToBackup);

            swapped = true;
            return new OperationOutcome(true);
        }
        catch (Exception ex)
        {
            // Full rollback in reverse order: undo newly moved files, then restore all backed-up files & manifest
            for (var i = movedToTarget.Count - 1; i >= 0; i--)
            {
                var relOs = movedToTarget[i].Replace('/', Path.DirectorySeparatorChar);
                var targetFile = Path.GetFullPath(Path.Combine(fullTargetDir, relOs));
                var stagedFile = Path.GetFullPath(Path.Combine(localStagingDir, relOs));
                try
                {
                    if (File.Exists(targetFile))
                    {
                        var stagedParent = Path.GetDirectoryName(stagedFile);
                        if (!string.IsNullOrWhiteSpace(stagedParent))
                        {
                            Directory.CreateDirectory(stagedParent);
                        }

                        File.Move(targetFile, stagedFile, overwrite: true);
                    }
                }
                catch
                {
                    try { if (File.Exists(targetFile)) File.Delete(targetFile); } catch { }
                }
            }

            for (var i = movedToBackup.Count - 1; i >= 0; i--)
            {
                var relOs = movedToBackup[i].Replace('/', Path.DirectorySeparatorChar);
                var backupFile = Path.GetFullPath(Path.Combine(backupDir, relOs));
                var targetFile = Path.GetFullPath(Path.Combine(fullTargetDir, relOs));
                try
                {
                    if (File.Exists(backupFile))
                    {
                        var targetParent = Path.GetDirectoryName(targetFile);
                        if (!string.IsNullOrWhiteSpace(targetParent))
                        {
                            Directory.CreateDirectory(targetParent);
                        }

                        File.Move(backupFile, targetFile, overwrite: true);
                    }
                }
                catch
                {
                    // Best-effort restore for remaining entries.
                }
            }

            CleanupEmptyParentDirectories(fullTargetDir, movedToTarget);
            return new OperationOutcome(false, $"Atomic bundle swap failed and was rolled back: {SanitizeError(ex, ct: ct)}");
        }
        finally
        {
            DeleteDirectoryNoFollow(localStagingDir);
            if (swapped)
            {
                // Best-effort delete backup dir; on Windows, locked running PE files in .old-<swapId> are cleaned on next startup.
                DeleteDirectoryNoFollow(backupDir);
            }
            else
            {
                try
                {
                    if (Directory.Exists(backupDir) && !Directory.EnumerateFileSystemEntries(backupDir).Any())
                    {
                        Directory.Delete(backupDir, recursive: false);
                    }
                }
                catch { }
            }
        }
    }

    private static void CleanupEmptyParentDirectories(string rootDir, IEnumerable<string> relativePaths)
    {
        var fullRoot = Path.GetFullPath(rootDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var fullRootWithSep = fullRoot + Path.DirectorySeparatorChar;
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var candidateDirs = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        foreach (var rel in relativePaths)
        {
            var fullFile = Path.GetFullPath(Path.Combine(fullRoot, rel.Replace('/', Path.DirectorySeparatorChar)));
            var dir = Path.GetDirectoryName(fullFile);
            while (!string.IsNullOrWhiteSpace(dir) && dir.StartsWith(fullRootWithSep, cmp))
            {
                candidateDirs.Add(dir);
                dir = Path.GetDirectoryName(dir);
            }
        }

        foreach (var dir in candidateDirs.OrderByDescending(d => d.Length))
        {
            try
            {
                if (Directory.Exists(dir) &&
                    (File.GetAttributes(dir) & FileAttributes.ReparsePoint) == 0 &&
                    !Directory.EnumerateFileSystemEntries(dir).Any())
                {
                    Directory.Delete(dir, recursive: false);
                }
            }
            catch
            {
                // Ignore non-empty or locked directories.
            }
        }
    }

    internal static bool IsUnsafeTargetDirectory(string? targetDir)
    {
        if (string.IsNullOrWhiteSpace(targetDir))
        {
            return true;
        }

        var raw = targetDir.Trim();
        var slashNormalized = raw.Replace('/', '\\').TrimEnd('\\');
        if (string.IsNullOrEmpty(slashNormalized))
        {
            return true;
        }

        if (slashNormalized.Length == 2 && char.IsAsciiLetter(slashNormalized[0]) && slashNormalized[1] == ':')
        {
            return true;
        }

        if (slashNormalized.Length >= 3 && char.IsAsciiLetter(slashNormalized[0]) && slashNormalized[1] == ':' && slashNormalized[2] == '\\')
        {
            var afterDrive = slashNormalized[3..];
            if (string.Equals(afterDrive, "Windows", StringComparison.OrdinalIgnoreCase) ||
                afterDrive.StartsWith("Windows\\", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(afterDrive, "Program Files", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(afterDrive, "Program Files (x86)", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(afterDrive, "ProgramData", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(afterDrive, "Users", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        string fullDir;
        try
        {
            fullDir = Path.GetFullPath(raw);
        }
        catch
        {
            return true;
        }

        var trimmedFull = fullDir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        var root = Path.GetPathRoot(fullDir)?.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.IsNullOrEmpty(trimmedFull) ||
            (!string.IsNullOrEmpty(root) && string.Equals(trimmedFull, root, StringComparison.OrdinalIgnoreCase)))
        {
            return true;
        }

        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

        static string? NormalizeSpecialFolder(Environment.SpecialFolder folder)
        {
            try
            {
                var p = Environment.GetFolderPath(folder);
                return string.IsNullOrWhiteSpace(p)
                    ? null
                    : Path.GetFullPath(p).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            }
            catch
            {
                return null;
            }
        }

        var windowsDir = NormalizeSpecialFolder(Environment.SpecialFolder.Windows);
        if (!string.IsNullOrEmpty(windowsDir) &&
            (string.Equals(trimmedFull, windowsDir, cmp) ||
             trimmedFull.StartsWith(windowsDir + Path.DirectorySeparatorChar, cmp)))
        {
            return true;
        }

        Environment.SpecialFolder[] protectedExactFolders =
        [
            Environment.SpecialFolder.System,
            Environment.SpecialFolder.SystemX86,
            Environment.SpecialFolder.ProgramFiles,
            Environment.SpecialFolder.ProgramFilesX86,
            Environment.SpecialFolder.CommonApplicationData,
            Environment.SpecialFolder.UserProfile,
            Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.ApplicationData,
            Environment.SpecialFolder.Desktop,
            Environment.SpecialFolder.DesktopDirectory,
            Environment.SpecialFolder.MyDocuments
        ];

        foreach (var folder in protectedExactFolders)
        {
            var protectedPath = NormalizeSpecialFolder(folder);
            if (!string.IsNullOrEmpty(protectedPath) && string.Equals(trimmedFull, protectedPath, cmp))
            {
                return true;
            }
        }

        if (!OperatingSystem.IsWindows())
        {
            string[] protectedUnixExact =
            [
                "/bin", "/sbin", "/usr", "/usr/bin", "/usr/local", "/usr/local/bin",
                "/etc", "/var", "/home", "/root", "/tmp", "/opt"
            ];
            foreach (var p in protectedUnixExact)
            {
                if (string.Equals(trimmedFull, p, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    internal static void DeleteDirectoryNoFollow(string dirPath)
    {
        if (string.IsNullOrWhiteSpace(dirPath) || !Directory.Exists(dirPath))
        {
            return;
        }

        try
        {
            var rootAttrs = File.GetAttributes(dirPath);
            if ((rootAttrs & FileAttributes.ReparsePoint) != 0)
            {
                Directory.Delete(dirPath, recursive: false);
                return;
            }

            var stack = new Stack<string>();
            var dirsToRemove = new List<string>();
            stack.Push(dirPath);

            while (stack.Count > 0)
            {
                var current = stack.Pop();
                dirsToRemove.Add(current);

                IEnumerable<string> entries;
                try
                {
                    entries = Directory.EnumerateFileSystemEntries(current);
                }
                catch
                {
                    continue;
                }

                foreach (var entry in entries)
                {
                    try
                    {
                        var attrs = File.GetAttributes(entry);
                        var isDir = (attrs & FileAttributes.Directory) != 0;
                        var isReparse = (attrs & FileAttributes.ReparsePoint) != 0;

                        if (isDir)
                        {
                            if (isReparse)
                            {
                                Directory.Delete(entry, recursive: false);
                            }
                            else
                            {
                                stack.Push(entry);
                            }
                        }
                        else
                        {
                            if (!isReparse && (attrs & FileAttributes.ReadOnly) != 0)
                            {
                                File.SetAttributes(entry, attrs & ~FileAttributes.ReadOnly);
                            }

                            File.Delete(entry);
                        }
                    }
                    catch
                    {
                        // Best-effort cleanup per entry.
                    }
                }
            }

            for (var i = dirsToRemove.Count - 1; i >= 0; i--)
            {
                try
                {
                    if (Directory.Exists(dirsToRemove[i]))
                    {
                        Directory.Delete(dirsToRemove[i], recursive: false);
                    }
                }
                catch
                {
                }
            }
        }
        catch
        {
            // Best-effort cleanup; never interrupt CLI execution.
        }
    }

    private static async Task TryAdHocCodesignMacOsAsync(string binaryPath, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "codesign",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                RedirectStandardInput = true,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("--force");
            psi.ArgumentList.Add("--sign");
            psi.ArgumentList.Add("-");
            psi.ArgumentList.Add(binaryPath);

            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return;
            }

            proc.StandardInput.Close();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(15));
            await proc.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch
        {
            // Best-effort ad-hoc codesign on macOS.
        }
    }

    private static string? ResolveTargetExecutablePath(string? overridePath, out string error)
    {
        error = string.Empty;
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            return Path.GetFullPath(overridePath.Trim());
        }

        var current = Environment.ProcessPath;
        if (string.IsNullOrWhiteSpace(current))
        {
            error = "Could not determine current executable path for self-update.";
            return null;
        }

        var exeName = Path.GetFileName(current);
        if (string.Equals(exeName, "dotnet", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(exeName, "dotnet.exe", StringComparison.OrdinalIgnoreCase))
        {
            error = "Self-update is only supported for standalone published 'vaultra' binaries (not 'dotnet run').";
            return null;
        }

        return current;
    }

    private static bool TryParseArgs(string[] args, out ParsedArgs parsed, out string error)
    {
        parsed = new ParsedArgs();
        error = string.Empty;

        var startIndex = args.Length > 0 && string.Equals(args[0].Trim(), "update", StringComparison.OrdinalIgnoreCase)
            ? 1
            : 0;

        for (var i = startIndex; i < args.Length; i++)
        {
            var arg = args[i].Trim();
            if (arg is "--help" or "-h")
            {
                parsed.ShowHelp = true;
                return true;
            }

            if (string.Equals(arg, "--check", StringComparison.OrdinalIgnoreCase))
            {
                parsed.CheckOnly = true;
                continue;
            }

            if (string.Equals(arg, "--yes", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(arg, "-y", StringComparison.OrdinalIgnoreCase))
            {
                parsed.Yes = true;
                continue;
            }

            if (string.Equals(arg, "--version", StringComparison.OrdinalIgnoreCase))
            {
                if (i + 1 >= args.Length)
                {
                    error = "Missing value for --version.";
                    return false;
                }

                parsed.RequestedVersion = args[++i].Trim();
                continue;
            }

            if (arg.StartsWith("--version=", StringComparison.OrdinalIgnoreCase))
            {
                parsed.RequestedVersion = arg["--version=".Length..].Trim();
                continue;
            }

            if (string.Equals(arg, "--token", StringComparison.OrdinalIgnoreCase) ||
                arg.StartsWith("--token=", StringComparison.OrdinalIgnoreCase))
            {
                error = "Passing GitHub tokens via CLI arguments is not supported. Set VAULTRA_GITHUB_TOKEN, GITHUB_TOKEN, or GH_TOKEN instead.";
                return false;
            }

            error = $"Unknown option for 'update': '{arg}'.";
            return false;
        }

        return true;
    }

    private static void WriteUsage(TextWriter writer)
    {
        writer.WriteLine("Usage: vaultra update [options]");
        writer.WriteLine("Options:");
        writer.WriteLine("  --check              Check latest GitHub Release without downloading");
        writer.WriteLine("  --version <vX.Y.Z>   Install a specific release version");
        writer.WriteLine("  --yes, -y            Skip interactive confirmation prompt");
        writer.WriteLine("  --help, -h           Show this help message");
        writer.WriteLine("Environment (optional, for private repositories or higher API limits):");
        writer.WriteLine("  VAULTRA_GITHUB_TOKEN, GITHUB_TOKEN, or GH_TOKEN");
        writer.WriteLine("                       Fine-grained GitHub PAT with 'Contents: Read-only' permission");
    }
}
