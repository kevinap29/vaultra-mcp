using System.Text;
using System.Text.Json;
using FluentValidation;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using ModelContextProtocol.Protocol;
using VaultraMcp.Abstractions;
using VaultraMcp.Core.Common;
using VaultraMcp.Core.Common.Mediator;
using VaultraMcp.Core.Common.Security;
using VaultraMcp.Core.Data;
using VaultraMcp.Core.Features.Admin;
using VaultraMcp.Core.Features.Memories;
using VaultraMcp.Core.Infrastructure.Audit;
using VaultraMcp.Core.Infrastructure.Auth;
using VaultraMcp.Core.Infrastructure.Events;
using VaultraMcp.Core.Infrastructure.Mirror;
using VaultraMcp.Core.Mcp;
using VaultraMcp.Embeddings.Http;
using VaultraMcp.Providers.Obsidian;
using VaultraMcp.Providers.Qdrant;
using VaultraMcp.Providers.Sqlite;
using Xunit;

namespace VaultraMcp.Tests;

public sealed class CoreSlicesAndMcpToolsTests
{
    [Fact]
    public async Task VaultraMcpTools_EndToEndWithSqliteAndNoneEmbedding_HonorsContractSecretGuardAndFourLayerForget()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"vaultra-core-e2e-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var controlDbPath = Path.Combine(tempDir, "control.db");
            var storeDbPath = Path.Combine(tempDir, "store.db");

            var services = new ServiceCollection();
            services.AddLogging();
            services.Configure<VaultraOptions>(opts =>
            {
                opts.ControlPlaneSqlitePath = controlDbPath;
                opts.Storage.Provider = VaultraConstants.StorageProviders.Sqlite;
                opts.Storage.DefaultNamespace = "default";
                opts.Storage.Sqlite.DbPath = storeDbPath;
                opts.Embedding.Provider = VaultraConstants.EmbeddingProviders.None;
            });

