using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using VaultraMcp.Abstractions;
using VaultraMcp.Core.Common;
using VaultraMcp.Core.Common.Security;
using VaultraMcp.Core.Infrastructure.Auth;
using VaultraMcp.Core.Infrastructure.System;
using VaultraMcp.Providers.Qdrant;
using Xunit;

namespace VaultraMcp.Tests;

public sealed class QdrantAndSecurityTests
{
    [Fact]
    public void UuidV5_MatchesRfc4122AndCentralMemoryMcpParity()
    {
        var namespaceDns = new Guid("6ba7b810-9dad-11d1-80b4-00c04fd430c8");
        var actual = UuidV5Helper.Create(namespaceDns, "python.org");
        Assert.Equal(new Guid("886313e1-3b8a-5372-9b90-0c9aee199e5d"), actual);

        // Exact central-memory-mcp dedup rules
        var idTopic1 = UuidV5Helper.ComputeMemoryPointId("decision", "central-memory-mcp", ".", "Content v1", "oauth-port");
        var idTopic2 = UuidV5Helper.ComputeMemoryPointId("decision", "central-memory-mcp", ".", "Content v2 updated", "  oauth-port  ");
        Assert.Equal(idTopic1, idTopic2);

        var bp1 = UuidV5Helper.ComputeMemoryPointId("blueprint", "central-memory-mcp", ".", "Blueprint v1");
        var bp2 = UuidV5Helper.ComputeMemoryPointId("blueprint", "central-memory-mcp", ".", "Blueprint v2");
        Assert.Equal(bp1, bp2);

        var d1 = UuidV5Helper.ComputeMemoryPointId("decision", "central-memory-mcp", ".", "Decision A");
        var d2 = UuidV5Helper.ComputeMemoryPointId("decision", "central-memory-mcp", ".", "Decision B");
        Assert.NotEqual(d1, d2);
    }

    [Theory]
    [InlineData("token is ghp_1234567890abcdef1234567890", "github_token")]
    [InlineData("gitlab glpat-AbCdEf1234567890", "gitlab_token")]
    [InlineData("openai sk-proj-AbCdEf12345678901234567890", "openai_anthropic_key")]
    [InlineData("-----BEGIN RSA PRIVATE KEY-----\nabc", "private_key_block")]
    [InlineData("use vlt_live_AbCdEf1234567890 for CLI", "mcp_internal_token")]
    [InlineData("use cmm_live_AbCdEf1234567890 for legacy CLI", "mcp_internal_token")]
    [InlineData("use haspra_live_AbCdEf1234567890 for app", "mcp_internal_token")]
    [InlineData("gemini_api_key=supersecretvalue123", "inline_credential_assignment")]
    [InlineData("Authorization: Bearer eyJhbGciOiJIUzI1NiIsInR5cCI6IkpXVCJ9", "bearer_token_header")]
    public void SecretGuard_BlocksSensitivePayloads(string payload, string expectedRule)
    {
        var result = SecretGuard.Scan(payload);
        Assert.True(result.IsBlocked);
        Assert.Equal(expectedRule, result.RuleName);
    }

    [Fact]
    public void SecretGuard_AllowsCleanArchitectureNotes()
    {
        var result = SecretGuard.Scan(
            "Decision: Use SQLite Hybrid FTS5 + Vector RRF (k=60) or Qdrant legacy-qdrant-flat (384d Cosine) for Vaultra MCP.");
        Assert.False(result.IsBlocked);
    }

