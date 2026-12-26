using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using VaultraMcp.Abstractions;
using VaultraMcp.Core.Common;
using VaultraMcp.Core.Common.Security;
using VaultraMcp.Core.Data;
using VaultraMcp.Providers.Obsidian;
using VaultraMcp.Providers.Sqlite;
using Xunit;

namespace VaultraMcp.Tests;

public sealed class SchemaAndSqliteStoreTests
{
    [Fact]
    public async Task AllThreeDbFirstSqlScripts_AreIdempotentAndPassFts5IntegrityChecks()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"vaultra-sql-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            // 1. 001_init_control_plane.sql (run 2x)
            var controlDbPath = Path.Combine(tempDir, "control.db");
            var controlConnStr = $"Data Source={controlDbPath};Mode=ReadWriteCreate";
            var controlAssembly = typeof(DbFirstSchemaInitializer).Assembly;

            await SqlScriptRunner.ExecuteEmbeddedScriptAsync(controlAssembly, DbFirstSchemaInitializer.EmbeddedSqlResourceName, controlConnStr);
            await SqlScriptRunner.ExecuteEmbeddedScriptAsync(controlAssembly, DbFirstSchemaInitializer.EmbeddedSqlResourceName, controlConnStr);

            await using (var conn = new SqliteConnection(controlConnStr))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT value FROM app_settings WHERE key = 'allow_remote_delete';";
                Assert.Equal("false", (await cmd.ExecuteScalarAsync())?.ToString());