            services.AddSingleton<SqlitePragmaConnectionInterceptor>();
            services.AddDbContextFactory<ControlPlaneDbContext>((sp, dbOpts) =>
            {
                var opts = sp.GetRequiredService<IOptions<VaultraOptions>>().Value;
                var interceptor = sp.GetRequiredService<SqlitePragmaConnectionInterceptor>();
                dbOpts.UseSqlite($"Data Source={opts.ControlPlaneSqlitePath};Mode=ReadWriteCreate")
                    .AddInterceptors(interceptor);
            });
            services.AddSingleton<DbFirstSchemaInitializer>();
            services.AddSingleton<ISseEventBroadcaster, SseEventHub>();
            services.AddSingleton<IAuditService, AuditService>();
            services.AddSingleton<IMemoryStore, SqliteMemoryStore>();
            services.AddSingleton<IEmbeddingProvider, NoneEmbeddingProvider>();
            services.AddSingleton<IMemoryMirror, NullMemoryMirror>();
            services.AddScoped<IMediator, Mediator>();
            services.AddScoped(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
            services.AddValidatorsFromAssemblyContaining<SearchMemoryQueryValidator>();
            services.AddScoped<IRequestHandler<SearchMemoryQuery, Result<MemorySearchResponseDto>>, SearchMemoryHandler>();
            services.AddScoped<IRequestHandler<StoreMemoryCommand, Result<MemoryStoreResponseDto>>, StoreMemoryHandler>();
            services.AddScoped<IRequestHandler<ForgetMemoryCommand, Result<MemoryForgetResponseDto>>, ForgetMemoryHandler>();
            services.AddScoped<IRequestHandler<GetMemoryStatusQuery, Result<MemoryStatusDto>>, GetMemoryStatusHandler>();
            services.AddScoped<IRequestHandler<SetRemoteDeleteSettingCommand, Result<bool>>, SetRemoteDeleteSettingHandler>();
            services.AddScoped<VaultraMcpTools>();

            await using var provider = services.BuildServiceProvider();
            await provider.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

            using var scope = provider.CreateScope();
            var tools = scope.ServiceProvider.GetRequiredService<VaultraMcpTools>();
            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

            // 1. memory_status (works in stdio mode with null IHttpContextAccessor)
            var statusRes = await tools.MemoryStatusAsync();
            Assert.False(statusRes.IsError ?? false);
            using (var statusDoc = ParseToolJson(statusRes))
            {
                Assert.Equal("sqlite", statusDoc.RootElement.GetProperty("provider").GetString());
                Assert.Equal("none", statusDoc.RootElement.GetProperty("embedding_provider").GetString());
                Assert.Equal("default", statusDoc.RootElement.GetProperty("default_namespace").GetString());
                Assert.False(statusDoc.RootElement.GetProperty("mirror_enabled").GetBoolean());
            }

            // 2. memory_store blocks secret payloads in content AND metadata fields (topic_key, tags, links) with SECRET_BLOCKED
            var blockedRes = await tools.MemoryStoreAsync("Do not store ghp_1234567890abcdef1234567890", "note");
            Assert.True(blockedRes.IsError ?? false);
            using (var errDoc = ParseToolJson(blockedRes))
            {
                Assert.Equal(VaultraConstants.ErrorCodes.SecretBlocked, errDoc.RootElement.GetProperty("errorCode").GetString());
            }

            var blockedTopicRes = await tools.MemoryStoreAsync("Clean body text", "note", topic_key: "ghp_1234567890abcdef1234567890");
            Assert.True(blockedTopicRes.IsError ?? false);
            using (var errDoc = ParseToolJson(blockedTopicRes))
            {
                Assert.Equal(VaultraConstants.ErrorCodes.SecretBlocked, errDoc.RootElement.GetProperty("errorCode").GetString());
            }

            var blockedTagRes = await tools.MemoryStoreAsync("Clean body text", "note", tags: ["safe", "vlt_live_AbCdEf1234567890"]);
            Assert.True(blockedTagRes.IsError ?? false);
            using (var errDoc = ParseToolJson(blockedTagRes))
            {
                Assert.Equal(VaultraConstants.ErrorCodes.SecretBlocked, errDoc.RootElement.GetProperty("errorCode").GetString());
            }

            var blockedLinkRes = await tools.MemoryStoreAsync("Clean body text", "note", links: ["sk-proj-AbCdEf12345678901234567890"]);
            Assert.True(blockedLinkRes.IsError ?? false);
            using (var errDoc = ParseToolJson(blockedLinkRes))
            {
                Assert.Equal(VaultraConstants.ErrorCodes.SecretBlocked, errDoc.RootElement.GetProperty("errorCode").GetString());
            }

            // 3. memory_store succeeds cleanly with zero-dep SQLite + none embedding
            var storeRes = await tools.MemoryStoreAsync(
                content: "Vaultra MCP supports local stdio and remote Streamable HTTP transports.",
                category: "decision",
                repo_name: "vaultra",
                subdir: ".",
                tags: ["mcp", "stdio"],
                topic_key: "dual-transport",
                links: ["[[OAuth 2.1]]"]);
            Assert.False(storeRes.IsError ?? false);

            string pointId;
            using (var storeDoc = ParseToolJson(storeRes))
            {
                Assert.Equal("stored", storeDoc.RootElement.GetProperty("status").GetString());
                Assert.Equal("default", storeDoc.RootElement.GetProperty("namespace").GetString());
                Assert.Equal("sqlite", storeDoc.RootElement.GetProperty("provider").GetString());
                pointId = storeDoc.RootElement.GetProperty("point_id").GetString()!;
                var meta = storeDoc.RootElement.GetProperty("metadata");
                Assert.Equal("stdio", meta.GetProperty("stored_by").GetString());
                Assert.Equal("OAuth 2.1", meta.GetProperty("links")[0].GetString());
            }

            // 4. memory_search falls back cleanly to lexical FTS5 in auto mode
            var searchRes = await tools.MemorySearchAsync(query: "Streamable HTTP transports");
            Assert.False(searchRes.IsError ?? false);
            using (var searchDoc = ParseToolJson(searchRes))
            {
                Assert.Equal("lexical", searchDoc.RootElement.GetProperty("search_mode").GetString());
                Assert.Equal("sqlite", searchDoc.RootElement.GetProperty("provider").GetString());
                var hits = searchDoc.RootElement.GetProperty("hits");
                Assert.Equal(1, hits.GetArrayLength());
                Assert.Equal(pointId, hits[0].GetProperty("point_id").GetString());
            }

            // 5. memory_forget 4-layer guard: blocked when allow_remote_delete=false
            var deniedForget = await tools.MemoryForgetAsync(pointId, confirm: true);
            Assert.True(deniedForget.IsError ?? false);
            using (var deniedDoc = ParseToolJson(deniedForget))
            {
                Assert.Equal(VaultraConstants.ErrorCodes.RemoteDeleteDisabled, deniedDoc.RootElement.GetProperty("errorCode").GetString());
            }

            // Enable allow_remote_delete -> confirm=false returns preview -> confirm=true deletes
            var toggleRes = await mediator.SendAsync(new SetRemoteDeleteSettingCommand(true));
            Assert.True(toggleRes.IsSuccess);

            var previewForget = await tools.MemoryForgetAsync(pointId, confirm: false);
            Assert.False(previewForget.IsError ?? false);
            using (var previewDoc = ParseToolJson(previewForget))
            {
                Assert.Equal("confirmation_required", previewDoc.RootElement.GetProperty("status").GetString());
                Assert.Contains("Streamable HTTP", previewDoc.RootElement.GetProperty("document_preview").GetString());
            }

            var confirmedForget = await tools.MemoryForgetAsync(pointId, confirm: true);
            Assert.False(confirmedForget.IsError ?? false);
            using (var delDoc = ParseToolJson(confirmedForget))
            {
                Assert.Equal("deleted", delDoc.RootElement.GetProperty("status").GetString());
            }
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void OAuth21Service_ExtractClientCredentials_SupportsBasicUnescapeAndPost()
    {
        var basicCtx = new DefaultHttpContext();
        var rawBasic = Convert.ToBase64String(Encoding.UTF8.GetBytes("vlt_client_1%2B2:vlt_sec_a%2Fb+c"));
        basicCtx.Request.Headers["Authorization"] = $"Basic {rawBasic}";
        var emptyForm = new FormCollection(new Dictionary<string, StringValues>());

        var (basicId, basicSecret) = OAuth21Service.ExtractClientCredentials(basicCtx.Request, emptyForm);
        Assert.Equal("vlt_client_1+2", basicId);
        Assert.Equal("vlt_sec_a/b c", basicSecret);

        var postCtx = new DefaultHttpContext();
        var postForm = new FormCollection(new Dictionary<string, StringValues>
        {
            ["client_id"] = "vlt_client_post",
            ["client_secret"] = "vlt_sec_post"
        });
        var (postId, postSecret) = OAuth21Service.ExtractClientCredentials(postCtx.Request, postForm);
        Assert.Equal("vlt_client_post", postId);
        Assert.Equal("vlt_sec_post", postSecret);

        // LogSanitizer strips CR/LF & control characters to prevent CWE-117 log forging
        Assert.Equal(string.Empty, LogSanitizer.Sanitize(null));
        Assert.Equal(string.Empty, LogSanitizer.Sanitize(string.Empty));
        Assert.Equal("project-alpha", LogSanitizer.Sanitize("project-alpha"));
        Assert.Equal("nsFAKE LOG", LogSanitizer.Sanitize("ns\r\nFAKE LOG\t\x1b"));
        Assert.Equal("id-123", LogSanitizer.Sanitize("id-\0\r1\n2\u00073"));
    }

    [Fact]
    public async Task VaultraMcpTools_FullLifecycle_ListGetForgetBatchNamespacesMirrorAndDeleteEnabled_WorkEndToEnd()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"vaultra-lifecycle-e2e-{Guid.NewGuid():N}");
        var mirrorDir = Path.Combine(tempDir, "obsidian-mirror");
        Directory.CreateDirectory(mirrorDir);

