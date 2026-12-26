using System.Formats.Tar;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VaultraMcp.Core.Common;
using VaultraMcp.Core.Data;
using VaultraMcp.Server;
using Xunit;

namespace VaultraMcp.Tests;

public sealed class SelfUpdateCommandTests
{
    [Fact]
    public void SemVer_ParsingAndComparison_FollowsSemVer200Rules()
    {
        Assert.True(VaultraVersion.TryParseSemVer("1.0.0", out var v100));
        Assert.True(VaultraVersion.TryParseSemVer("v1.0.1", out var v101));
        Assert.True(VaultraVersion.TryParseSemVer("v1.1.0", out var v110));
        Assert.True(VaultraVersion.TryParseSemVer("v2.0.0", out var v200));
        Assert.True(VaultraVersion.TryParseSemVer("v1.0.0-rc.1", out var v100Rc1));
        Assert.True(VaultraVersion.TryParseSemVer("v1.0.0-rc.2", out var v100Rc2));
        Assert.True(VaultraVersion.TryParseSemVer("v1.0.0-rc.10", out var v100Rc10));
        Assert.True(VaultraVersion.TryParseSemVer("1.0.0+build.42", out var v100Build));

        Assert.True(v100 < v101);
        Assert.True(v101 < v110);
        Assert.True(v110 < v200);
        Assert.True(v100Rc1 < v100Rc2);
        Assert.True(v100Rc2 < v100Rc10);
        Assert.True(v100Rc10 < v100);
        Assert.Equal(0, v100.CompareTo(v100Build));

        Assert.False(VaultraVersion.TryParseSemVer("", out _));
        Assert.False(VaultraVersion.TryParseSemVer("v1.0", out _));
        Assert.False(VaultraVersion.TryParseSemVer("1.0.0-", out _));
        Assert.False(VaultraVersion.TryParseSemVer("not-a-semver", out _));
    }

    [Theory]
    [InlineData("win-x64", "v1.0.0", "vaultra-v1.0.0-win-x64.zip", "vaultra.exe", true)]
    [InlineData("linux-x64", "1.0.0", "vaultra-v1.0.0-linux-x64.tar.gz", "vaultra", false)]
    [InlineData("linux-arm64", "v1.2.3", "vaultra-v1.2.3-linux-arm64.tar.gz", "vaultra", false)]
    [InlineData("osx-arm64", "v1.0.0-rc.1", "vaultra-v1.0.0-rc.1-osx-arm64.tar.gz", "vaultra", false)]
    public void TryGetAssetInfo_ResolvesExpectedArchiveAndBinaryNames(
        string rid,
        string tag,
        string expectedAsset,
        string expectedBinary,
        bool expectedZip)
    {
        var ok = SelfUpdateCommand.TryGetAssetInfo(rid, tag, out var asset, out var binary, out var isZip);
        Assert.True(ok);
        Assert.Equal(expectedAsset, asset);
        Assert.Equal(expectedBinary, binary);
        Assert.Equal(expectedZip, isZip);
    }

    [Theory]
    [InlineData("osx-x64", "v1.0.0")]
    [InlineData("freebsd-x64", "v1.0.0")]
    [InlineData("win-x64", "bad-tag")]
    [InlineData("", "v1.0.0")]
    public void TryGetAssetInfo_RejectsUnsupportedRidOrInvalidTag(string rid, string tag)
    {
        Assert.False(SelfUpdateCommand.TryGetAssetInfo(rid, tag, out _, out _, out _));
    }

