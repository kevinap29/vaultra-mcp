using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Web;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using VaultraMcp.Core.Common;
using VaultraMcp.Core.Common.Security;
using VaultraMcp.Core.Data;
using VaultraMcp.Core.Data.Entities;
using VaultraMcp.Core.Infrastructure.Events;
using Xunit;

namespace VaultraMcp.Tests;

public sealed class VaultraTestWebAppFactory : WebApplicationFactory<Program>
{
    public const string TestPassphrase = "vaultra-owner-test-passphrase-2026!";
    public const string TestClientId = "vlt_client_test123456";
    public const string TestClientSecret = "vlt_sec_test+secret/value=99";
    public const string PublicOrigin = "https://vaultra.example.test";

    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), $"vaultra-web-tests-{Guid.NewGuid():N}");
    public string ControlDbPath => Path.Combine(_tempDir, "vaultra-control.db");
    public string StoreDbPath => Path.Combine(_tempDir, "vaultra-store.db");
    public string MirrorDir => Path.Combine(_tempDir, "obsidian-mirror");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        Directory.CreateDirectory(_tempDir);
        Directory.CreateDirectory(MirrorDir);
        var passphraseHash = CryptoTokenHelper.HashPassphrasePbkdf2(TestPassphrase, iterations: 10_000);

        builder.UseEnvironment("Testing");
        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["AllowedHosts"] = "*",
                ["Vaultra:PublicBaseUrl"] = PublicOrigin,
                ["Vaultra:TrustProxyHeaders"] = "false",
                ["Vaultra:TrustCloudflareHeaders"] = "false",
                ["Vaultra:ControlPlaneSqlitePath"] = ControlDbPath,
                ["Vaultra:Storage:Provider"] = VaultraConstants.StorageProviders.Sqlite,
                ["Vaultra:Storage:DefaultNamespace"] = "default",
                ["Vaultra:Storage:Sqlite:DbPath"] = StoreDbPath,
                ["Vaultra:Mirror:Obsidian:Enabled"] = "true",
                ["Vaultra:Mirror:Obsidian:TargetPath"] = MirrorDir,
                ["Vaultra:Mirror:Obsidian:Preset"] = "obsidian",
                ["Vaultra:Mirror:Obsidian:IncludeWikilinks"] = "true",
                ["Vaultra:Mirror:Obsidian:DeleteRemovedFiles"] = "true",
                ["Vaultra:Embedding:Provider"] = VaultraConstants.EmbeddingProviders.None,
                ["Vaultra:Auth:OwnerPassphraseHash"] = passphraseHash,
                ["Vaultra:Auth:BootstrapClientId"] = TestClientId,
                ["Vaultra:Auth:BootstrapClientSecret"] = TestClientSecret,
                ["Vaultra:Auth:TokenPrefix"] = "vlt_live_",
                ["Vaultra:Auth:AcceptedPatPrefixes:0"] = "vlt_live_",
                ["Vaultra:Auth:AcceptedPatPrefixes:1"] = "cmm_live_"
            });
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_tempDir))
            {
                Directory.Delete(_tempDir, recursive: true);
            }
        }
        catch
        {
        }
    }
}