        try
        {
            // Plant BOTH a plain human note AND a Zettelkasten/Templater note (has `id:` without `stored_by:`/`stored_at:`)
            var humanNotePath = Path.Combine(mirrorDir, "HumanNotes.md");
            var zettelNotePath = Path.Combine(mirrorDir, "ZettelIdea.md");
            await File.WriteAllTextAsync(humanNotePath, "# Personal Notes\n\nNever delete this.");
            await File.WriteAllTextAsync(zettelNotePath, "---\nid: 202612260099\ntitle: Zettelkasten\n---\n\nHuman Zettel note.");

            var controlDbPath = Path.Combine(tempDir, "control.db");
            var storeDbPath = Path.Combine(tempDir, "store.db");

            var services = new ServiceCollection();
            services.AddLogging();
            services.Configure<VaultraOptions>(opts =>
            {
                opts.AllowStdioDelete = true;
                opts.ControlPlaneSqlitePath = controlDbPath;
                opts.Storage.Provider = VaultraConstants.StorageProviders.Sqlite;
                opts.Storage.DefaultNamespace = "default";
                opts.Storage.Sqlite.DbPath = storeDbPath;
                opts.Mirror.Obsidian.Enabled = true;
                opts.Mirror.Obsidian.TargetPath = mirrorDir;
                opts.Mirror.Obsidian.Preset = "obsidian";
                opts.Mirror.Obsidian.IncludeWikilinks = true;
                opts.Mirror.Obsidian.DeleteRemovedFiles = true;
                opts.Embedding.Provider = VaultraConstants.EmbeddingProviders.None;
            });

            services.AddSingleton<SqlitePragmaConnectionInterceptor>();
            services.AddDbContextFactory<ControlPlaneDbContext>((sp, dbOpts) =>
            {
                var opts = sp.GetRequiredService<IOptions<VaultraOptions>>().Value;
                var interceptor = sp.GetRequiredService<SqlitePragmaConnectionInterceptor>();
                dbOpts.UseSqlite($"Data Source={opts.ControlPlaneSqlitePath};Mode=ReadWriteCreate")
                    .AddInterceptors(interceptor);
            });
            services.AddSingleton<DbFirstSchemaInitializer>();
            services.AddSingleton<ISseEventBroadcaster, SseEventHub>();
            services.AddSingleton<IAuditService, AuditService>();
            services.AddSingleton<IMemoryStore, SqliteMemoryStore>();
            services.AddSingleton<IEmbeddingProvider, NoneEmbeddingProvider>();
            services.AddSingleton<IMemoryMirror, ObsidianMemoryMirror>();
            services.AddScoped<IMediator, Mediator>();
            services.AddScoped(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
            services.AddValidatorsFromAssemblyContaining<SearchMemoryQueryValidator>();
            services.AddScoped<IRequestHandler<SearchMemoryQuery, Result<MemorySearchResponseDto>>, SearchMemoryHandler>();
            services.AddScoped<IRequestHandler<StoreMemoryCommand, Result<MemoryStoreResponseDto>>, StoreMemoryHandler>();
            services.AddScoped<IRequestHandler<ForgetMemoryCommand, Result<MemoryForgetResponseDto>>, ForgetMemoryHandler>();
            services.AddScoped<IRequestHandler<GetMemoryStatusQuery, Result<MemoryStatusDto>>, GetMemoryStatusHandler>();
            services.AddScoped<IRequestHandler<ListMcpMemoriesQuery, Result<MemoryListResponseDto>>, ListMcpMemoriesHandler>();
            services.AddScoped<IRequestHandler<GetMemoryByIdQuery, Result<MemoryGetResponseDto>>, GetMemoryByIdHandler>();
            services.AddScoped<IRequestHandler<ForgetMemoryBatchCommand, Result<MemoryForgetBatchResponseDto>>, ForgetMemoryBatchHandler>();
            services.AddScoped<IRequestHandler<ListMcpNamespacesQuery, Result<MemoryNamespacesResponseDto>>, ListMcpNamespacesHandler>();
            services.AddScoped<IRequestHandler<EnsureNamespaceCommand, Result<MemoryNamespaceCreateResponseDto>>, EnsureNamespaceHandler>();
            services.AddScoped<IRequestHandler<SetRemoteDeleteSettingCommand, Result<bool>>, SetRemoteDeleteSettingHandler>();

            await using var provider = services.BuildServiceProvider();
            await provider.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

            using var scope = provider.CreateScope();
            var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();
            var opts = scope.ServiceProvider.GetRequiredService<IOptions<VaultraOptions>>();

            // Separate HTTP caller vs Stdio caller instances
            var httpAccessor = new HttpContextAccessor { HttpContext = new DefaultHttpContext() };
            var httpTools = new VaultraMcpTools(mediator, opts, httpAccessor);
            var stdioTools = new VaultraMcpTools(mediator, opts, httpContextAccessor: null);

            // 1. memory_status.delete_enabled differentiates HTTP vs Stdio (AllowStdioDelete=true, allow_remote_delete=false)
            var httpStatusRes = await httpTools.MemoryStatusAsync();
            Assert.False(httpStatusRes.IsError ?? false);
            Assert.True(httpStatusRes.StructuredContent.HasValue);
            Assert.False(httpStatusRes.StructuredContent.Value.GetProperty("delete_enabled").GetBoolean());

            var stdioStatusRes = await stdioTools.MemoryStatusAsync();
            Assert.False(stdioStatusRes.IsError ?? false);
            Assert.True(stdioStatusRes.StructuredContent.HasValue);
            Assert.True(stdioStatusRes.StructuredContent.Value.GetProperty("delete_enabled").GetBoolean());

            // 2. memory_namespace_create: created -> exists (idempotent), invalid name & secret blocked
            var createNs1 = await httpTools.MemoryNamespaceCreateAsync("project-alpha");
            Assert.False(createNs1.IsError ?? false);
            Assert.True(createNs1.StructuredContent.HasValue);
            Assert.Equal("created", createNs1.StructuredContent.Value.GetProperty("status").GetString());
            Assert.True(createNs1.StructuredContent.Value.GetProperty("namespace").GetProperty("writable").GetBoolean());

            var createNs2 = await httpTools.MemoryNamespaceCreateAsync("project-alpha");
            Assert.False(createNs2.IsError ?? false);
            Assert.Equal("exists", createNs2.StructuredContent!.Value.GetProperty("status").GetString());

            var badNs = await httpTools.MemoryNamespaceCreateAsync("../escape");
            Assert.True(badNs.IsError ?? false);
            using (var errDoc = ParseToolJson(badNs))
            {
                Assert.Equal(VaultraConstants.ErrorCodes.ValidationFailed, errDoc.RootElement.GetProperty("errorCode").GetString());
            }

            var secretNs = await httpTools.MemoryNamespaceCreateAsync("ghp_1234567890abcdef1234567890");
            Assert.True(secretNs.IsError ?? false);
            using (var errDoc = ParseToolJson(secretNs))
            {
                Assert.Equal(VaultraConstants.ErrorCodes.SecretBlocked, errDoc.RootElement.GetProperty("errorCode").GetString());
            }

            // 3. memory_namespaces: list all + single inspect + NOT_FOUND
            var allNsRes = await httpTools.MemoryNamespacesAsync();
            Assert.False(allNsRes.IsError ?? false);
            Assert.Equal(2, allNsRes.StructuredContent!.Value.GetProperty("total").GetInt32());

            var singleNsRes = await httpTools.MemoryNamespacesAsync("project-alpha");
            Assert.False(singleNsRes.IsError ?? false);
            Assert.Equal(1, singleNsRes.StructuredContent!.Value.GetProperty("total").GetInt32());
            Assert.Equal("project-alpha", singleNsRes.StructuredContent.Value.GetProperty("namespaces")[0].GetProperty("name").GetString());

            var missingNsRes = await httpTools.MemoryNamespacesAsync("does-not-exist");
            Assert.True(missingNsRes.IsError ?? false);
            using (var errDoc = ParseToolJson(missingNsRes))
            {
                Assert.Equal(VaultraConstants.ErrorCodes.NotFound, errDoc.RootElement.GetProperty("errorCode").GetString());
            }

            // 4. Store 3 memories into default namespace (mirrored into Obsidian Mode B mirrorDir)
            var s1 = await httpTools.MemoryStoreAsync("Alpha architecture blueprint", "blueprint", repo_name: "alpha-repo", topic_key: "alpha-bp");
            var s2 = await httpTools.MemoryStoreAsync("Beta retry pattern decision", "decision", repo_name: "beta-repo", topic_key: "beta-dec");
            var s3 = await httpTools.MemoryStoreAsync("Global logging convention", "pattern", repo_name: "global", topic_key: "global-log");
            Assert.False(s1.IsError ?? false);
            Assert.False(s2.IsError ?? false);
            Assert.False(s3.IsError ?? false);

            var id1 = s1.StructuredContent!.Value.GetProperty("point_id").GetString()!;
            var id2 = s2.StructuredContent!.Value.GetProperty("point_id").GetString()!;
            var id3 = s3.StructuredContent!.Value.GetProperty("point_id").GetString()!;

            // Mirror now holds 3 managed notes + 2 human notes = 5 .md files
            Assert.Equal(5, Directory.GetFiles(mirrorDir, "*.md").Length);

            // 5. memory_list: pagination, sort, filters & validation
            var page1 = await httpTools.MemoryListAsync(limit: 2, sort: "repo_asc");
            Assert.False(page1.IsError ?? false);
            var p1Structured = page1.StructuredContent!.Value;
            Assert.Equal(2, p1Structured.GetProperty("total_returned").GetInt32());
            Assert.Equal("alpha-repo", p1Structured.GetProperty("records")[0].GetProperty("repo_name").GetString());
            Assert.Equal("beta-repo", p1Structured.GetProperty("records")[1].GetProperty("repo_name").GetString());
            var nextOffset = p1Structured.GetProperty("next_offset").GetString();
            Assert.False(string.IsNullOrWhiteSpace(nextOffset));

            var page2 = await httpTools.MemoryListAsync(limit: 2, offset: nextOffset!, sort: "repo_asc");
            Assert.False(page2.IsError ?? false);
            Assert.Equal(1, page2.StructuredContent!.Value.GetProperty("total_returned").GetInt32());
            Assert.Equal("global", page2.StructuredContent.Value.GetProperty("records")[0].GetProperty("repo_name").GetString());
            Assert.Equal(JsonValueKind.Null, page2.StructuredContent.Value.GetProperty("next_offset").ValueKind);

            var filteredRepoOnly = await httpTools.MemoryListAsync(repo_name: "alpha-repo", include_global: false);
            Assert.Equal(1, filteredRepoOnly.StructuredContent!.Value.GetProperty("total_returned").GetInt32());

            var filteredWithGlobal = await httpTools.MemoryListAsync(repo_name: "alpha-repo", include_global: true);
            Assert.Equal(2, filteredWithGlobal.StructuredContent!.Value.GetProperty("total_returned").GetInt32());

            var queryFiltered = await httpTools.MemoryListAsync(query: "retry pattern");
            Assert.Equal(1, queryFiltered.StructuredContent!.Value.GetProperty("total_returned").GetInt32());
            Assert.Equal(id2, queryFiltered.StructuredContent.Value.GetProperty("records")[0].GetProperty("point_id").GetString());

            var invalidSort = await httpTools.MemoryListAsync(sort: "invalid_sort", limit: 999);
            Assert.True(invalidSort.IsError ?? false);
            using (var errDoc = ParseToolJson(invalidSort))
            {
                Assert.Equal(VaultraConstants.ErrorCodes.ValidationFailed, errDoc.RootElement.GetProperty("errorCode").GetString());
                Assert.True(errDoc.RootElement.TryGetProperty("validationErrors", out _));
            }

            // 6. memory_get: hit + NOT_FOUND
            var getHit = await httpTools.MemoryGetAsync(id2);
            Assert.False(getHit.IsError ?? false);
            Assert.Equal("Beta retry pattern decision", getHit.StructuredContent!.Value.GetProperty("record").GetProperty("document").GetString());

            var getMiss = await httpTools.MemoryGetAsync("00000000-0000-5000-8000-000000000404");
            Assert.True(getMiss.IsError ?? false);
            using (var errDoc = ParseToolJson(getMiss))
            {
                Assert.Equal(VaultraConstants.ErrorCodes.NotFound, errDoc.RootElement.GetProperty("errorCode").GetString());
            }

            // 7. memory_forget_batch: REMOTE_DELETE_DISABLED for HTTP caller, validation, all-missing NOT_FOUND, preview & confirm + Obsidian mirror sync!
            var deniedBatch = await httpTools.MemoryForgetBatchAsync([id1, id2], confirm: true);
            Assert.True(deniedBatch.IsError ?? false);
            using (var errDoc = ParseToolJson(deniedBatch))
            {
                Assert.Equal(VaultraConstants.ErrorCodes.RemoteDeleteDisabled, errDoc.RootElement.GetProperty("errorCode").GetString());
            }

            var emptyBatch = await httpTools.MemoryForgetBatchAsync([], confirm: false);
            Assert.True(emptyBatch.IsError ?? false);
            using (var errDoc = ParseToolJson(emptyBatch))
            {
                Assert.Equal(VaultraConstants.ErrorCodes.ValidationFailed, errDoc.RootElement.GetProperty("errorCode").GetString());
            }

            var oversizedBatch = await httpTools.MemoryForgetBatchAsync(Enumerable.Range(0, 51).Select(i => $"id-{i}").ToArray(), confirm: false);
            Assert.True(oversizedBatch.IsError ?? false);
            using (var errDoc = ParseToolJson(oversizedBatch))
            {
                Assert.Equal(VaultraConstants.ErrorCodes.ValidationFailed, errDoc.RootElement.GetProperty("errorCode").GetString());
            }

            // Enable remote delete -> HTTP memory_status now reports delete_enabled=true
            Assert.True((await mediator.SendAsync(new SetRemoteDeleteSettingCommand(true))).IsSuccess);
            var httpStatusAfterToggle = await httpTools.MemoryStatusAsync();
            Assert.True(httpStatusAfterToggle.StructuredContent!.Value.GetProperty("delete_enabled").GetBoolean());

            // All IDs missing -> NOT_FOUND
            var allMissingBatch = await httpTools.MemoryForgetBatchAsync(["missing-1", "missing-2"], confirm: false);
            Assert.True(allMissingBatch.IsError ?? false);
            using (var errDoc = ParseToolJson(allMissingBatch))
            {
                Assert.Equal(VaultraConstants.ErrorCodes.NotFound, errDoc.RootElement.GetProperty("errorCode").GetString());
            }

            // Partial batch with duplicate ID: confirm=false returns preview with zero deletions
            var previewBatch = await httpTools.MemoryForgetBatchAsync([id1, id2, "missing-id", id1], confirm: false);
            Assert.False(previewBatch.IsError ?? false);
            var previewData = previewBatch.StructuredContent!.Value;
            Assert.Equal("confirmation_required", previewData.GetProperty("status").GetString());
            Assert.Equal(3, previewData.GetProperty("requested_count").GetInt32());
            Assert.Equal(2, previewData.GetProperty("matched_count").GetInt32());
            Assert.Equal(0, previewData.GetProperty("deleted_count").GetInt32());
            Assert.Equal<string>(["missing-id"], previewData.GetProperty("not_found_ids").EnumerateArray().Select(e => e.GetString()!).ToArray());
            Assert.Equal(2, previewData.GetProperty("items").GetArrayLength());
            Assert.Equal(5, Directory.GetFiles(mirrorDir, "*.md").Length);

            // Confirm=true permanently deletes id1 & id2, prunes their 2 managed mirror notes, and leaves id3 + BOTH human notes untouched!
            var confirmBatch = await httpTools.MemoryForgetBatchAsync([id1, id2, "missing-id", id1], confirm: true);
            Assert.False(confirmBatch.IsError ?? false);
            var confirmData = confirmBatch.StructuredContent!.Value;
            Assert.Equal("deleted", confirmData.GetProperty("status").GetString());
            Assert.Equal(3, confirmData.GetProperty("requested_count").GetInt32());
            Assert.Equal(2, confirmData.GetProperty("matched_count").GetInt32());
            Assert.Equal(2, confirmData.GetProperty("deleted_count").GetInt32());
            Assert.Equal<string>(["missing-id"], confirmData.GetProperty("not_found_ids").EnumerateArray().Select(e => e.GetString()!).ToArray());

            // Verify DB + Mirror state
            Assert.True((await httpTools.MemoryGetAsync(id1)).IsError ?? false);
            Assert.True((await httpTools.MemoryGetAsync(id2)).IsError ?? false);
            Assert.False((await httpTools.MemoryGetAsync(id3)).IsError ?? false);
            Assert.True(File.Exists(humanNotePath));
            Assert.True(File.Exists(zettelNotePath));
            Assert.Equal(3, Directory.GetFiles(mirrorDir, "*.md").Length); // id3 + HumanNotes.md + ZettelIdea.md
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task VaultraMcpTools_LegacyQdrantFlatBrowseOnly_BlocksCreateAndBatchDeleteFailClosed()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"vaultra-qdrant-guard-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var deleteCalled = false;
            using var mockHandler = new DelegateHttpMessageHandler((req, _) =>
            {
                if (req.Method == HttpMethod.Post && req.RequestUri!.AbsolutePath.EndsWith("/points/delete", StringComparison.Ordinal))
                {
                    deleteCalled = true;
                    return Task.FromResult(QdrantAndSecurityTests.JsonResponse("""{"result":{"status":"completed"}}"""));
                }

                if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath == "/collections/vps_memory")
                {
                    return Task.FromResult(QdrantAndSecurityTests.JsonResponse("""
                        {
                          "result": {
                            "status": "green",
                            "points_count": 3,
                            "config": { "params": { "vectors": { "fast-vec": { "size": 384, "distance": "Cosine" } } } }
                          }
                        }
                        """));
                }

                if (req.Method == HttpMethod.Get && req.RequestUri!.AbsolutePath == "/collections/agent_hub_memory")
                {
                    return Task.FromResult(QdrantAndSecurityTests.JsonResponse("""
                        {
                          "result": {
                            "status": "green",
                            "points_count": 1,
                            "config": { "params": { "vectors": { "size": 384, "distance": "Cosine" } } }
                          }
                        }
                        """));
                }

                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
            });

            var services = new ServiceCollection();
            services.AddLogging();
            services.Configure<VaultraOptions>(opts =>
            {
                opts.AllowStdioDelete = true;
                opts.ControlPlaneSqlitePath = Path.Combine(tempDir, "control.db");
                opts.Storage.Provider = VaultraConstants.StorageProviders.Qdrant;
                opts.Storage.Qdrant.Profile = VaultraConstants.QdrantProfiles.LegacyQdrantFlat;
                opts.Storage.Qdrant.PrimaryCollection = VaultraConstants.LegacyQdrantPrimaryCollection;
                opts.Embedding.Provider = VaultraConstants.EmbeddingProviders.None;
            });

            services.AddSingleton<SqlitePragmaConnectionInterceptor>();
            services.AddDbContextFactory<ControlPlaneDbContext>((sp, dbOpts) =>
            {
                var o = sp.GetRequiredService<IOptions<VaultraOptions>>().Value;
                dbOpts.UseSqlite($"Data Source={o.ControlPlaneSqlitePath};Mode=ReadWriteCreate")
                    .AddInterceptors(sp.GetRequiredService<SqlitePragmaConnectionInterceptor>());
            });
            services.AddSingleton<DbFirstSchemaInitializer>();
            services.AddSingleton<ISseEventBroadcaster, SseEventHub>();
            services.AddSingleton<IAuditService, AuditService>();
            services.AddSingleton<IEmbeddingProvider, NoneEmbeddingProvider>();
            services.AddSingleton<IMemoryMirror, NullMemoryMirror>();
            services.AddSingleton<IMemoryStore>(sp => new QdrantMemoryStore(
                new HttpClient(mockHandler) { BaseAddress = new Uri("http://127.0.0.1:6333") },
                sp.GetRequiredService<IOptions<VaultraOptions>>(),
                NullLogger<QdrantMemoryStore>.Instance));
            services.AddScoped<IMediator, Mediator>();
            services.AddScoped(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
            services.AddValidatorsFromAssemblyContaining<SearchMemoryQueryValidator>();
            services.AddScoped<IRequestHandler<ForgetMemoryBatchCommand, Result<MemoryForgetBatchResponseDto>>, ForgetMemoryBatchHandler>();
            services.AddScoped<IRequestHandler<EnsureNamespaceCommand, Result<MemoryNamespaceCreateResponseDto>>, EnsureNamespaceHandler>();
            services.AddScoped<VaultraMcpTools>();

            await using var provider = services.BuildServiceProvider();
            await provider.GetRequiredService<DbFirstSchemaInitializer>().InitializeAsync();

            using var scope = provider.CreateScope();
            var tools = scope.ServiceProvider.GetRequiredService<VaultraMcpTools>();

            // 1. memory_namespace_create on legacy-qdrant-flat secondary collection -> NAMESPACE_BROWSE_ONLY
            var createSecondary = await tools.MemoryNamespaceCreateAsync("vps_memory");
            Assert.True(createSecondary.IsError ?? false);
            using (var errDoc = ParseToolJson(createSecondary))
            {
                Assert.Equal(VaultraConstants.ErrorCodes.NamespaceBrowseOnly, errDoc.RootElement.GetProperty("errorCode").GetString());
            }

            // 2. memory_forget_batch on browse_only secondary collection -> NAMESPACE_BROWSE_ONLY & zero Qdrant delete calls
            var delBrowseOnly = await tools.MemoryForgetBatchAsync(
                ["886313e1-3b8a-5372-9b90-0c9aee199e5d"],
                confirm: true,
                @namespace: "vps_memory");
            Assert.True(delBrowseOnly.IsError ?? false);
            using (var errDoc = ParseToolJson(delBrowseOnly))
            {
                Assert.Equal(VaultraConstants.ErrorCodes.NamespaceBrowseOnly, errDoc.RootElement.GetProperty("errorCode").GetString());
            }

            Assert.False(deleteCalled);

            // 3. memory_forget_batch with non-UUID on Qdrant (RequiresUuidIds=true) -> VALIDATION_FAILED
            var badUuid = await tools.MemoryForgetBatchAsync(
                ["not-a-valid-uuid"],
                confirm: true,
                @namespace: "agent_hub_memory");
            Assert.True(badUuid.IsError ?? false);
            using (var errDoc = ParseToolJson(badUuid))
            {
                Assert.Equal(VaultraConstants.ErrorCodes.ValidationFailed, errDoc.RootElement.GetProperty("errorCode").GetString());
            }

            Assert.False(deleteCalled);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    private static JsonDocument ParseToolJson(CallToolResult result)
    {
        var textBlock = Assert.IsType<TextContentBlock>(Assert.Single(result.Content));
        return JsonDocument.Parse(textBlock.Text);
    }
}