    [Fact]
    public void TryParseChecksumForAsset_ParsesExactMatchAndRejectsMissingOrMalformed()
    {
        var hashA = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("archive-a")));
        var hashB = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("archive-b")));
        var manifest = $"{hashA}  vaultra-v1.0.1-win-x64.zip\n{hashB} *./vaultra-v1.0.1-linux-x64.tar.gz\n";

        Assert.True(SelfUpdateCommand.TryParseChecksumForAsset(manifest, "vaultra-v1.0.1-win-x64.zip", out var parsedA));
        Assert.Equal(hashA, Convert.ToHexStringLower(parsedA));

        Assert.True(SelfUpdateCommand.TryParseChecksumForAsset(manifest, "vaultra-v1.0.1-linux-x64.tar.gz", out var parsedB));
        Assert.Equal(hashB, Convert.ToHexStringLower(parsedB));

        Assert.False(SelfUpdateCommand.TryParseChecksumForAsset(manifest, "vaultra-v1.0.1-osx-arm64.tar.gz", out _));
        Assert.False(SelfUpdateCommand.TryParseChecksumForAsset("not-a-valid-hash  vaultra-v1.0.1-win-x64.zip", "vaultra-v1.0.1-win-x64.zip", out _));
    }

    [Fact]
    public void ResolveGitHubToken_EnforcesEnvVarPrecedenceAndRejectsInvalidCharacters()
    {
        var env = new Dictionary<string, string?>
        {
            ["VAULTRA_GITHUB_TOKEN"] = "ghp_PrimaryToken123",
            ["GITHUB_TOKEN"] = "ghp_SecondaryToken456",
            ["GH_TOKEN"] = "ghp_FallbackToken789"
        };
        Assert.Equal("ghp_PrimaryToken123", SelfUpdateCommand.ResolveGitHubToken(k => env.GetValueOrDefault(k)));

        env["VAULTRA_GITHUB_TOKEN"] = "";
        Assert.Equal("ghp_SecondaryToken456", SelfUpdateCommand.ResolveGitHubToken(k => env.GetValueOrDefault(k)));

        env["GITHUB_TOKEN"] = null;
        Assert.Equal("ghp_FallbackToken789", SelfUpdateCommand.ResolveGitHubToken(k => env.GetValueOrDefault(k)));

        env["GH_TOKEN"] = null;
        Assert.Null(SelfUpdateCommand.ResolveGitHubToken(k => env.GetValueOrDefault(k)));

        Assert.True(SelfUpdateCommand.IsValidGitHubToken("github_pat_11ABC_xyz-0123"));
        Assert.False(SelfUpdateCommand.IsValidGitHubToken(null));
        Assert.False(SelfUpdateCommand.IsValidGitHubToken(""));
        Assert.False(SelfUpdateCommand.IsValidGitHubToken("   "));
        Assert.False(SelfUpdateCommand.IsValidGitHubToken("ghp_with space"));
        Assert.False(SelfUpdateCommand.IsValidGitHubToken("ghp_with\nnewline"));
        Assert.False(SelfUpdateCommand.IsValidGitHubToken("ghp_with\rcarriage"));
        Assert.False(SelfUpdateCommand.IsValidGitHubToken("ghp_with\tTab"));
        Assert.False(SelfUpdateCommand.IsValidGitHubToken("ghp_nonascii_é"));
    }

    [Theory]
    [InlineData("https://objects.githubusercontent.com/github-production-release-asset/vaultra.zip", true)]
    [InlineData("https://release-assets.githubusercontent.com/assets/vaultra.tar.gz", true)]
    [InlineData("https://github.com/kevinap29/vaultra/releases/download/v1.0.1/vaultra-v1.0.1-win-x64.zip", true)]
    [InlineData("https://evil.example/vaultra.zip", false)]
    [InlineData("http://objects.githubusercontent.com/insecure.zip", false)]
    [InlineData("https://user:pass@objects.githubusercontent.com/asset.zip", false)]
    [InlineData("https://objects.githubusercontent.com:8443/asset.zip", false)]
    [InlineData("https://api.github.com/repos/kevinap29/vaultra/releases/assets/1", false)]
    public void IsTrustedRedirectUrl_AllowsOnlyTrustedGitHubCdnHosts(string candidate, bool expected)
    {
        Assert.Equal(expected, SelfUpdateCommand.IsTrustedRedirectUrl(candidate, out var uri));
        Assert.Equal(expected, uri is not null);
    }

    [Fact]
    public void SanitizeErrorAndText_NeverLeakRawTokenOrExceptionInternals()
    {
        const string secretToken = "ghp_SuperSecretLeakCheckToken1234567890";

        var httpEx = new HttpRequestException(
            $"Connection refused to internal-proxy.corp with token {secretToken}",
            null,
            HttpStatusCode.Forbidden);
        var sanitizedHttp = SelfUpdateCommand.SanitizeError(httpEx, secretToken);
        Assert.Equal("GitHub returned HTTP 403.", sanitizedHttp);
        Assert.DoesNotContain(secretToken, sanitizedHttp);
        Assert.DoesNotContain("internal-proxy.corp", sanitizedHttp);

        var genericEx = new InvalidOperationException($"Sensitive stack message containing {secretToken}");
        var sanitizedGeneric = SelfUpdateCommand.SanitizeError(genericEx, secretToken);
        Assert.Equal("Unexpected error (InvalidOperationException).", sanitizedGeneric);
        Assert.DoesNotContain(secretToken, sanitizedGeneric);
        Assert.DoesNotContain("Sensitive stack", sanitizedGeneric);

        var redactedText = SelfUpdateCommand.SanitizeText(
            $"URL https://objects.githubusercontent.com/a.zip?X-Amz-Signature=supersecret token={secretToken}",
            secretToken);
        Assert.DoesNotContain(secretToken, redactedText);
        Assert.DoesNotContain("X-Amz-Signature", redactedText);
        Assert.Contains("[REDACTED]", redactedText);
    }

    [Fact]
    public async Task CliCommands_HelpIncludesUpdateAndZeroLegacyCliName()
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exitCode = await CliCommands.ExecuteAsync(["--help"], stdout, stderr);

        Assert.Equal(0, exitCode);
        Assert.Equal(string.Empty, stderr.ToString());

        var helpText = stdout.ToString();
        var legacyCliName = "vaultra" + "-mcp";
        Assert.Contains("vaultra update [options]", helpText);
        Assert.Contains("vaultra --stdio", helpText);
        Assert.DoesNotContain(legacyCliName, helpText, StringComparison.OrdinalIgnoreCase);
        Assert.True(CliCommands.IsCliSubcommand(["update"]));
    }

    [Fact]
    public async Task ExecuteAsync_RejectsCliTokenFlagAndInvalidEnvTokenFailClosed()
    {
        var tokenFlagErr = new StringWriter();
        var tokenFlagCode = await SelfUpdateCommand.ExecuteAsync(
            ["--token", "ghp_ShouldNotBeAccepted"],
            new StringWriter(),
            tokenFlagErr);
        Assert.Equal(1, tokenFlagCode);
        Assert.Contains("VAULTRA_GITHUB_TOKEN", tokenFlagErr.ToString());
        Assert.DoesNotContain("ghp_ShouldNotBeAccepted", tokenFlagErr.ToString());

        var badToken = "ghp_bad token\nwith-newline";
        var badEnvErr = new StringWriter();
        var badEnvCode = await SelfUpdateCommand.ExecuteAsync(
            ["--check"],
            new StringWriter(),
            badEnvErr,
            envReader: key => key == "VAULTRA_GITHUB_TOKEN" ? badToken : null);
        Assert.Equal(1, badEnvCode);
        Assert.Contains("Invalid GitHub token", badEnvErr.ToString());
        Assert.DoesNotContain(badToken, badEnvErr.ToString());
    }

    [Fact]
    public async Task ExecuteAsync_CheckModeAndHostScopedRedirectHeaderStripping_WorkEndToEnd()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"vaultra-selfupdate-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            const string token = "github_pat_ValidTestToken1234567890";
            var zipBytes = BuildZipArchive(
                ("vaultra.exe", Encoding.UTF8.GetBytes("NEW-VAULTRA-BINARY-v1.0.1")),
                ("e_sqlite3.dll", Encoding.UTF8.GetBytes("NEW-SQLITE-NATIVE-v1.0.1")),
                ("onnxruntime.dll", Encoding.UTF8.GetBytes("NEW-ONNX-NATIVE-v1.0.1")),
                ("appsettings.json", Encoding.UTF8.GetBytes("""{"Vaultra":{"Version":"1.0.1"}}""")),
                ("wwwroot/index.html", Encoding.UTF8.GetBytes("<html>v1.0.1</html>")),
                ("wwwroot/_app/immutable/entry/app.v2.js", Encoding.UTF8.GetBytes("export const v = '1.0.1';")),
                ("db/migrations/001_init_control_plane.sql", Encoding.UTF8.GetBytes("-- updated 001\nSELECT 1;")),
                ("db/migrations/002_init_sqlite_store.sql", Encoding.UTF8.GetBytes("-- updated 002\nSELECT 1;")));
            var shaHex = Convert.ToHexStringLower(SHA256.HashData(zipBytes));
            var checksumsBody = $"{shaHex}  vaultra-v1.0.1-win-x64.zip\n";

            var releaseJson = JsonSerializer.Serialize(new
            {
                tag_name = "v1.0.1",
                html_url = "https://github.com/kevinap29/vaultra/releases/tag/v1.0.1",
                assets = new[]
                {
                    new
                    {
                        name = "vaultra-v1.0.1-win-x64.zip",
                        url = "https://api.github.com/repos/kevinap29/vaultra/releases/assets/101",
                        browser_download_url = "https://github.com/kevinap29/vaultra/releases/download/v1.0.1/vaultra-v1.0.1-win-x64.zip"
                    },
                    new
                    {
                        name = "SHA256SUMS.txt",
                        url = "https://api.github.com/repos/kevinap29/vaultra/releases/assets/102",
                        browser_download_url = "https://github.com/kevinap29/vaultra/releases/download/v1.0.1/SHA256SUMS.txt"
                    }
                }
            });

            var observedRequests = new List<(Uri Uri, string? Auth, string? ApiVer, string? Accept)>();
            using var handler = new DelegateHttpMessageHandler((req, _) =>
            {
                var uri = req.RequestUri!;
                observedRequests.Add((
                    uri,
                    req.Headers.Authorization?.ToString(),
                    req.Headers.TryGetValues("X-GitHub-Api-Version", out var v) ? string.Join(",", v) : null,
                    req.Headers.Accept.Count > 0 ? req.Headers.Accept.ToString() : null));

                if (uri.AbsoluteUri == "https://api.github.com/repos/kevinap29/vaultra/releases/latest")
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(releaseJson, Encoding.UTF8, "application/json")
                    });
                }

                if (uri.AbsoluteUri == "https://api.github.com/repos/kevinap29/vaultra/releases/assets/102")
                {
                    var redir = new HttpResponseMessage(HttpStatusCode.Found);
                    redir.Headers.Location = new Uri("https://objects.githubusercontent.com/vaultra/SHA256SUMS.txt?X-Amz-Signature=signed");
                    return Task.FromResult(redir);
                }

                if (uri.AbsoluteUri.StartsWith("https://objects.githubusercontent.com/vaultra/SHA256SUMS.txt", StringComparison.Ordinal))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(checksumsBody, Encoding.UTF8, "text/plain")
                    });
                }

                if (uri.AbsoluteUri == "https://api.github.com/repos/kevinap29/vaultra/releases/assets/101")
                {
                    var redir = new HttpResponseMessage(HttpStatusCode.Found);
                    redir.Headers.Location = new Uri("https://release-assets.githubusercontent.com/vaultra/vaultra-v1.0.1-win-x64.zip?sig=abc");
                    return Task.FromResult(redir);
                }

                if (uri.AbsoluteUri.StartsWith("https://release-assets.githubusercontent.com/vaultra/vaultra-v1.0.1-win-x64.zip", StringComparison.Ordinal))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new ByteArrayContent(zipBytes)
                    });
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            });

            // 1. --check reports available update without downloading assets
            var checkOut = new StringWriter();
            var checkErr = new StringWriter();
            var checkCode = await SelfUpdateCommand.ExecuteAsync(
                ["--check"],
                checkOut,
                checkErr,
                httpHandler: handler,
                currentVersionOverride: "1.0.0",
                targetRidOverride: "win-x64",
                envReader: k => k == "VAULTRA_GITHUB_TOKEN" ? token : null);
            Assert.Equal(0, checkCode);
            Assert.Contains("Update available: v1.0.0 -> v1.0.1", checkOut.ToString());
            Assert.Single(observedRequests);

            // 2. Seed prior install with previous .vaultra-bundle-manifest.json (incl. obsolete files) + user files (vaultra.json, data/test.db)
            var installDir = Path.Combine(tempDir, "install");
            var targetExe = Path.Combine(installDir, "vaultra.exe");
            Directory.CreateDirectory(Path.Combine(installDir, "wwwroot", "_app", "immutable", "entry"));
            Directory.CreateDirectory(Path.Combine(installDir, "db", "migrations"));
            Directory.CreateDirectory(Path.Combine(installDir, "data"));

            await File.WriteAllTextAsync(targetExe, "OLD-VAULTRA-BINARY-v1.0.0");
            await File.WriteAllTextAsync(Path.Combine(installDir, "e_sqlite3.dll"), "OLD-SQLITE-NATIVE-v1.0.0");
            await File.WriteAllTextAsync(Path.Combine(installDir, "obsolete-helper.dll"), "OBSOLETE-DLL");
            await File.WriteAllTextAsync(Path.Combine(installDir, "appsettings.json"), """{"Vaultra":{"Version":"1.0.0"}}""");
            await File.WriteAllTextAsync(Path.Combine(installDir, "wwwroot", "index.html"), "<html>v1.0.0</html>");
            await File.WriteAllTextAsync(Path.Combine(installDir, "wwwroot", "_app", "immutable", "entry", "app.v1.js"), "export const v = '1.0.0';");
            await File.WriteAllTextAsync(Path.Combine(installDir, "db", "migrations", "001_init_control_plane.sql"), "-- old 001");
            await File.WriteAllTextAsync(
                Path.Combine(installDir, SelfUpdateCommand.BundleManifestFileName),
                JsonSerializer.Serialize(new
                {
                    schemaVersion = 1,
                    files = new[]
                    {
                        "appsettings.json",
                        "db/migrations/001_init_control_plane.sql",
                        "e_sqlite3.dll",
                        "obsolete-helper.dll",
                        "vaultra.exe",
                        "wwwroot/_app/immutable/entry/app.v1.js",
                        "wwwroot/index.html"
                    }
                }));

            // Untracked user files that MUST NEVER be modified or deleted across upgrades
            var userConfigPath = Path.Combine(installDir, "vaultra.json");
            var userDbPath = Path.Combine(installDir, "data", "test.db");
            await File.WriteAllTextAsync(userConfigPath, """{"Vaultra":{"ListenPort":9100}}""");
            await File.WriteAllTextAsync(userDbPath, "USER-SQLITE-DATA");

            // Interactive cancel ('n') aborts before downloading archive
            var cancelOut = new StringWriter();
            var cancelCode = await SelfUpdateCommand.ExecuteAsync(
                [],
                cancelOut,
                new StringWriter(),
                httpHandler: handler,
                currentVersionOverride: "1.0.0",
                targetExecutablePathOverride: targetExe,
                targetRidOverride: "win-x64",
                envReader: k => k == "VAULTRA_GITHUB_TOKEN" ? token : null,
                stdin: new StringReader("n\n"));
            Assert.Equal(0, cancelCode);
            Assert.Contains("Update cancelled", cancelOut.ToString());
            Assert.Equal("OLD-VAULTRA-BINARY-v1.0.0", await File.ReadAllTextAsync(targetExe));

            // 3. --yes downloads via API -> 302 CDN (stripping auth/accept/api-version headers), verifies SHA-256,
            //    swaps full runtime bundle (binary, native libs, wwwroot/**, db/migrations/*.sql, appsettings.json, manifest),
            //    prunes obsolete previous-manifest files, and preserves user files untouched!
            observedRequests.Clear();
            var updateOut = new StringWriter();
            var updateErr = new StringWriter();
            var updateCode = await SelfUpdateCommand.ExecuteAsync(
                ["--yes"],
                updateOut,
                updateErr,
                httpHandler: handler,
                currentVersionOverride: "1.0.0",
                targetExecutablePathOverride: targetExe,
                targetRidOverride: "win-x64",
                envReader: k => k == "VAULTRA_GITHUB_TOKEN" ? token : null);

            Assert.Equal(0, updateCode);
            Assert.Equal(string.Empty, updateErr.ToString());
            Assert.Equal("NEW-VAULTRA-BINARY-v1.0.1", await File.ReadAllTextAsync(targetExe));
            Assert.Equal("NEW-SQLITE-NATIVE-v1.0.1", await File.ReadAllTextAsync(Path.Combine(installDir, "e_sqlite3.dll")));
            Assert.Equal("NEW-ONNX-NATIVE-v1.0.1", await File.ReadAllTextAsync(Path.Combine(installDir, "onnxruntime.dll")));
            Assert.Equal("""{"Vaultra":{"Version":"1.0.1"}}""", await File.ReadAllTextAsync(Path.Combine(installDir, "appsettings.json")));
            Assert.Equal("<html>v1.0.1</html>", await File.ReadAllTextAsync(Path.Combine(installDir, "wwwroot", "index.html")));
            Assert.Equal(
                "export const v = '1.0.1';",
                await File.ReadAllTextAsync(Path.Combine(installDir, "wwwroot", "_app", "immutable", "entry", "app.v2.js")));
            Assert.Equal(
                "-- updated 001\nSELECT 1;",
                await File.ReadAllTextAsync(Path.Combine(installDir, "db", "migrations", "001_init_control_plane.sql")));
            Assert.Equal(
                "-- updated 002\nSELECT 1;",
                await File.ReadAllTextAsync(Path.Combine(installDir, "db", "migrations", "002_init_sqlite_store.sql")));

            // Obsolete files from previous manifest were pruned
            Assert.False(File.Exists(Path.Combine(installDir, "obsolete-helper.dll")));
            Assert.False(File.Exists(Path.Combine(installDir, "wwwroot", "_app", "immutable", "entry", "app.v1.js")));

            // User files were NEVER touched
            Assert.Equal("""{"Vaultra":{"ListenPort":9100}}""", await File.ReadAllTextAsync(userConfigPath));
            Assert.Equal("USER-SQLITE-DATA", await File.ReadAllTextAsync(userDbPath));

            // .vaultra-bundle-manifest.json matches install.ps1 schema (schemaVersion: 1, sorted files)
            var manifestPath = Path.Combine(installDir, SelfUpdateCommand.BundleManifestFileName);
            Assert.True(File.Exists(manifestPath));
            using (var manifestDoc = JsonDocument.Parse(await File.ReadAllTextAsync(manifestPath)))
            {
                Assert.Equal(1, manifestDoc.RootElement.GetProperty("schemaVersion").GetInt32());
                var files = manifestDoc.RootElement.GetProperty("files")
                    .EnumerateArray()
                    .Select(e => e.GetString()!)
                    .ToArray();
                Assert.Equal(
                    new[]
                    {
                        "appsettings.json",
                        "db/migrations/001_init_control_plane.sql",
                        "db/migrations/002_init_sqlite_store.sql",
                        "e_sqlite3.dll",
                        "onnxruntime.dll",
                        "vaultra.exe",
                        "wwwroot/index.html",
                        "wwwroot/_app/immutable/entry/app.v2.js"
                    },
                    files);
            }

            // Verify host-scoped headers: api.github.com got Authorization + X-GitHub-Api-Version, CDN hops got ZERO!
            var apiReqs = observedRequests.Where(r => r.Uri.Host == "api.github.com").ToList();
            var cdnReqs = observedRequests.Where(r => r.Uri.Host != "api.github.com").ToList();
            Assert.Equal(3, apiReqs.Count);
            Assert.All(apiReqs, r =>
            {
                Assert.Equal($"Bearer {token}", r.Auth);
                Assert.Equal("2022-11-28", r.ApiVer);
                Assert.NotNull(r.Accept);
            });
            Assert.Equal(2, cdnReqs.Count);
            Assert.All(cdnReqs, r =>
            {
                Assert.Null(r.Auth);
                Assert.Null(r.ApiVer);
                Assert.Null(r.Accept);
            });
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_FailsClosedOnChecksumMismatchUntrustedRedirectAndTarGzRollback()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"vaultra-selfupdate-neg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var installDir = Path.Combine(tempDir, "bin");
            Directory.CreateDirectory(installDir);
            var targetExe = Path.Combine(installDir, "vaultra");
            await File.WriteAllTextAsync(targetExe, "ORIGINAL-BINARY");

            var migrationsDir = Path.Combine(installDir, "db", "migrations");
            Directory.CreateDirectory(migrationsDir);
            var existingMigration = Path.Combine(migrationsDir, "001_init_control_plane.sql");
            await File.WriteAllTextAsync(existingMigration, "-- ORIGINAL-001");

            // 1. Tampered archive fails SHA-256 verification and leaves target binary untouched
            var tarGzBytes = BuildTarGzArchive(
                ("vaultra", Encoding.UTF8.GetBytes("NEW-LINUX-BINARY")),
                ("db/migrations/001_init_control_plane.sql", Encoding.UTF8.GetBytes("-- NEW-001")));
            var wrongHash = new string('a', 64);

            var releaseJson = JsonSerializer.Serialize(new
            {
                tag_name = "v1.0.2",
                assets = new[]
                {
                    new
                    {
                        name = "vaultra-v1.0.2-linux-x64.tar.gz",
                        browser_download_url = "https://github.com/kevinap29/vaultra/releases/download/v1.0.2/vaultra-v1.0.2-linux-x64.tar.gz"
                    },
                    new
                    {
                        name = "SHA256SUMS.txt",
                        browser_download_url = "https://github.com/kevinap29/vaultra/releases/download/v1.0.2/SHA256SUMS.txt"
                    }
                }
            });

            using var mismatchHandler = new DelegateHttpMessageHandler((req, _) =>
            {
                var url = req.RequestUri!.AbsoluteUri;
                if (url.EndsWith("/releases/tags/v1.0.2", StringComparison.Ordinal))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(releaseJson, Encoding.UTF8, "application/json")
                    });
                }

                if (url.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent($"{wrongHash}  vaultra-v1.0.2-linux-x64.tar.gz\n", Encoding.UTF8, "text/plain")
                    });
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(tarGzBytes)
                });
            });

            var mismatchErr = new StringWriter();
            var mismatchCode = await SelfUpdateCommand.ExecuteAsync(
                ["--version", "v1.0.2", "--yes"],
                new StringWriter(),
                mismatchErr,
                httpHandler: mismatchHandler,
                currentVersionOverride: "1.0.0",
                targetExecutablePathOverride: targetExe,
                targetRidOverride: "linux-x64");
            Assert.Equal(1, mismatchCode);
            Assert.Contains("SHA-256 verification FAILED", mismatchErr.ToString());
            Assert.Equal("ORIGINAL-BINARY", await File.ReadAllTextAsync(targetExe));
            Assert.Equal("-- ORIGINAL-001", await File.ReadAllTextAsync(existingMigration));

            // 2. Redirect to evil host is blocked fail-closed without ever contacting evil.example
            var contactedEvil = false;
            using var evilRedirectHandler = new DelegateHttpMessageHandler((req, _) =>
            {
                var uri = req.RequestUri!;
                if (uri.Host == "evil.example")
                {
                    contactedEvil = true;
                }

                if (uri.AbsoluteUri.EndsWith("/releases/latest", StringComparison.Ordinal))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(releaseJson, Encoding.UTF8, "application/json")
                    });
                }

                var redir = new HttpResponseMessage(HttpStatusCode.Found);
                redir.Headers.Location = new Uri("https://evil.example/pwned.tar.gz");
                return Task.FromResult(redir);
            });

            var redirectErr = new StringWriter();
            var redirectCode = await SelfUpdateCommand.ExecuteAsync(
                ["--yes"],
                new StringWriter(),
                redirectErr,
                httpHandler: evilRedirectHandler,
                currentVersionOverride: "1.0.0",
                targetExecutablePathOverride: targetExe,
                targetRidOverride: "linux-x64");
            Assert.Equal(1, redirectCode);
            Assert.False(contactedEvil);
            Assert.Contains("Rejected redirect to untrusted host", redirectErr.ToString());

            // 3. Atomic bundle swap rolls back binary, wwwroot/**, native libs, migrations, appsettings.json, AND .vaultra-bundle-manifest.json on mid-swap failure
            var nativeLibPath = Path.Combine(installDir, "libe_sqlite3.so");
            var appSettingsPath = Path.Combine(installDir, "appsettings.json");
            var wwwrootIndexPath = Path.Combine(installDir, "wwwroot", "index.html");
            var wwwrootOldChunkPath = Path.Combine(installDir, "wwwroot", "_app", "chunks", "old.js");
            var userConfigPath = Path.Combine(installDir, "vaultra.json");
            var userDbPath = Path.Combine(installDir, "data", "test.db");
            var manifestPath = Path.Combine(installDir, SelfUpdateCommand.BundleManifestFileName);

            Directory.CreateDirectory(Path.GetDirectoryName(wwwrootOldChunkPath)!);
            Directory.CreateDirectory(Path.GetDirectoryName(userDbPath)!);
            await File.WriteAllTextAsync(nativeLibPath, "ORIGINAL-SQLITE-SO");
            await File.WriteAllTextAsync(appSettingsPath, """{"Version":"1.0.0"}""");
            await File.WriteAllTextAsync(wwwrootIndexPath, "<html>ORIGINAL</html>");
            await File.WriteAllTextAsync(wwwrootOldChunkPath, "console.log('old');");
            await File.WriteAllTextAsync(userConfigPath, """{"Custom":true}""");
            await File.WriteAllTextAsync(userDbPath, "KEEP-USER-DB");

            var originalManifestJson = JsonSerializer.Serialize(new
            {
                schemaVersion = 1,
                files = new[]
                {
                    "appsettings.json",
                    "db/migrations/001_init_control_plane.sql",
                    "libe_sqlite3.so",
                    "vaultra",
                    "wwwroot/_app/chunks/old.js",
                    "wwwroot/index.html"
                }
            });
            await File.WriteAllTextAsync(manifestPath, originalManifestJson);

            var tarGzBundlePath = Path.Combine(tempDir, "vaultra-v1.0.2-linux-x64.tar.gz");
            await File.WriteAllBytesAsync(
                tarGzBundlePath,
                BuildTarGzArchive(
                    ("vaultra", Encoding.UTF8.GetBytes("BROKEN-HALF-SWAP-BINARY")),
                    ("libe_sqlite3.so", Encoding.UTF8.GetBytes("NEW-SQLITE-SO")),
                    ("appsettings.json", Encoding.UTF8.GetBytes("""{"Version":"1.0.2"}""")),
                    ("wwwroot/index.html", Encoding.UTF8.GetBytes("<html>NEW</html>")),
                    ("wwwroot/_app/chunks/new.js", Encoding.UTF8.GetBytes("console.log('new');")),
                    ("db/migrations/001_init_control_plane.sql", Encoding.UTF8.GetBytes("-- NEW-001")),
                    ("db/migrations/002_init_sqlite_store.sql", Encoding.UTF8.GetBytes("-- NEW-002"))));

            var stageDir = Path.Combine(tempDir, "stage-bundle");
            var extractOutcome = await SelfUpdateCommand.ExtractReleaseAssetsFromTarGzAsync(
                tarGzBundlePath,
                "vaultra",
                stageDir,
                CancellationToken.None);
            Assert.True(extractOutcome.Success);

            var rollbackOutcome = await SelfUpdateCommand.AtomicSwapBundleAsync(
                stageDir,
                targetExe,
                allowMacOsCodesign: false,
                CancellationToken.None,
                beforeMoveStagedFile: rel =>
                {
                    if (rel == "wwwroot/index.html")
                    {
                        throw new IOException("Simulated disk failure with sensitive path C:\\secret\\internal");
                    }
                });

            Assert.False(rollbackOutcome.Success);
            Assert.Contains("rolled back", rollbackOutcome.Error, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("C:\\secret\\internal", rollbackOutcome.Error);

            // Every single file & manifest is restored to pre-swap state
            Assert.Equal("ORIGINAL-BINARY", await File.ReadAllTextAsync(targetExe));
            Assert.Equal("ORIGINAL-SQLITE-SO", await File.ReadAllTextAsync(nativeLibPath));
            Assert.Equal("""{"Version":"1.0.0"}""", await File.ReadAllTextAsync(appSettingsPath));
            Assert.Equal("<html>ORIGINAL</html>", await File.ReadAllTextAsync(wwwrootIndexPath));
            Assert.Equal("console.log('old');", await File.ReadAllTextAsync(wwwrootOldChunkPath));
            Assert.Equal("-- ORIGINAL-001", await File.ReadAllTextAsync(existingMigration));
            Assert.Equal(originalManifestJson, await File.ReadAllTextAsync(manifestPath));
            Assert.False(File.Exists(Path.Combine(migrationsDir, "002_init_sqlite_store.sql")));
            Assert.False(File.Exists(Path.Combine(installDir, "wwwroot", "_app", "chunks", "new.js")));

            // User files were never touched
            Assert.Equal("""{"Custom":true}""", await File.ReadAllTextAsync(userConfigPath));
            Assert.Equal("KEEP-USER-DB", await File.ReadAllTextAsync(userDbPath));

            // 4. Stale backup cleanup deletes both .old binaries and .old-* / .staging-* directories cleanly
            var staleOld = targetExe + ".old";
            var staleOldDir = Path.Combine(installDir, ".old-deadbeef1234");
            var staleStagingDir = Path.Combine(installDir, ".staging-deadbeef1234");
            await File.WriteAllTextAsync(staleOld, "STALE");
            Directory.CreateDirectory(staleOldDir);
            Directory.CreateDirectory(staleStagingDir);
            await File.WriteAllTextAsync(Path.Combine(staleOldDir, "vaultra"), "OLD");
            SelfUpdateCommand.CleanupStaleBackupBinary(targetExe);
            Assert.False(File.Exists(staleOld));
            Assert.False(Directory.Exists(staleOldDir));
            Assert.False(Directory.Exists(staleStagingDir));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_FullTarGzBundleUpdate_SwapsAllFilesPrunesObsoleteAndPreservesUserFiles()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"vaultra-selfupdate-targz-{Guid.NewGuid():N}");
        var installDir = Path.Combine(tempDir, "bin");
        Directory.CreateDirectory(installDir);

        try
        {
            var targetExe = Path.Combine(installDir, "vaultra");
            Directory.CreateDirectory(Path.Combine(installDir, "wwwroot", "_app", "immutable", "chunks"));
            Directory.CreateDirectory(Path.Combine(installDir, "db", "migrations"));
            Directory.CreateDirectory(Path.Combine(installDir, "data"));

            await File.WriteAllTextAsync(targetExe, "OLD-LINUX-BINARY");
            await File.WriteAllTextAsync(Path.Combine(installDir, "libe_sqlite3.so"), "OLD-LIBSQLITE");
            await File.WriteAllTextAsync(Path.Combine(installDir, "appsettings.json"), """{"Old":true}""");
            await File.WriteAllTextAsync(Path.Combine(installDir, "wwwroot", "index.html"), "<html>old</html>");
            await File.WriteAllTextAsync(Path.Combine(installDir, "wwwroot", "_app", "immutable", "chunks", "stale.v1.js"), "old-chunk");
            await File.WriteAllTextAsync(Path.Combine(installDir, "db", "migrations", "001_init_control_plane.sql"), "-- old 001");
            await File.WriteAllTextAsync(
                Path.Combine(installDir, SelfUpdateCommand.BundleManifestFileName),
                JsonSerializer.Serialize(new
                {
                    schemaVersion = 1,
                    files = new[]
                    {
                        "appsettings.json",
                        "db/migrations/001_init_control_plane.sql",
                        "libe_sqlite3.so",
                        "vaultra",
                        "wwwroot/_app/immutable/chunks/stale.v1.js",
                        "wwwroot/index.html"
                    }
                }));

            // Untracked user files
            var userConfig = Path.Combine(installDir, "vaultra.json");
            var userDb = Path.Combine(installDir, "data", "test.db");
            await File.WriteAllTextAsync(userConfig, """{"UserOwned":true}""");
            await File.WriteAllTextAsync(userDb, "SQLITE-USER-BYTES");

            var tarGzBytes = BuildTarGzArchive(
                ("./vaultra", Encoding.UTF8.GetBytes("NEW-LINUX-BINARY-v1.1.0")),
                ("./libe_sqlite3.so", Encoding.UTF8.GetBytes("NEW-LIBSQLITE-v1.1.0")),
                ("./libonnxruntime.so", Encoding.UTF8.GetBytes("NEW-ONNX-SO-v1.1.0")),
                ("./appsettings.json", Encoding.UTF8.GetBytes("""{"New":true}""")),
                ("./wwwroot/index.html", Encoding.UTF8.GetBytes("<html>v1.1.0</html>")),
                ("./wwwroot/_app/immutable/chunks/fresh.v2.js", Encoding.UTF8.GetBytes("new-chunk")),
                ("./db/migrations/001_init_control_plane.sql", Encoding.UTF8.GetBytes("-- new 001")),
                ("./db/migrations/002_init_sqlite_store.sql", Encoding.UTF8.GetBytes("-- new 002")));
            var shaHex = Convert.ToHexStringLower(SHA256.HashData(tarGzBytes));

            var releaseJson = JsonSerializer.Serialize(new
            {
                tag_name = "v1.1.0",
                assets = new[]
                {
                    new
                    {
                        name = "vaultra-v1.1.0-linux-x64.tar.gz",
                        browser_download_url = "https://github.com/kevinap29/vaultra/releases/download/v1.1.0/vaultra-v1.1.0-linux-x64.tar.gz"
                    },
                    new
                    {
                        name = "SHA256SUMS.txt",
                        browser_download_url = "https://github.com/kevinap29/vaultra/releases/download/v1.1.0/SHA256SUMS.txt"
                    }
                }
            });

            using var handler = new DelegateHttpMessageHandler((req, _) =>
            {
                var url = req.RequestUri!.AbsoluteUri;
                if (url.EndsWith("/releases/latest", StringComparison.Ordinal))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(releaseJson, Encoding.UTF8, "application/json")
                    });
                }

                if (url.EndsWith("SHA256SUMS.txt", StringComparison.Ordinal))
                {
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent($"{shaHex}  vaultra-v1.1.0-linux-x64.tar.gz\n", Encoding.UTF8, "text/plain")
                    });
                }

                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(tarGzBytes)
                });
            });

            var stdout = new StringWriter();
            var stderr = new StringWriter();
            var code = await SelfUpdateCommand.ExecuteAsync(
                ["--yes"],
                stdout,
                stderr,
                httpHandler: handler,
                currentVersionOverride: "1.0.0",
                targetExecutablePathOverride: targetExe,
                targetRidOverride: "linux-x64");

            Assert.Equal(0, code);
            Assert.Equal(string.Empty, stderr.ToString());
            Assert.Equal("NEW-LINUX-BINARY-v1.1.0", await File.ReadAllTextAsync(targetExe));
            Assert.Equal("NEW-LIBSQLITE-v1.1.0", await File.ReadAllTextAsync(Path.Combine(installDir, "libe_sqlite3.so")));
            Assert.Equal("NEW-ONNX-SO-v1.1.0", await File.ReadAllTextAsync(Path.Combine(installDir, "libonnxruntime.so")));
            Assert.Equal("""{"New":true}""", await File.ReadAllTextAsync(Path.Combine(installDir, "appsettings.json")));
            Assert.Equal("<html>v1.1.0</html>", await File.ReadAllTextAsync(Path.Combine(installDir, "wwwroot", "index.html")));
            Assert.Equal("new-chunk", await File.ReadAllTextAsync(Path.Combine(installDir, "wwwroot", "_app", "immutable", "chunks", "fresh.v2.js")));
            Assert.Equal("-- new 001", await File.ReadAllTextAsync(Path.Combine(installDir, "db", "migrations", "001_init_control_plane.sql")));
            Assert.Equal("-- new 002", await File.ReadAllTextAsync(Path.Combine(installDir, "db", "migrations", "002_init_sqlite_store.sql")));

            // Obsolete previous-manifest file pruned; user files preserved
            Assert.False(File.Exists(Path.Combine(installDir, "wwwroot", "_app", "immutable", "chunks", "stale.v1.js")));
            Assert.Equal("""{"UserOwned":true}""", await File.ReadAllTextAsync(userConfig));
            Assert.Equal("SQLITE-USER-BYTES", await File.ReadAllTextAsync(userDb));

            // Manifest updated cleanly
            var manifestFiles = await SelfUpdateCommand.ReadBundleManifestFilesAsync(
                Path.Combine(installDir, SelfUpdateCommand.BundleManifestFileName),
                CancellationToken.None);
            Assert.NotNull(manifestFiles);
            Assert.Contains("libe_sqlite3.so", manifestFiles);
            Assert.Contains("wwwroot/_app/immutable/chunks/fresh.v2.js", manifestFiles);
            Assert.DoesNotContain("wwwroot/_app/immutable/chunks/stale.v1.js", manifestFiles);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ArchiveExtraction_FailsClosedOnMissingMigrationsMissingBinaryTraversalAndReservedEntries()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"vaultra-extract-guards-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            // 1. Missing db/migrations/*.sql in zip -> rejected fail-closed
            var zipNoMig = Path.Combine(tempDir, "no-mig.zip");
            await File.WriteAllBytesAsync(zipNoMig, BuildZipArchive(("vaultra.exe", Encoding.UTF8.GetBytes("bin"))));
            var resNoMig = await SelfUpdateCommand.ExtractReleaseAssetsFromZipAsync(
                zipNoMig, "vaultra.exe", Path.Combine(tempDir, "s1"), CancellationToken.None);
            Assert.False(resNoMig.Success);
            Assert.Contains("db/migrations/*.sql", resNoMig.Error);

            // 2. Zip-Slip traversal entry -> rejected fail-closed
            var zipSlip = Path.Combine(tempDir, "slip.zip");
            await File.WriteAllBytesAsync(zipSlip, BuildZipArchive(
                ("vaultra.exe", Encoding.UTF8.GetBytes("bin")),
                ("db/migrations/001_init.sql", Encoding.UTF8.GetBytes("SELECT 1;")),
                ("../escape.txt", Encoding.UTF8.GetBytes("evil"))));
            var resZipSlip = await SelfUpdateCommand.ExtractReleaseAssetsFromZipAsync(
                zipSlip, "vaultra.exe", Path.Combine(tempDir, "s2"), CancellationToken.None);
            Assert.False(resZipSlip.Success);
            Assert.Contains("Zip-Slip", resZipSlip.Error);

            // 3. Reserved manifest entry inside archive -> rejected fail-closed
            var zipReserved = Path.Combine(tempDir, "reserved.zip");
            await File.WriteAllBytesAsync(zipReserved, BuildZipArchive(
                ("vaultra.exe", Encoding.UTF8.GetBytes("bin")),
                ("db/migrations/001_init.sql", Encoding.UTF8.GetBytes("SELECT 1;")),
                (SelfUpdateCommand.BundleManifestFileName, Encoding.UTF8.GetBytes("{}"))));
            var resReserved = await SelfUpdateCommand.ExtractReleaseAssetsFromZipAsync(
                zipReserved, "vaultra.exe", Path.Combine(tempDir, "s3"), CancellationToken.None);
            Assert.False(resReserved.Success);
            Assert.Contains("reserved", resReserved.Error, StringComparison.OrdinalIgnoreCase);

            // 4. Tar.gz missing migrations -> rejected fail-closed
            var tarNoMig = Path.Combine(tempDir, "no-mig.tar.gz");
            await File.WriteAllBytesAsync(tarNoMig, BuildTarGzArchive(("vaultra", Encoding.UTF8.GetBytes("bin"))));
            var resTarNoMig = await SelfUpdateCommand.ExtractReleaseAssetsFromTarGzAsync(
                tarNoMig, "vaultra", Path.Combine(tempDir, "s4"), CancellationToken.None);
            Assert.False(resTarNoMig.Success);
            Assert.Contains("db/migrations/*.sql", resTarNoMig.Error);

            // 5. Tar.gz symlink entry -> rejected fail-closed
            var tarSymlink = Path.Combine(tempDir, "symlink.tar.gz");
            using (var ms = new MemoryStream())
            {
                using (var gzip = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
                using (var tar = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: true))
                {
                    tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "vaultra")
                    {
                        DataStream = new MemoryStream(Encoding.UTF8.GetBytes("bin"))
                    });
                    tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, "db/migrations/001_init.sql")
                    {
                        DataStream = new MemoryStream(Encoding.UTF8.GetBytes("SELECT 1;"))
                    });
                    tar.WriteEntry(new PaxTarEntry(TarEntryType.SymbolicLink, "wwwroot/evil-link")
                    {
                        LinkName = "/etc/passwd"
                    });
                }

                await File.WriteAllBytesAsync(tarSymlink, ms.ToArray());
            }

            var resTarSymlink = await SelfUpdateCommand.ExtractReleaseAssetsFromTarGzAsync(
                tarSymlink, "vaultra", Path.Combine(tempDir, "s5"), CancellationToken.None);
            Assert.False(resTarSymlink.Success);
            Assert.Contains("symbolic link", resTarSymlink.Error, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ArchiveExtraction_SkipsRootDotDirectoryEntriesAndRejectsNonDirDotAndNestedDot()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"vaultra-tar-rootdot-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            // 1. .tar.gz with leading root directory entry "." (exact GNU/BSD tar -C dir . layout) -> succeeds cleanly!
            var tarBareDot = Path.Combine(tempDir, "root-dot.tar.gz");
            await File.WriteAllBytesAsync(
                tarBareDot,
                BuildTarGzWithCustomEntries(
                    (TarEntryType.Directory, ".", null),
                    (TarEntryType.Directory, "./db", null),
                    (TarEntryType.Directory, "./db/migrations", null),
                    (TarEntryType.RegularFile, "./vaultra", Encoding.UTF8.GetBytes("LINUX-BIN")),
                    (TarEntryType.RegularFile, "./db/migrations/001_init.sql", Encoding.UTF8.GetBytes("SELECT 1;"))));
            var stageBareDot = Path.Combine(tempDir, "stage-bare-dot");
            var resBareDot = await SelfUpdateCommand.ExtractReleaseAssetsFromTarGzAsync(
                tarBareDot, "vaultra", stageBareDot, CancellationToken.None);
            Assert.True(resBareDot.Success, resBareDot.Error);
            Assert.Equal("LINUX-BIN", await File.ReadAllTextAsync(Path.Combine(stageBareDot, "vaultra")));
            Assert.Equal("SELECT 1;", await File.ReadAllTextAsync(Path.Combine(stageBareDot, "db", "migrations", "001_init.sql")));

            // 2. .tar.gz with leading root directory entry "./" -> succeeds cleanly!
            var tarDotSlash = Path.Combine(tempDir, "root-dotslash.tar.gz");
            await File.WriteAllBytesAsync(
                tarDotSlash,
                BuildTarGzWithCustomEntries(
                    (TarEntryType.Directory, "./", null),
                    (TarEntryType.RegularFile, "./vaultra", Encoding.UTF8.GetBytes("LINUX-BIN-2")),
                    (TarEntryType.RegularFile, "./db/migrations/001_init.sql", Encoding.UTF8.GetBytes("SELECT 2;"))));
            var stageDotSlash = Path.Combine(tempDir, "stage-dotslash");
            var resDotSlash = await SelfUpdateCommand.ExtractReleaseAssetsFromTarGzAsync(
                tarDotSlash, "vaultra", stageDotSlash, CancellationToken.None);
            Assert.True(resDotSlash.Success, resDotSlash.Error);
            Assert.Equal("LINUX-BIN-2", await File.ReadAllTextAsync(Path.Combine(stageDotSlash, "vaultra")));

            // 3. .tar.gz with NON-directory regular file named "." or "./" -> strictly rejected fail-closed!
            var tarFileDot = Path.Combine(tempDir, "file-dot.tar.gz");
            await File.WriteAllBytesAsync(
                tarFileDot,
                BuildTarGzWithCustomEntries(
                    (TarEntryType.RegularFile, ".", Encoding.UTF8.GetBytes("evil")),
                    (TarEntryType.RegularFile, "vaultra", Encoding.UTF8.GetBytes("bin")),
                    (TarEntryType.RegularFile, "db/migrations/001_init.sql", Encoding.UTF8.GetBytes("SELECT 1;"))));
            var resFileDot = await SelfUpdateCommand.ExtractReleaseAssetsFromTarGzAsync(
                tarFileDot, "vaultra", Path.Combine(tempDir, "stage-file-dot"), CancellationToken.None);
            Assert.False(resFileDot.Success);

            var tarFileDotSlash = Path.Combine(tempDir, "file-dotslash.tar.gz");
            await File.WriteAllBytesAsync(
                tarFileDotSlash,
                BuildTarGzWithCustomEntries(
                    (TarEntryType.RegularFile, "./", Encoding.UTF8.GetBytes("evil")),
                    (TarEntryType.RegularFile, "vaultra", Encoding.UTF8.GetBytes("bin")),
                    (TarEntryType.RegularFile, "db/migrations/001_init.sql", Encoding.UTF8.GetBytes("SELECT 1;"))));
            var resFileDotSlash = await SelfUpdateCommand.ExtractReleaseAssetsFromTarGzAsync(
                tarFileDotSlash, "vaultra", Path.Combine(tempDir, "stage-file-dotslash"), CancellationToken.None);
            Assert.False(resFileDotSlash.Success);

            // 4. .tar.gz with nested "db/./migrations/001.sql" -> strictly rejected fail-closed!
            var tarNestedDot = Path.Combine(tempDir, "nested-dot.tar.gz");
            await File.WriteAllBytesAsync(
                tarNestedDot,
                BuildTarGzWithCustomEntries(
                    (TarEntryType.RegularFile, "vaultra", Encoding.UTF8.GetBytes("bin")),
                    (TarEntryType.RegularFile, "db/./migrations/001.sql", Encoding.UTF8.GetBytes("SELECT 1;"))));
            var resNestedDot = await SelfUpdateCommand.ExtractReleaseAssetsFromTarGzAsync(
                tarNestedDot, "vaultra", Path.Combine(tempDir, "stage-nested-dot"), CancellationToken.None);
            Assert.False(resNestedDot.Success);

            // 5. .zip parity: root "./" directory entry allowed; non-dir "." and nested "db/./migrations/001.sql" rejected!
            var zipDotDir = Path.Combine(tempDir, "root-dot.zip");
            await File.WriteAllBytesAsync(
                zipDotDir,
                BuildZipArchive(
                    ("./", []),
                    ("./vaultra.exe", Encoding.UTF8.GetBytes("WIN-BIN")),
                    ("./db/migrations/001_init.sql", Encoding.UTF8.GetBytes("SELECT 1;"))));
            var stageZipDot = Path.Combine(tempDir, "stage-zip-dot");
            var resZipDot = await SelfUpdateCommand.ExtractReleaseAssetsFromZipAsync(
                zipDotDir, "vaultra.exe", stageZipDot, CancellationToken.None);
            Assert.True(resZipDot.Success, resZipDot.Error);
            Assert.Equal("WIN-BIN", await File.ReadAllTextAsync(Path.Combine(stageZipDot, "vaultra.exe")));

            var zipFileDot = Path.Combine(tempDir, "file-dot.zip");
            await File.WriteAllBytesAsync(
                zipFileDot,
                BuildZipArchive(
                    (".", Encoding.UTF8.GetBytes("evil")),
                    ("vaultra.exe", Encoding.UTF8.GetBytes("WIN-BIN")),
                    ("db/migrations/001_init.sql", Encoding.UTF8.GetBytes("SELECT 1;"))));
            var resZipFileDot = await SelfUpdateCommand.ExtractReleaseAssetsFromZipAsync(
                zipFileDot, "vaultra.exe", Path.Combine(tempDir, "stage-zip-file-dot"), CancellationToken.None);
            Assert.False(resZipFileDot.Success);

            var zipNestedDot = Path.Combine(tempDir, "nested-dot.zip");
            await File.WriteAllBytesAsync(
                zipNestedDot,
                BuildZipArchive(
                    ("vaultra.exe", Encoding.UTF8.GetBytes("WIN-BIN")),
                    ("db/./migrations/001.sql", Encoding.UTF8.GetBytes("SELECT 1;"))));
            var resZipNestedDot = await SelfUpdateCommand.ExtractReleaseAssetsFromZipAsync(
                zipNestedDot, "vaultra.exe", Path.Combine(tempDir, "stage-zip-nested-dot"), CancellationToken.None);
            Assert.False(resZipNestedDot.Success);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SqlScriptRunner_ResolvesBaseDirectoryMigrationsAndFallsBackToEmbeddedResource()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"vaultra-migrations-resolve-{Guid.NewGuid():N}");
        var migrationsDir = Path.Combine(tempDir, "db", "migrations");
        Directory.CreateDirectory(migrationsDir);

        try
        {
            var customSql = "-- custom base-directory migration\nSELECT 1;";
            await File.WriteAllTextAsync(Path.Combine(migrationsDir, DbFirstSchemaInitializer.MigrationFileName), customSql);

            Assert.Equal(Path.GetFullPath(migrationsDir), SqlScriptRunner.ResolveMigrationsDirectory(tempDir));
            var loadedFromDisk = await SqlScriptRunner.LoadSchemaScriptAsync(
                typeof(DbFirstSchemaInitializer).Assembly,
                DbFirstSchemaInitializer.EmbeddedSqlResourceName,
                DbFirstSchemaInitializer.MigrationFileName,
                CancellationToken.None,
                baseDirectoryOverride: tempDir);
            Assert.Equal(customSql, loadedFromDisk);

            // Traversal filenames are rejected safely and fall back to embedded resource
            Assert.Null(SqlScriptRunner.ResolveMigrationFilePath("../escape.sql", tempDir));

            // When db/migrations is absent in baseDirectory, embedded SQL fallback succeeds regardless of CWD
            var emptyBaseDir = Path.Combine(tempDir, "no-migrations");
            Directory.CreateDirectory(emptyBaseDir);
            Assert.Null(SqlScriptRunner.ResolveMigrationsDirectory(emptyBaseDir));
            var loadedEmbedded = await SqlScriptRunner.LoadSchemaScriptAsync(
                typeof(DbFirstSchemaInitializer).Assembly,
                DbFirstSchemaInitializer.EmbeddedSqlResourceName,
                DbFirstSchemaInitializer.MigrationFileName,
                CancellationToken.None,
                baseDirectoryOverride: emptyBaseDir);
            Assert.Contains("CREATE TABLE IF NOT EXISTS app_settings", loadedEmbedded);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static byte[] BuildZipArchive(params (string Name, byte[] Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = archive.CreateEntry(name);
                using var stream = entry.Open();
                stream.Write(content, 0, content.Length);
            }
        }

        return ms.ToArray();
    }

    private static byte[] BuildTarGzArchive(params (string Name, byte[] Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var gzip = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        using (var tar = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach (var (name, content) in entries)
            {
                var entry = new PaxTarEntry(TarEntryType.RegularFile, name)
                {
                    DataStream = new MemoryStream(content)
                };
                tar.WriteEntry(entry);
            }
        }

        return ms.ToArray();
    }

    private static byte[] BuildTarGzWithCustomEntries(params (TarEntryType Type, string Name, byte[]? Content)[] entries)
    {
        using var ms = new MemoryStream();
        using (var gzip = new GZipStream(ms, CompressionLevel.Optimal, leaveOpen: true))
        using (var tar = new TarWriter(gzip, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach (var (type, name, content) in entries)
            {
                var entry = new PaxTarEntry(type, name);
                if (content is not null)
                {
                    entry.DataStream = new MemoryStream(content);
                }

                tar.WriteEntry(entry);
            }
        }

        return ms.ToArray();
    }
}