                cmd.CommandText = "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name NOT LIKE 'sqlite_%';";
                Assert.Equal(9L, Convert.ToInt64(await cmd.ExecuteScalarAsync()));
            }

            // 2. 002_init_sqlite_store.sql (run 2x + INSERT -> ON CONFLICT DO UPDATE -> DELETE -> FTS5 integrity-check)
            var storeDbPath = Path.Combine(tempDir, "store.db");
            var storeConnStr = $"Data Source={storeDbPath};Mode=ReadWriteCreate";
            var storeAssembly = typeof(SqliteMemoryStore).Assembly;

            await SqlScriptRunner.ExecuteEmbeddedScriptAsync(storeAssembly, SqliteMemoryStore.EmbeddedSqlResourceName, storeConnStr);
            await SqlScriptRunner.ExecuteEmbeddedScriptAsync(storeAssembly, SqliteMemoryStore.EmbeddedSqlResourceName, storeConnStr);

            await using (var conn = new SqliteConnection(storeConnStr))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    PRAGMA foreign_keys = ON;
                    INSERT INTO memories (namespace, id, document, category, repo_name, subdir, tags_json, tags_text, topic_key, links_json, stored_at, stored_by, updated_utc)
                    VALUES ('default', 'id-1', 'Initial SQLite FTS5 blueprint', 'blueprint', 'vaultra', '.', '["sqlite"]', 'sqlite', 'sqlite-fts', '[]', 1700000000, 'test', '2026-12-25T00:00:00Z')
                    ON CONFLICT(namespace, id) DO UPDATE SET document = excluded.document, updated_utc = excluded.updated_utc;

                    INSERT INTO memories (namespace, id, document, category, repo_name, subdir, tags_json, tags_text, topic_key, links_json, stored_at, stored_by, updated_utc)
                    VALUES ('default', 'id-1', 'Updated SQLite FTS5 blueprint with RRF', 'blueprint', 'vaultra', '.', '["sqlite","rrf"]', 'sqlite rrf', 'sqlite-fts', '[]', 1700000100, 'test', '2026-12-25T00:01:00Z')
                    ON CONFLICT(namespace, id) DO UPDATE SET document = excluded.document, tags_json = excluded.tags_json, tags_text = excluded.tags_text, stored_at = excluded.stored_at, updated_utc = excluded.updated_utc;

                    DELETE FROM memories WHERE namespace = 'default' AND id = 'id-1';
                    INSERT INTO memories_fts(memories_fts) VALUES('integrity-check');
                    """;
                await cmd.ExecuteNonQueryAsync();
            }

            // 3. 003_init_obsidian_sidecar.sql (run 2x + INSERT -> ON CONFLICT DO UPDATE -> DELETE -> FTS5 integrity-check)
            var obsidianDbPath = Path.Combine(tempDir, "obsidian.db");
            var obsidianConnStr = $"Data Source={obsidianDbPath};Mode=ReadWriteCreate";
            var obsidianAssembly = typeof(ObsidianSidecarSchema).Assembly;

            await SqlScriptRunner.ExecuteEmbeddedScriptAsync(obsidianAssembly, ObsidianSidecarSchema.EmbeddedSqlResourceName, obsidianConnStr);
            await SqlScriptRunner.ExecuteEmbeddedScriptAsync(obsidianAssembly, ObsidianSidecarSchema.EmbeddedSqlResourceName, obsidianConnStr);

            await using (var conn = new SqliteConnection(obsidianConnStr))
            {
                await conn.OpenAsync();
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = """
                    PRAGMA foreign_keys = ON;
                    INSERT INTO obsidian_files (relative_path, namespace, memory_id, content_sha256, file_mtime_unix, document, category, repo_name, subdir, tags_json, tags_text, topic_key, links_json, stored_at, stored_by, indexed_utc)
                    VALUES ('Vaultra/note-1.md', 'default', 'obs-1', 'abc123', 1700000000, 'Initial vault note', 'note', 'vault', '.', '["obsidian"]', 'obsidian', 'note-1', '[]', 1700000000, 'obsidian', '2026-12-25T00:00:00Z')
                    ON CONFLICT(relative_path) DO UPDATE SET document = excluded.document, content_sha256 = excluded.content_sha256, indexed_utc = excluded.indexed_utc;

                    INSERT INTO obsidian_files (relative_path, namespace, memory_id, content_sha256, file_mtime_unix, document, category, repo_name, subdir, tags_json, tags_text, topic_key, links_json, stored_at, stored_by, indexed_utc)
                    VALUES ('Vaultra/note-1.md', 'default', 'obs-1', 'def456', 1700000100, 'Edited vault note with wikilinks', 'note', 'vault', '.', '["obsidian","wiki"]', 'obsidian wiki', 'note-1', '["OtherNote"]', 1700000100, 'obsidian', '2026-12-25T00:01:00Z')
                    ON CONFLICT(relative_path) DO UPDATE SET document = excluded.document, content_sha256 = excluded.content_sha256, tags_json = excluded.tags_json, tags_text = excluded.tags_text, links_json = excluded.links_json, indexed_utc = excluded.indexed_utc;

                    DELETE FROM obsidian_files WHERE relative_path = 'Vaultra/note-1.md';
                    INSERT INTO obsidian_fts(obsidian_fts) VALUES('integrity-check');
                    """;
                await cmd.ExecuteNonQueryAsync();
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
    public async Task SqliteMemoryStore_SupportsUpsertDedupLexicalSemanticHybridLinksNamespacesAndDelete()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"vaultra-sqlite-store-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var dbPath = Path.Combine(tempDir, "vaultra-store.db");

        try
        {
            var opts = new VaultraOptions();
            opts.Storage.Provider = VaultraConstants.StorageProviders.Sqlite;
            opts.Storage.DefaultNamespace = "default";
            opts.Storage.Sqlite.DbPath = dbPath;

            using var store = new SqliteMemoryStore(Options.Create(opts), NullLogger<SqliteMemoryStore>.Instance);

            var health = await store.CheckHealthAsync();
            Assert.True(health.IsHealthy);
            Assert.Contains("WAL", health.Message, StringComparison.OrdinalIgnoreCase);

            var idAuth = UuidV5Helper.ComputeMemoryPointId("decision", "vaultra", ".", "OAuth v1", "oauth-pkce");
            var idSqlite = UuidV5Helper.ComputeMemoryPointId("pattern", "global", ".", "SQLite WAL pattern", "sqlite-wal");
            var idOtherNs = UuidV5Helper.ComputeMemoryPointId("note", "sandbox", ".", "Secondary namespace note", "sandbox-note");

            // Store initial record with vector + links
            await store.UpsertAsync(
                "default",
                new MemoryRecord(
                    Id: idAuth,
                    Namespace: "default",
                    Score: null,
                    Document: $"Initial OAuth 2.1 PKCE decision tracking token {idAuth}",
                    Category: "decision",
                    RepoName: "vaultra",
                    Subdir: ".",
                    Tags: ["oauth2.1", "pkce"],
                    TopicKey: "oauth-pkce",
                    Links: ["SecurityHeaders", "DirectPeerLoopback"],
                    GitTreeHash: null,
                    BlueprintFingerprint: null,
                    StoredAt: 1_700_000_100,
                    StoredBy: "test"),
                vector: [1f, 0f, 0f, 0f]);

            // Upsert same (namespace, id) -> must update cleanly without losing FTS5 sync or cascading
            await store.UpsertAsync(
                "default",
                new MemoryRecord(
                    Id: idAuth,
                    Namespace: "default",
                    Score: null,
                    Document: $"Updated OAuth 2.1 PKCE S256 decision for {idAuth} with rotating refresh families",
                    Category: "decision",
                    RepoName: "vaultra",
                    Subdir: ".",
                    Tags: ["oauth2.1", "pkce", "s256"],
                    TopicKey: "oauth-pkce",
                    Links: ["SecurityHeaders", "TokenRotation"],
                    GitTreeHash: null,
                    BlueprintFingerprint: null,
                    StoredAt: 1_700_000_200,
                    StoredBy: "test"),
                vector: [0.98f, 0.2f, 0f, 0f]);

            await store.UpsertAsync(
                "default",
                new MemoryRecord(
                    Id: idSqlite,
                    Namespace: "default",
                    Score: null,
                    Document: "Always enable SQLite WAL mode and BEGIN IMMEDIATE write transactions to avoid SQLITE_BUSY.",
                    Category: "pattern",
                    RepoName: "global",
                    Subdir: ".",
                    Tags: ["sqlite", "wal"],
                    TopicKey: "sqlite-wal",
                    Links: [],
                    GitTreeHash: null,
                    BlueprintFingerprint: null,
                    StoredAt: 1_700_000_300,
                    StoredBy: "test"),
                vector: [0f, 0f, 1f, 0f]);

            await store.UpsertAsync(
                "archive",
                new MemoryRecord(
                    Id: idOtherNs,
                    Namespace: "archive",
                    Score: null,
                    Document: "Archived experiment note isolated in secondary namespace.",
                    Category: "note",
                    RepoName: "sandbox",
                    Subdir: ".",
                    Tags: ["archive"],
                    TopicKey: "sandbox-note",
                    Links: [],
                    GitTreeHash: null,
                    BlueprintFingerprint: null,
                    StoredAt: 1_700_000_400,
                    StoredBy: "test"),
                vector: [0f, 1f, 0f, 0f]);

            // 1. Verify GetById + updated links
            var fetched = await store.GetByIdAsync("default", idAuth);
            Assert.NotNull(fetched);
            Assert.Contains("rotating refresh families", fetched.Document);
            Assert.Equal(["SecurityHeaders", "TokenRotation"], fetched.Links);

            // 2. Verify lexical FTS5 search with hyphenated UUID & dangerous FTS5 syntax chars
            var uuidHits = await store.SearchAsync(new MemorySearchRequest(
                Namespace: "default",
                QueryText: $"{idAuth} : NOT * ^",
                QueryVector: null,
                Category: "any",
                RepoName: "vaultra",
                IncludeGlobal: true,
                Limit: 5,
                MinScore: 0.0f,
                SearchMode: VaultraConstants.SearchModes.Lexical));
            Assert.NotEmpty(uuidHits);
            Assert.Equal(idAuth, uuidHits[0].Id);
            Assert.True(uuidHits[0].Score > 0);

            // 3. Verify semantic vector search respects cosine similarity & minScore
            var semanticHits = await store.SearchAsync(new MemorySearchRequest(
                Namespace: "default",
                QueryText: "unrelated lexical words",
                QueryVector: [0f, 0f, 1f, 0f],
                Category: "any",
                RepoName: "",
                IncludeGlobal: true,
                Limit: 5,
                MinScore: 0.8f,
                SearchMode: VaultraConstants.SearchModes.Semantic));
            Assert.Single(semanticHits);
            Assert.Equal(idSqlite, semanticHits[0].Id);
            Assert.InRange(semanticHits[0].Score!.Value, 0.99, 1.0);

            // 4. Verify hybrid RRF search boosts document matching both vector & lexical
            var hybridHits = await store.SearchAsync(new MemorySearchRequest(
                Namespace: "default",
                QueryText: "OAuth PKCE S256 rotating refresh",
                QueryVector: [1f, 0.15f, 0f, 0f],
                Category: "any",
                RepoName: "vaultra",
                IncludeGlobal: true,
                Limit: 5,
                MinScore: 0.72f,
                SearchMode: VaultraConstants.SearchModes.Hybrid));
            Assert.NotEmpty(hybridHits);
            Assert.Equal(idAuth, hybridHits[0].Id);
            Assert.True(hybridHits[0].Score >= 0.9);

            // 5. Verify namespace listing & counts
            var namespaces = await store.ListNamespacesAsync();
            Assert.Equal(2, namespaces.Count);
            Assert.Equal("default", namespaces[0].Name);
            Assert.Equal(2, namespaces[0].Count);
            Assert.Equal(4, namespaces[0].VectorSize);
            Assert.Equal("archive", namespaces[1].Name);
            Assert.Equal(1, namespaces[1].Count);

            // 6. Verify browse pagination
            var page1 = await store.BrowseAsync(new MemoryBrowseRequest("default", Limit: 1, Sort: "newest"));
            Assert.Single(page1.Records);
            Assert.Equal(idSqlite, page1.Records[0].Id);
            Assert.NotNull(page1.NextOffset);

            var page2 = await store.BrowseAsync(new MemoryBrowseRequest("default", Limit: 1, Offset: page1.NextOffset, Sort: "newest"));
            Assert.Single(page2.Records);
            Assert.Equal(idAuth, page2.Records[0].Id);
            Assert.Null(page2.NextOffset);

            // 7. Verify delete + FTS5 integrity check
            Assert.True(await store.DeleteAsync("default", idAuth));
            Assert.False(await store.DeleteAsync("default", idAuth));
            Assert.Null(await store.GetByIdAsync("default", idAuth));

            await using var verifyConn = new SqliteConnection($"Data Source={dbPath}");
            await verifyConn.OpenAsync();
            await using var verifyCmd = verifyConn.CreateCommand();
            verifyCmd.CommandText = "INSERT INTO memories_fts(memories_fts) VALUES('integrity-check');";
            await verifyCmd.ExecuteNonQueryAsync();

            verifyCmd.CommandText = "SELECT COUNT(*) FROM memory_links WHERE source_id = @id;";
            verifyCmd.Parameters.AddWithValue("@id", idAuth);
            Assert.Equal(0L, Convert.ToInt64(await verifyCmd.ExecuteScalarAsync()));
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
    public async Task SqliteMemoryStore_DeleteManyAsync_RemovesMemoriesVectorsLinksAndKeepsFts5Integrity()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"vaultra-sqlite-batchdel-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        var dbPath = Path.Combine(tempDir, "vaultra-store.db");

        try
        {
            var opts = new VaultraOptions();
            opts.Storage.Provider = VaultraConstants.StorageProviders.Sqlite;
            opts.Storage.DefaultNamespace = "default";
            opts.Storage.Sqlite.DbPath = dbPath;

            using var store = new SqliteMemoryStore(Options.Create(opts), NullLogger<SqliteMemoryStore>.Instance);

            // Empty list returns 0
            Assert.Equal(0, await store.DeleteManyAsync("default", []));

            // EnsureNamespace registers explicit empty namespace while unknown returns null
            Assert.Null(await store.GetNamespaceInfoAsync("never-created"));
            await store.EnsureNamespaceAsync("team-beta", null);
            var teamNs = await store.GetNamespaceInfoAsync("team-beta");
            Assert.NotNull(teamNs);
            Assert.Equal(0, teamNs.Count);

            var id1 = UuidV5Helper.ComputeMemoryPointId("note", "repo", ".", "Batch item 1", "b1");
            var id2 = UuidV5Helper.ComputeMemoryPointId("note", "repo", ".", "Batch item 2", "b2");
            var id3 = UuidV5Helper.ComputeMemoryPointId("note", "repo", ".", "Batch item 3", "b3");

            foreach (var (id, doc, link) in new[] { (id1, "First batch doc", "LinkA"), (id2, "Second batch doc", "LinkB"), (id3, "Third batch doc", "LinkC") })
            {
                await store.UpsertAsync(
                    "default",
                    new MemoryRecord(id, "default", null, doc, "note", "repo", ".", ["batch"], id, [link], null, null, 1_700_000_500, "test"),
                    vector: [1f, 0f, 0f, 0f]);
            }

            var deleted = await store.DeleteManyAsync("default", [id1, id2, "nonexistent-id", id1]);
            Assert.Equal(2, deleted);
            Assert.Null(await store.GetByIdAsync("default", id1));
            Assert.Null(await store.GetByIdAsync("default", id2));
            Assert.NotNull(await store.GetByIdAsync("default", id3));

            await using var conn = new SqliteConnection($"Data Source={dbPath}");
            await conn.OpenAsync();
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO memories_fts(memories_fts) VALUES('integrity-check');";
            await cmd.ExecuteNonQueryAsync();

            cmd.CommandText = "SELECT COUNT(*) FROM memory_links WHERE source_id IN (@p1, @p2);";
            cmd.Parameters.AddWithValue("@p1", id1);
            cmd.Parameters.AddWithValue("@p2", id2);
            Assert.Equal(0L, Convert.ToInt64(await cmd.ExecuteScalarAsync()));

            cmd.CommandText = "SELECT COUNT(*) FROM memory_vectors WHERE memory_id IN (@p1, @p2);";
            Assert.Equal(0L, Convert.ToInt64(await cmd.ExecuteScalarAsync()));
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
}