    [Fact]
    public void CryptoTokenHelper_VerifiesPkcePbkdf2AndRedactsTokens()
    {
        const string verifier = "dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk";
        const string challenge = "E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM";
        Assert.True(CryptoTokenHelper.VerifyPkceS256(verifier, challenge));
        Assert.False(CryptoTokenHelper.VerifyPkceS256(verifier + "x", challenge));

        var hash = CryptoTokenHelper.HashPassphrasePbkdf2("vaultra-owner-passphrase!", iterations: 50_000);
        Assert.True(CryptoTokenHelper.VerifyPassphrasePbkdf2("vaultra-owner-passphrase!", hash));
        Assert.False(CryptoTokenHelper.VerifyPassphrasePbkdf2("wrong", hash));

        var redacted = CryptoTokenHelper.RedactSecrets("Sent vlt_live_AbCdEf1234567890 and cmm_live_ZzYyXx9876543210");
        Assert.DoesNotContain("vlt_live_", redacted);
        Assert.DoesNotContain("cmm_live_", redacted);
    }

    [Theory]
    [InlineData("https://gemini.google.com/oauth/callback", true)]
    [InlineData("https://sub.gemini.google.com/oauth/callback", true)]
    [InlineData("http://127.0.0.1:8787/callback", true)]
    [InlineData("http://localhost:3000/oauth/cb", true)]
    [InlineData("https://evil.com/.google.com/cb", false)]
    [InlineData("https://attacker@gemini.google.com/cb", false)]
    [InlineData("https://gemini.google.com/callback#frag", false)]
    [InlineData("https://evil.com\\.google.com/cb", false)]
    [InlineData("https://gemini.google.com:8443/oauth/callback", false)]
    [InlineData("http://gemini.google.com/callback", false)]
    public void RedirectUriValidator_EnforcesStructuralAllowlist(string candidate, bool expectedAllowed)
    {
        string[] patterns =
        [
            "https://*.google.com/*",
            "https://*.googleusercontent.com/*",
            "http://127.0.0.1:*/*",
            "http://localhost:*/*"
        ];

        var actual = RedirectUriValidator.IsAllowed(candidate, patterns, out var parsed);
        Assert.Equal(expectedAllowed, actual);
        Assert.Equal(expectedAllowed, parsed is not null);
    }