public sealed class HttpServerAndOAuth21Tests
{
    [Fact]
    public async Task HealthDiscoverySecurityHeadersAndApiNotFound_EnforceAllInvariants()
    {
        using var factory = new VaultraTestWebAppFactory();
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

        // 1. /healthz
        var healthResp = await client.GetAsync("/healthz");
        Assert.Equal(HttpStatusCode.OK, healthResp.StatusCode);
        var healthJson = await healthResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("ok", healthJson.GetProperty("status").GetString());
        Assert.Equal(VaultraVersion.Current, healthJson.GetProperty("version").GetString());
        Assert.Equal("sqlite", healthJson.GetProperty("storageProvider").GetString());
        Assert.True(healthJson.GetProperty("storageHealthy").GetBoolean());
        Assert.True(healthJson.GetProperty("mirrorEnabled").GetBoolean());

        // 1b. Unauthenticated /admin/api/auth/me exposes live appVersion for LoginGate and Cache-Control: no-store
        var anonMeResp = await client.GetAsync("/admin/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, anonMeResp.StatusCode);
        Assert.Contains("no-store", anonMeResp.Headers.CacheControl?.ToString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        var anonMe = await anonMeResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(anonMe.GetProperty("authenticated").GetBoolean());
        Assert.Equal(VaultraVersion.Current, anonMe.GetProperty("appVersion").GetString());

        // 2. Dual RFC 9728 + RFC 8414
        foreach (var path in new[] { "/.well-known/oauth-protected-resource", "/.well-known/oauth-protected-resource/mcp" })
        {
            var resp = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
            var json = await resp.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal($"{VaultraTestWebAppFactory.PublicOrigin}/mcp", json.GetProperty("resource").GetString());
            Assert.Equal(VaultraTestWebAppFactory.PublicOrigin, json.GetProperty("authorization_servers")[0].GetString());
            Assert.Equal("default-src 'none'; frame-ancestors 'none'", resp.Headers.GetValues("Content-Security-Policy").Single());
        }

        var asResp = await client.GetAsync("/.well-known/oauth-authorization-server");
        Assert.Equal(HttpStatusCode.OK, asResp.StatusCode);
        var asJson = await asResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal($"{VaultraTestWebAppFactory.PublicOrigin}/oauth/authorize", asJson.GetProperty("authorization_endpoint").GetString());
        Assert.Equal($"{VaultraTestWebAppFactory.PublicOrigin}/oauth/token", asJson.GetProperty("token_endpoint").GetString());
        Assert.Equal($"{VaultraTestWebAppFactory.PublicOrigin}/oauth/revoke", asJson.GetProperty("revocation_endpoint").GetString());

        // 3. Unauthenticated /mcp returns 401 + WWW-Authenticate resource_metadata
        var mcpUnauth = await client.PostAsJsonAsync("/mcp", new { jsonrpc = "2.0", id = 1, method = "tools/list" });
        Assert.Equal(HttpStatusCode.Unauthorized, mcpUnauth.StatusCode);
        Assert.Contains(
            $"resource_metadata=\"{VaultraTestWebAppFactory.PublicOrigin}/.well-known/oauth-protected-resource\"",
            mcpUnauth.Headers.WwwAuthenticate.ToString());

        // 4. Dashboard HTML receives dynamic SHA-256 CSP (no script unsafe-inline) & baseline security headers
        var dashResp = await client.GetAsync("/dashboard");
        Assert.Equal(HttpStatusCode.OK, dashResp.StatusCode);
        Assert.Equal("DENY", dashResp.Headers.GetValues("X-Frame-Options").Single());
        Assert.Equal("nosniff", dashResp.Headers.GetValues("X-Content-Type-Options").Single());
        var dashCsp = dashResp.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("script-src 'self'", dashCsp);
        Assert.DoesNotContain("script-src 'self' 'unsafe-inline'", dashCsp);
        Assert.Contains("frame-ancestors 'none'", dashCsp);

        // 5. Unknown API route returns JSON 404 (NEVER SPA HTML) + strict API CSP
        var missingApi = await client.GetAsync("/admin/api/nonexistent-endpoint");
        Assert.Equal(HttpStatusCode.NotFound, missingApi.StatusCode);
        Assert.Equal("default-src 'none'; frame-ancestors 'none'", missingApi.Headers.GetValues("Content-Security-Policy").Single());
        var errBody = await missingApi.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(VaultraConstants.ErrorCodes.NotFound, errBody.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task OAuth21_FullPkceFlowBasicAndPostRotationReplayRevokeAndCsrfGuardsWork()
    {
        using var factory = new VaultraTestWebAppFactory();
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        const string verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
        const string challenge = "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM";
        const string redirectUri = "https://gemini.google.com/app/oauth/callback";
        const string state = "vlt-state-42";

        // 1. GET /oauth/authorize with empty scope -> normalizes to mcp:tools, Referrer-Policy: same-origin, Vaultra SVG, SameSite=Strict cookie
        var authUrl =
            $"/oauth/authorize?response_type=code&client_id={Uri.EscapeDataString(VaultraTestWebAppFactory.TestClientId)}" +
            $"&redirect_uri={Uri.EscapeDataString(redirectUri)}&code_challenge={challenge}&code_challenge_method=S256&state={state}";
        var authPage = await client.GetAsync(authUrl);
        Assert.Equal(HttpStatusCode.OK, authPage.StatusCode);
        Assert.Equal("same-origin", authPage.Headers.GetValues("Referrer-Policy").Single());
        var consentCsp = authPage.Headers.GetValues("Content-Security-Policy").Single();
        Assert.Contains("base-uri 'self'", consentCsp);
        Assert.Contains("form-action 'self'", consentCsp);
        var pollCookies = authPage.Headers.GetValues("Set-Cookie").ToArray();
        Assert.Contains(pollCookies, c => c.Contains("vlt_oauth_poll=", StringComparison.Ordinal) &&
                                          c.Contains("samesite=strict", StringComparison.OrdinalIgnoreCase) &&
                                          c.Contains("httponly", StringComparison.OrdinalIgnoreCase));

        var html = await authPage.Content.ReadAsStringAsync();
        Assert.Contains("Authorize Vaultra MCP", html);
        Assert.Contains("mcp:tools", html);
        Assert.Contains("<svg", html);
        var reqId = ExtractReqId(html);
        Assert.False(string.IsNullOrWhiteSpace(reqId));

        // 2. Cross-origin POST /oauth/authorize rejected 403
        using (var crossReq = new HttpRequestMessage(HttpMethod.Post, "/oauth/authorize")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["req_id"] = reqId,
                ["decision"] = "approve",
                ["passphrase"] = VaultraTestWebAppFactory.TestPassphrase
            })
        })
        {
            crossReq.Headers.Add("Origin", "https://evil.example");
            var crossResp = await client.SendAsync(crossReq);
            Assert.Equal(HttpStatusCode.Forbidden, crossResp.StatusCode);
        }

        // 3. Same-origin POST /oauth/authorize approves and redirects with vlt_code_*
        using var approveReq = new HttpRequestMessage(HttpMethod.Post, "/oauth/authorize")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["req_id"] = reqId,
                ["decision"] = "approve",
                ["passphrase"] = VaultraTestWebAppFactory.TestPassphrase
            })
        };
        approveReq.Headers.Add("Origin", VaultraTestWebAppFactory.PublicOrigin);
        approveReq.Headers.Add("Sec-Fetch-Site", "same-origin");
        var approveResp = await client.SendAsync(approveReq);
        Assert.Equal(HttpStatusCode.Redirect, approveResp.StatusCode);

        var query = HttpUtility.ParseQueryString(approveResp.Headers.Location!.Query);
        var code = query["code"]!;
        Assert.StartsWith("vlt_code_", code);
        Assert.Equal(state, query["state"]);

        // 4. Exchange code using client_secret_basic with URL-encoded special chars (+, /, =)
        var basicRaw = $"{Uri.EscapeDataString(VaultraTestWebAppFactory.TestClientId)}:{Uri.EscapeDataString(VaultraTestWebAppFactory.TestClientSecret)}";
        var basicHeader = Convert.ToBase64String(Encoding.UTF8.GetBytes(basicRaw));

        using var tokenReq = new HttpRequestMessage(HttpMethod.Post, "/oauth/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = redirectUri,
                ["code_verifier"] = verifier
            })
        };
        tokenReq.Headers.Authorization = new AuthenticationHeaderValue("Basic", basicHeader);
        var tokenResp = await client.SendAsync(tokenReq);
        Assert.Equal(HttpStatusCode.OK, tokenResp.StatusCode);
        var tokenJson = await tokenResp.Content.ReadFromJsonAsync<JsonElement>();
        var accessToken1 = tokenJson.GetProperty("access_token").GetString()!;
        var refreshToken1 = tokenJson.GetProperty("refresh_token").GetString()!;
        Assert.StartsWith("vlt_at_", accessToken1);
        Assert.StartsWith("vlt_rt_", refreshToken1);

        // 5. Use OAuth vlt_at_* access token to call /mcp memory_status!
        var mcpStatus = await CallMcpToolAsync(client, accessToken1, "memory_status", new { });
        Assert.False(mcpStatus.TryGetProperty("isError", out var err) && err.GetBoolean());

        // 6. Rotate refresh token via client_secret_post
        var refreshResp = await client.PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = VaultraTestWebAppFactory.TestClientId,
            ["client_secret"] = VaultraTestWebAppFactory.TestClientSecret,
            ["refresh_token"] = refreshToken1
        }));
        Assert.Equal(HttpStatusCode.OK, refreshResp.StatusCode);
        var refreshToken2 = (await refreshResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("refresh_token").GetString()!;
        Assert.NotEqual(refreshToken1, refreshToken2);

        // 7. Replay rotated refreshToken1 -> revokes entire family (including refreshToken2 & accessToken1)
        var replayResp = await client.PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = VaultraTestWebAppFactory.TestClientId,
            ["client_secret"] = VaultraTestWebAppFactory.TestClientSecret,
            ["refresh_token"] = refreshToken1
        }));
        Assert.Equal(HttpStatusCode.BadRequest, replayResp.StatusCode);

        var afterReplay = await client.PostAsync("/oauth/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["client_id"] = VaultraTestWebAppFactory.TestClientId,
            ["client_secret"] = VaultraTestWebAppFactory.TestClientSecret,
            ["refresh_token"] = refreshToken2
        }));
        Assert.Equal(HttpStatusCode.BadRequest, afterReplay.StatusCode);

        // 8. RFC 7009 revoke endpoint
        var revokeResp = await client.PostAsync("/oauth/revoke", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = VaultraTestWebAppFactory.TestClientId,
            ["client_secret"] = VaultraTestWebAppFactory.TestClientSecret,
            ["token"] = accessToken1
        }));
        Assert.Equal(HttpStatusCode.OK, revokeResp.StatusCode);
    }

    [Fact]
    public async Task OAuth21_DashboardLiveApprovalAndConcurrentPollRace_MintsExactlyOneAuthCode()
    {
        using var factory = new VaultraTestWebAppFactory();
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            HandleCookies = true
        });

        const string challenge = "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM";
        const string redirectUri = "https://gemini.google.com/app/oauth/callback";
        var authUrl =
            $"/oauth/authorize?response_type=code&client_id={Uri.EscapeDataString(VaultraTestWebAppFactory.TestClientId)}" +
            $"&redirect_uri={Uri.EscapeDataString(redirectUri)}&code_challenge={challenge}&code_challenge_method=S256&state=race";

        var authPage = await client.GetAsync(authUrl);
        Assert.Equal(HttpStatusCode.OK, authPage.StatusCode);
        var reqId = ExtractReqId(await authPage.Content.ReadAsStringAsync());

        var loginResp = await SendSameOriginJsonAsync(
            client,
            HttpMethod.Post,
            "/admin/api/auth/login",
            new { passphrase = VaultraTestWebAppFactory.TestPassphrase });
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);

        var approveApi = await SendSameOriginJsonAsync(
            client,
            HttpMethod.Post,
            $"/admin/api/oauth/requests/{reqId}/approve",
            new { reason = "Live Dashboard test" });
        Assert.Equal(HttpStatusCode.OK, approveApi.StatusCode);

        // Fire 5 concurrent polls — SQLite BEGIN IMMEDIATE must serialize code minting to strictly 1 code
        var responses = await Task.WhenAll(Enumerable.Range(0, 5)
            .Select(_ => client.GetAsync($"/oauth/authorize/{reqId}/status")));

        var statuses = new List<string>();
        foreach (var r in responses)
        {
            Assert.Equal(HttpStatusCode.OK, r.StatusCode);
            var json = await r.Content.ReadFromJsonAsync<JsonElement>();
            statuses.Add(json.GetProperty("status").GetString()!);
        }

        Assert.Equal(1, statuses.Count(s => s == "approved"));
        Assert.Equal(4, statuses.Count(s => s == "consumed"));
    }

    [Fact]
    public async Task AdminApi_McpPatAndLegacyCmmPrefix_SseAndMirrorSync_WorkEndToEnd()
    {
        using var factory = new VaultraTestWebAppFactory();
        var client = factory.CreateClient(new WebApplicationFactoryClientOptions { HandleCookies = true });

        // 1. Unauthenticated overview returns 401
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/admin/api/overview")).StatusCode);

        // 2. Login + SameSite=Strict cookie + Cache-Control: no-store + /auth/me
        var loginResp = await SendSameOriginJsonAsync(
            client,
            HttpMethod.Post,
            "/admin/api/auth/login",
            new { passphrase = VaultraTestWebAppFactory.TestPassphrase });
        Assert.Equal(HttpStatusCode.OK, loginResp.StatusCode);
        Assert.Contains("no-store", loginResp.Headers.CacheControl?.ToString() ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(loginResp.Headers.GetValues("Set-Cookie"), c =>
            c.Contains("vlt_admin_session=", StringComparison.Ordinal) &&
            c.Contains("samesite=strict", StringComparison.OrdinalIgnoreCase));

        var me = await client.GetFromJsonAsync<JsonElement>("/admin/api/auth/me");
        Assert.True(me.GetProperty("authenticated").GetBoolean());
        Assert.Equal(VaultraVersion.Current, me.GetProperty("appVersion").GetString());

        // 3. Cross-origin Admin mutation rejected 403
        using (var csrfReq = new HttpRequestMessage(HttpMethod.Put, "/admin/api/settings/remote-delete")
        {
            Content = JsonContent.Create(new { allowRemoteDelete = true })
        })
        {
            csrfReq.Headers.Add("Sec-Fetch-Site", "cross-site");
            Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(csrfReq)).StatusCode);
        }

        // 4. Create memory via Admin API -> triggers mirror write automatically!
        var createMemResp = await SendSameOriginJsonAsync(client, HttpMethod.Post, "/admin/api/memories", new
        {
            @namespace = "default",
            collection = "default",
            content = "Vaultra Admin API stores records cleanly into SQLite and mirrors to Obsidian.",
            category = "decision",
            repoName = "vaultra",
            subdir = ".",
            tags = new[] { "admin", "mirror" },
            topicKey = "admin-mirror-e2e",
            links = new[] { "OverviewTab" }
        });
        Assert.Equal(HttpStatusCode.Created, createMemResp.StatusCode);
        var createdMem = await createMemResp.Content.ReadFromJsonAsync<JsonElement>();
        var createdId = createdMem.GetProperty("pointId").GetString()!;
        Assert.Equal("sqlite", createdMem.GetProperty("provider").GetString());
        Assert.Single(Directory.GetFiles(factory.MirrorDir, "*.md"));

        // 5. Verify /overview, /namespaces, /collections alias, /providers, /setup/snippets, /oauth/connector
        var overview = await client.GetFromJsonAsync<JsonElement>("/admin/api/overview");
        Assert.Equal("sqlite", overview.GetProperty("storageProvider").GetString());
        Assert.Equal(VaultraVersion.Current, overview.GetProperty("appVersion").GetString());
        Assert.True(overview.GetProperty("storageHealthy").GetBoolean());
        Assert.Equal(1, overview.GetProperty("primaryNamespaceCount").GetInt64());
        Assert.True(overview.GetProperty("mirror").GetProperty("enabled").GetBoolean());

        var nsList = await client.GetFromJsonAsync<JsonElement>("/admin/api/namespaces");
        var colAliasList = await client.GetFromJsonAsync<JsonElement>("/admin/api/collections");
        Assert.Equal(nsList.GetArrayLength(), colAliasList.GetArrayLength());
        Assert.Equal("default", nsList[0].GetProperty("name").GetString());

        var providers = await client.GetFromJsonAsync<JsonElement>("/admin/api/providers");
        Assert.Equal("sqlite", providers.GetProperty("storage").GetProperty("providerId").GetString());
        Assert.Equal(VaultraVersion.Current, providers.GetProperty("appVersion").GetString());
        Assert.Equal(5, providers.GetProperty("embeddingPresets").GetArrayLength());

        var syncResp = await SendSameOriginJsonAsync(client, HttpMethod.Post, "/admin/api/providers/mirror/sync", new { @namespace = "default" });
        Assert.Equal(HttpStatusCode.OK, syncResp.StatusCode);
        var syncJson = await syncResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(1, syncJson.GetProperty("skippedCount").GetInt32());

        var snippets = await client.GetFromJsonAsync<JsonElement>("/admin/api/setup/snippets");
        var claudeSnippet = snippets.GetProperty("claudeDesktopStdio").GetString();
        var cursorSnippet = snippets.GetProperty("cursorStdio").GetString();
        var composeSnippet = snippets.GetProperty("dockerCompose").GetString();
        Assert.Contains("\"command\": \"vaultra\"", claudeSnippet);
        Assert.Contains("\"command\": \"vaultra\"", cursorSnippet);
        Assert.Contains($"{VaultraTestWebAppFactory.PublicOrigin}/mcp", snippets.GetProperty("mcpUrl").GetString());
        Assert.Contains("ghcr.io/kevinap29/vaultra:latest", composeSnippet);
        Assert.Contains("  vaultra:", composeSnippet);

        var connector = await client.GetFromJsonAsync<JsonElement>("/admin/api/oauth/connector");
        Assert.Equal(VaultraTestWebAppFactory.TestClientId, connector.GetProperty("clientId").GetString());
        Assert.Equal("vlt_live_", connector.GetProperty("tokenPrefix").GetString());

        // 6. Rotate OAuth secret (grace_10m)
        var rotateResp = await SendSameOriginJsonAsync(client, HttpMethod.Post, "/admin/api/oauth/rotate-secret", new { mode = "grace_10m" });
        Assert.Equal(HttpStatusCode.OK, rotateResp.StatusCode);
        var rotateJson = await rotateResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.StartsWith("vlt_sec_", rotateJson.GetProperty("newClientSecret").GetString());

        // 7. Create native Static PAT (vlt_live_*) AND test opt-in legacy PAT (cmm_live_*) on /mcp!
        var patResp = await SendSameOriginJsonAsync(client, HttpMethod.Post, "/admin/api/tokens/pat", new { label = "CLI Agent", expiresInDays = 30 });
        Assert.Equal(HttpStatusCode.Created, patResp.StatusCode);
        var patJson = await patResp.Content.ReadFromJsonAsync<JsonElement>();
        var vltPat = patJson.GetProperty("plaintextToken").GetString()!;
        Assert.StartsWith("vlt_live_", vltPat);

        // Seed a legacy cmm_live_* PAT directly into control plane DB to verify migration compatibility
        var legacyPat = CryptoTokenHelper.GenerateToken("cmm_live_", 24);
        var dbFactory = factory.Services.GetRequiredService<IDbContextFactory<ControlPlaneDbContext>>();
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            db.PersonalAccessTokens.Add(new PersonalAccessTokenEntity
            {
                Id = CryptoTokenHelper.GenerateShortId("pat"),
                Label = "Migrated Legacy CLI",
                TokenHash = CryptoTokenHelper.Sha256Hex(legacyPat),
                TokenFingerprint = CryptoTokenHelper.ComputeFingerprint(legacyPat),
                Scope = VaultraConstants.DefaultScope,
                CreatedUtc = DateTime.UtcNow
            });
            await db.SaveChangesAsync();
        }

        // Both vlt_live_* and cmm_live_* work cleanly against /mcp!
        var httpToolsList = await CallMcpMethodAsync(client, vltPat, "tools/list", new { });
        var httpTools = httpToolsList.GetProperty("tools").EnumerateArray().ToArray();
        Assert.Equal(9, httpTools.Length);
        var httpSearchTool = httpTools.Single(t => t.GetProperty("name").GetString() == "memory_search");
        Assert.Equal(
            new[] { "auto", "hybrid", "semantic", "lexical" },
            httpSearchTool.GetProperty("inputSchema").GetProperty("properties").GetProperty("search_mode").GetProperty("enum")
                .EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Equal("object", httpSearchTool.GetProperty("outputSchema").GetProperty("type").GetString());

        var searchWithVlt = await CallMcpToolAsync(client, vltPat, "memory_search", new { query = "mirrors to Obsidian" });
        var vltHitsText = searchWithVlt.GetProperty("content")[0].GetProperty("text").GetString()!;
        Assert.Contains(createdId, vltHitsText);
        Assert.Equal(createdId, searchWithVlt.GetProperty("structuredContent").GetProperty("hits")[0].GetProperty("point_id").GetString());

        var statusWithCmm = await CallMcpToolAsync(client, legacyPat, "memory_status", new { });
        Assert.False(statusWithCmm.TryGetProperty("isError", out var isErr) && isErr.GetBoolean());
        using var cmmStatusJson = JsonDocument.Parse(statusWithCmm.GetProperty("content")[0].GetProperty("text").GetString()!);
        Assert.Equal(VaultraVersion.Current, cmmStatusJson.RootElement.GetProperty("version").GetString());
        Assert.False(cmmStatusJson.RootElement.GetProperty("delete_enabled").GetBoolean());
        Assert.False(statusWithCmm.GetProperty("structuredContent").GetProperty("delete_enabled").GetBoolean());

        // 8. SecretGuard blocks secrets over /mcp
        var blocked = await CallMcpToolAsync(client, vltPat, "memory_store", new
        {
            content = "leaked token vlt_live_AbCdEf1234567890",
            category = "note"
        });
        Assert.True(blocked.GetProperty("isError").GetBoolean());
        Assert.Contains(VaultraConstants.ErrorCodes.SecretBlocked, blocked.GetProperty("content")[0].GetProperty("text").GetString());

        // 9. Toggle AllowRemoteDelete, preview & confirm forget over /mcp; unknown Admin DELETE returns 404 NOT_FOUND
        var missingDeleteResp = await SendSameOriginAsync(client, HttpMethod.Delete, "/admin/api/memories/00000000-0000-5000-8000-000000000099?namespace=default");
        Assert.Equal(HttpStatusCode.NotFound, missingDeleteResp.StatusCode);
        var missingDeleteJson = await missingDeleteResp.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(VaultraConstants.ErrorCodes.NotFound, missingDeleteJson.GetProperty("errorCode").GetString());

        Assert.Equal(HttpStatusCode.OK, (await SendSameOriginJsonAsync(client, HttpMethod.Put, "/admin/api/settings/remote-delete", new { allowRemoteDelete = true })).StatusCode);
        var forgetPreview = await CallMcpToolAsync(client, vltPat, "memory_forget", new { point_id = createdId, confirm = false });
        Assert.Contains("confirmation_required", forgetPreview.GetProperty("content")[0].GetProperty("text").GetString());

        var forgetConfirm = await CallMcpToolAsync(client, vltPat, "memory_forget", new { point_id = createdId, confirm = true });
        Assert.Contains("deleted", forgetConfirm.GetProperty("content")[0].GetProperty("text").GetString());

        // 10. Audit logs + SSE live stream
        var auditResp = await client.GetFromJsonAsync<JsonElement>("/admin/api/audit-logs?sort=newest&limit=20");
        Assert.True(auditResp.GetArrayLength() >= 4);

        using var sseCts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var sseReq = new HttpRequestMessage(HttpMethod.Get, "/admin/api/events");
        using var sseResp = await client.SendAsync(sseReq, HttpCompletionOption.ResponseHeadersRead, sseCts.Token);
        Assert.Equal(HttpStatusCode.OK, sseResp.StatusCode);
        await using var sseStream = await sseResp.Content.ReadAsStreamAsync(sseCts.Token);
        using var reader = new StreamReader(sseStream);
        var line1 = await reader.ReadLineAsync(sseCts.Token);
        var line2 = await reader.ReadLineAsync(sseCts.Token);
        Assert.Contains("retry:", line1);
        Assert.Equal("event: connected", line2);

        var hub = factory.Services.GetRequiredService<ISseEventBroadcaster>();
        hub.Publish(VaultraConstants.SseEvents.MirrorSynced, new { syncedCount = 1 });
        var sawMirrorEvent = false;
        for (var i = 0; i < 10; i++)
        {
            var l = await reader.ReadLineAsync(sseCts.Token);
            if (l == "event: mirror_synced")
            {
                sawMirrorEvent = true;
                break;
            }
        }

        Assert.True(sawMirrorEvent);
        sseCts.Cancel();
    }

    private static Task<JsonElement> CallMcpToolAsync(HttpClient client, string bearerToken, string toolName, object arguments) =>
        CallMcpMethodAsync(client, bearerToken, "tools/call", new { name = toolName, arguments });

    private static async Task<JsonElement> CallMcpMethodAsync(HttpClient client, string bearerToken, string method, object @params)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/mcp")
        {
            Content = JsonContent.Create(new
            {
                jsonrpc = "2.0",
                id = Random.Shared.Next(10, 99999),
                method,
                @params
            })
        };
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        var resp = await client.SendAsync(req);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);

        var raw = await resp.Content.ReadAsStringAsync();
        if (resp.Content.Headers.ContentType?.MediaType == "text/event-stream")
        {
            var dataLine = raw
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .First(l => l.StartsWith("data:", StringComparison.Ordinal))
                ["data:".Length..].Trim();
            return JsonDocument.Parse(dataLine).RootElement.GetProperty("result").Clone();
        }

        return JsonDocument.Parse(raw).RootElement.GetProperty("result").Clone();
    }

    internal static Task<HttpResponseMessage> SendSameOriginJsonAsync(
        HttpClient client,
        HttpMethod method,
        string requestUri,
        object? payload = null)
    {
        var req = new HttpRequestMessage(method, requestUri);
        req.Headers.Add("Origin", VaultraTestWebAppFactory.PublicOrigin);
        req.Headers.Add("Sec-Fetch-Site", "same-origin");
        if (payload is not null)
        {
            req.Content = JsonContent.Create(payload);
        }

        return client.SendAsync(req);
    }

    internal static Task<HttpResponseMessage> SendSameOriginAsync(
        HttpClient client,
        HttpMethod method,
        string requestUri) =>
        SendSameOriginJsonAsync(client, method, requestUri, payload: null);

    private static string ExtractReqId(string html)
    {
        const string marker = "name=\"req_id\" value=\"";
        var idx = html.IndexOf(marker, StringComparison.Ordinal);
        if (idx < 0) return string.Empty;
        var start = idx + marker.Length;
        var end = html.IndexOf('"', start);
        return end > start ? html[start..end] : string.Empty;
    }
}