    [Fact]
    public async Task QdrantMemoryStore_LegacyFlatProfileMaintainsCentralMemoryMcpParity()
    {
        var capturedRequests = new List<(HttpMethod Method, string Path, string? Body)>();
        var handler = new DelegateHttpMessageHandler(async (req, ct) =>
        {
            var body = req.Content is not null ? await req.Content.ReadAsStringAsync(ct) : null;
            capturedRequests.Add((req.Method, req.RequestUri!.PathAndQuery, body));

            if (req.Method == HttpMethod.Get && req.RequestUri.AbsolutePath == "/collections")
            {
                return JsonResponse("""{"result":{"collections":[{"name":"vps_memory"},{"name":"agent_hub_memory"}]}}""");
            }

            if (req.Method == HttpMethod.Get && req.RequestUri.AbsolutePath == "/collections/agent_hub_memory")
            {
                return JsonResponse("""
                    {
                      "result": {
                        "status": "green",
                        "points_count": 42,
                        "config": { "params": { "vectors": { "size": 384, "distance": "Cosine" } } }
                      }
                    }
                    """);
            }

            if (req.Method == HttpMethod.Get && req.RequestUri.AbsolutePath == "/collections/vps_memory")
            {
                return JsonResponse("""
                    {
                      "result": {
                        "status": "green",
                        "points_count": 7,
                        "config": { "params": { "vectors": { "fast-all-minilm-l6-v2": { "size": 384, "distance": "Cosine" } } } }
                      }
                    }
                    """);
            }

            if (req.Method == HttpMethod.Post && req.RequestUri.AbsolutePath == "/collections/agent_hub_memory/points/query")
            {
                return JsonResponse("""
                    {
                      "result": {
                        "points": [
                          {
                            "id": "886313e1-3b8a-5372-9b90-0c9aee199e5d",
                            "score": 0.91234,
                            "payload": {
                              "document": "Flat payload memory",
                              "category": "decision",
                              "repo_name": "vaultra",
                              "subdir": ".",
                              "tags": ["  OAuth ", "sqlite", "oauth", "", "SQLITE"],
                              "topic_key": "auth-flow",
                              "stored_at": 1700000500,
                              "stored_by": "cli"
                            }
                          },
                          {
                            "id": "nested-1",
                            "score": 0.8012,
                            "payload": {
                              "document": "Legacy nested metadata memory",
                              "metadata": {
                                "category": "pattern",
                                "repo_name": "global",
                                "tags": ["legacy", "LEGACY"]
                              }
                            }
                          }
                        ]
                      }
                    }
                    """);
            }

            if (req.Method == HttpMethod.Put && req.RequestUri.AbsolutePath == "/collections/agent_hub_memory/points")
            {
                return JsonResponse("""{"result":{"status":"completed"}}""");
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var options = new VaultraOptions();
        options.Storage.Provider = VaultraConstants.StorageProviders.Qdrant;
        options.Storage.Qdrant.Profile = VaultraConstants.QdrantProfiles.LegacyQdrantFlat;
        options.Storage.Qdrant.PrimaryCollection = VaultraConstants.LegacyQdrantPrimaryCollection;

        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:6333") };
        var store = new QdrantMemoryStore(httpClient, Options.Create(options), NullLogger<QdrantMemoryStore>.Instance);

        Assert.True(store.Capabilities.LegacyQdrantFlatCompatible);
        Assert.True(store.Capabilities.RequiresUuidIds);
        Assert.False(store.Capabilities.SupportsLinks);

        var namespaces = await store.ListNamespacesAsync();
        Assert.Equal(2, namespaces.Count);
        Assert.Equal("agent_hub_memory", namespaces[0].Name);
        Assert.Equal(VaultraConstants.NamespaceModeFull, namespaces[0].Mode);
        Assert.Equal("Legacy Compat", namespaces[0].Badge);
        Assert.Equal("vps_memory", namespaces[1].Name);
        Assert.Equal(VaultraConstants.NamespaceModeBrowseOnly, namespaces[1].Mode);
        Assert.Equal("Browse Only", namespaces[1].Badge);
        Assert.Equal("fast-all-minilm-l6-v2", namespaces[1].VectorName);

        // Query + verify filter & nested metadata + case-insensitive tag dedup
        var hits = await store.SearchAsync(new MemorySearchRequest(
            Namespace: "agent_hub_memory",
            QueryText: "oauth",
            QueryVector: new float[384],
            Category: "decision",
            RepoName: "vaultra",
            IncludeGlobal: true,
            Limit: 5,
            MinScore: 0.72f));

        Assert.Equal(2, hits.Count);
        Assert.Equal(["OAuth", "sqlite"], hits[0].Tags);
        Assert.Equal("pattern", hits[1].Category);
        Assert.Equal(["legacy"], hits[1].Tags);

        var queryReq = capturedRequests.Single(r => r.Path.Contains("/points/query"));
        Assert.Contains("\"any\":[\"vaultra\",\"global\"]", queryReq.Body);

        // Upsert in legacy-qdrant-flat must NOT include "links" field
        await store.UpsertAsync(
            "agent_hub_memory",
            new MemoryRecord(
                Id: "886313e1-3b8a-5372-9b90-0c9aee199e5d",
                Namespace: "agent_hub_memory",
                Score: null,
                Document: "Compat record",
                Category: "decision",
                RepoName: "vaultra",
                Subdir: ".",
                Tags: ["compat"],
                TopicKey: "compat-key",
                Links: ["ShouldNotLeakInLegacy"],
                GitTreeHash: null,
                BlueprintFingerprint: null,
                StoredAt: 1700000999,
                StoredBy: "vaultra"),
            vector: new float[384]);

        var upsertReq = capturedRequests.Single(r => r.Method == HttpMethod.Put && r.Path.StartsWith("/collections/agent_hub_memory/points?wait=true"));
        using var upsertJson = JsonDocument.Parse(upsertReq.Body!);
        var payloadObj = upsertJson.RootElement.GetProperty("points")[0].GetProperty("payload");
        Assert.True(payloadObj.TryGetProperty("document", out _));
        Assert.True(payloadObj.TryGetProperty("blueprint_fingerprint", out _));
        Assert.False(payloadObj.TryGetProperty("links", out _));
    }

    [Fact]
    public async Task QdrantMemoryStore_HealthCheckNeverLeaksRawExceptionMessage()
    {
        var handler = new DelegateHttpMessageHandler((_, _) =>
            throw new HttpRequestException("Sensitive internal hostname secret-db.internal refused connection"));

        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:6333") };
        var store = new QdrantMemoryStore(httpClient, Options.Create(new VaultraOptions()), NullLogger<QdrantMemoryStore>.Instance);

        var health = await store.CheckHealthAsync();
        Assert.False(health.IsHealthy);
        Assert.DoesNotContain("secret-db.internal", health.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("Qdrant connection unavailable.", health.Message);
    }

    [Fact]
    public async Task QdrantMemoryStore_DeleteManyAsync_CallsPointsDeleteRejectsBrowseOnlyAndSanitizesHttpErrors()
    {
        var deletePayloads = new List<(string Path, string Body)>();
        var returnServerError = false;
        var handler = new DelegateHttpMessageHandler(async (req, ct) =>
        {
            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath == "/collections/writable_col")
            {
                return JsonResponse("""
                    {
                      "result": {
                        "status": "green",
                        "points_count": 5,
                        "config": { "params": { "vectors": { "size": 384, "distance": "Cosine" } } }
                      }
                    }
                    """);
            }

            if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath == "/collections/readonly_named")
            {
                return JsonResponse("""
                    {
                      "result": {
                        "status": "green",
                        "points_count": 5,
                        "config": { "params": { "vectors": { "named-vec": { "size": 384, "distance": "Cosine" } } } }
                      }
                    }
                    """);
            }

            if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath == "/collections/writable_col/points/delete")
            {
                var body = await req.Content!.ReadAsStringAsync(ct);
                deletePayloads.Add((req.RequestUri.PathAndQuery, body));
                if (returnServerError)
                {
                    return new HttpResponseMessage(HttpStatusCode.InternalServerError)
                    {
                        Content = new StringContent("secret internal stack trace", Encoding.UTF8, "text/plain")
                    };
                }

                return JsonResponse("""{"result":{"status":"completed"}}""");
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound);
        });

        var options = new VaultraOptions();
        options.Storage.Provider = VaultraConstants.StorageProviders.Qdrant;
        options.Storage.Qdrant.Profile = VaultraConstants.QdrantProfiles.Standard;
        options.Storage.Qdrant.PrimaryCollection = "writable_col";

        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:6333") };
        var store = new QdrantMemoryStore(httpClient, Options.Create(options), NullLogger<QdrantMemoryStore>.Instance);

        // 1. Empty list -> 0 with zero HTTP calls
        Assert.Equal(0, await store.DeleteManyAsync("writable_col", []));
        Assert.Empty(deletePayloads);

        // 2. Writable collection -> POST /collections/writable_col/points/delete?wait=true with deduplicated points
        var id1 = "886313e1-3b8a-5372-9b90-0c9aee199e5d";
        var id2 = "11111111-2222-5333-8444-555555555555";
        var deletedCount = await store.DeleteManyAsync("writable_col", [id1, id2, id1]);
        Assert.Equal(2, deletedCount);
        var call = Assert.Single(deletePayloads);
        Assert.Equal("/collections/writable_col/points/delete?wait=true", call.Path);
        using (var payloadDoc = JsonDocument.Parse(call.Body))
        {
            var pts = payloadDoc.RootElement.GetProperty("points").EnumerateArray().Select(p => p.GetString()!).ToArray();
            Assert.Equal<string>([id1, id2], pts);
        }

        // 3. browse_only collection -> rejects BEFORE issuing POST /points/delete
        deletePayloads.Clear();
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.DeleteManyAsync("readonly_named", [id1]));
        Assert.Empty(deletePayloads);

        // 4. Non-existent collection -> returns 0 cleanly
        Assert.Equal(0, await store.DeleteManyAsync("missing_col", [id1]));

        // 5. HTTP 500 error -> sanitized InvalidOperationException (never leaks response body)
        returnServerError = true;
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => store.DeleteManyAsync("writable_col", [id1]));
        Assert.Contains("HTTP 500", ex.Message);
        Assert.DoesNotContain("secret internal stack trace", ex.Message);
    }

    [Fact]
    public async Task HttpSecurityHelpers_EnforceClientIpAntiSpoofingSameOriginCspAndCgroupLimits()
    {
        // 1. Right-to-left XFF via UseForwardedHeaders; never leftmost spoofed IP
        var fwdOptions = new ForwardedHeadersOptions
        {
            ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto,
            ForwardLimit = 2
        };
        fwdOptions.KnownProxies.Add(IPAddress.Loopback);
        fwdOptions.KnownProxies.Add(IPAddress.IPv6Loopback);

        var ctx = new DefaultHttpContext();
        ctx.Connection.RemoteIpAddress = IPAddress.Loopback;
        ctx.Request.Headers["X-Forwarded-For"] = "1.2.3.4, 198.51.100.10";

        string? resolved = null;
        var forwarded = new ForwardedHeadersMiddleware(
            innerCtx =>
            {
                resolved = HttpRequestContextHelper.ResolveClientIp(innerCtx, trustProxyHeaders: true, trustCloudflareHeaders: false);
                return Task.CompletedTask;
            },
            NullLoggerFactory.Instance,
            Options.Create(fwdOptions));

        await new DirectPeerLoopbackMiddleware(forwarded.Invoke).InvokeAsync(ctx);
        Assert.Equal("198.51.100.10", resolved);

        // 2. IsSameOriginRequest rejects cross-site & mismatched Origin
        var sameOriginCtx = new DefaultHttpContext();
        sameOriginCtx.Request.Scheme = "http";
        sameOriginCtx.Request.Host = new HostString("127.0.0.1:8100");
        sameOriginCtx.Request.Headers["Sec-Fetch-Site"] = "cross-site";
        Assert.False(HttpRequestContextHelper.IsSameOriginRequest(sameOriginCtx, new VaultraOptions()));

        // 3. SecurityHeadersMiddleware dynamic SHA-256 CSP
        const string html = "<html><body><script>__sveltekit_boot = {};</script></body></html>";
        var csp = SecurityHeadersMiddleware.BuildDashboardCsp(html);
        Assert.Contains("script-src 'self' 'sha256-", csp);
        Assert.DoesNotContain("script-src 'self' 'unsafe-inline'", csp);
        Assert.True(SecurityHeadersMiddleware.IsApiOrMachinePath("/admin/api/overview"));
        Assert.False(SecurityHeadersMiddleware.IsApiOrMachinePath("/dashboard"));

        // 4. LinuxCgroupMemoryReader hierarchy walk, '..' rejection, and >= 1 MB clamp
        Assert.Equal(
            256.0,
            LinuxCgroupMemoryReader.ResolveProcessMemoryLimitMb(
                "0::/user.slice/app.service\n",
                p => p == "/sys/fs/cgroup/user.slice/memory.max" ? "268435456\n" : "max\n"));
        Assert.Equal(
            1.0,
            LinuxCgroupMemoryReader.ResolveProcessMemoryLimitMb(
                "0::/app.service\n",
                p => p == "/sys/fs/cgroup/app.service/memory.max" ? "262144\n" : "max\n"));
        Assert.Equal(
            350.0,
            LinuxCgroupMemoryReader.ResolveProcessMemoryLimitMb(
                "0::/../../escape\n",
                _ => "134217728\n"));
    }

    internal static HttpResponseMessage JsonResponse(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
}

internal sealed class DelegateHttpMessageHandler(
    Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
        handler(request, cancellationToken);
}
