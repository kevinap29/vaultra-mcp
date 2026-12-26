using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using ModelContextProtocol.Client;
using VaultraMcp.Core.Common;
using VaultraMcp.Core.Common.Security;
using VaultraMcp.Server;
using Xunit;

namespace VaultraMcp.Tests;

public sealed class StdioAndCliTests
{
    [Fact]
    public async Task CliCommands_InitHashPassphraseDoctorAndDownloadVerification_WorkCleanly()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"vaultra-cli-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var configPath = Path.Combine(tempDir, "vaultra.json");

            // 1. init creates valid JSON config and refuses overwrite without --force
            var initOut = new StringWriter();
            var initErr = new StringWriter();
            var initCode = await CliCommands.ExecuteAsync(
                ["init", "--provider", "sqlite", "--embedding", "none", "--output", configPath],
                initOut,
                initErr);
            Assert.Equal(0, initCode);
            Assert.True(File.Exists(configPath));
            Assert.Contains("Created Vaultra MCP config", initOut.ToString());

            var dupCode = await CliCommands.ExecuteAsync(
                ["init", "--provider", "sqlite", "--embedding", "none", "--output", configPath],
                new StringWriter(),
                initErr);
            Assert.Equal(1, dupCode);

            // Rewrite paths inside tempDir so doctor runs completely isolated
            var jsonNode = JsonDocument.Parse(await File.ReadAllTextAsync(configPath));
            Assert.Equal("sqlite", jsonNode.RootElement.GetProperty("Vaultra").GetProperty("Storage").GetProperty("Provider").GetString());

            var isolatedConfig = Path.Combine(tempDir, "vaultra-isolated.json");
            await File.WriteAllTextAsync(isolatedConfig, JsonSerializer.Serialize(new
            {
                Vaultra = new
                {
                    ControlPlaneSqlitePath = Path.Combine(tempDir, "control.db"),
                    Storage = new
                    {
                        Provider = "sqlite",
                        DefaultNamespace = "default",
                        Sqlite = new { DbPath = Path.Combine(tempDir, "store.db") }
                    },
                    Embedding = new { Provider = "none" }
                }
            }));

            // 2. hash-passphrase supports positional arg (with stderr warning), --stdin, and redirected stdin
            var hashOut = new StringWriter();
            var hashErr = new StringWriter();
            var hashCode = await CliCommands.ExecuteAsync(["hash-passphrase", "cli-secret-pass!"], hashOut, hashErr);
            Assert.Equal(0, hashCode);
            var hash = hashOut.ToString().Trim();
            Assert.StartsWith("pbkdf2-sha256$", hash);
            Assert.True(CryptoTokenHelper.VerifyPassphrasePbkdf2("cli-secret-pass!", hash));
            Assert.Contains("shell history", hashErr.ToString(), StringComparison.OrdinalIgnoreCase);

            var stdinOut = new StringWriter();
            var stdinErr = new StringWriter();
            var stdinCode = await CliCommands.ExecuteAsync(
                ["hash-passphrase", "--stdin"],
                stdinOut,
                stdinErr,
                stdin: new StringReader("stdin-secret-pass-2026!\n"));
            Assert.Equal(0, stdinCode);
            Assert.Equal(string.Empty, stdinErr.ToString());
            var stdinHash = stdinOut.ToString().Trim();
            Assert.StartsWith("pbkdf2-sha256$", stdinHash);
            Assert.True(CryptoTokenHelper.VerifyPassphrasePbkdf2("stdin-secret-pass-2026!", stdinHash));

            var implicitStdinOut = new StringWriter();
            var implicitStdinErr = new StringWriter();
            var implicitStdinCode = await CliCommands.ExecuteAsync(
                ["hash-passphrase"],
                implicitStdinOut,
                implicitStdinErr,
                stdin: new StringReader("redirected-stdin-pass!\r\n"));
            Assert.Equal(0, implicitStdinCode);
            Assert.True(CryptoTokenHelper.VerifyPassphrasePbkdf2("redirected-stdin-pass!", implicitStdinOut.ToString().Trim()));

            var emptyStdinErr = new StringWriter();
            var emptyStdinCode = await CliCommands.ExecuteAsync(
                ["hash-passphrase", "--stdin"],
                new StringWriter(),
                emptyStdinErr,
                stdin: new StringReader(string.Empty));
            Assert.Equal(1, emptyStdinCode);
            Assert.Contains("No passphrase received", emptyStdinErr.ToString());

            // 3. doctor validates isolated SQLite control plane + storage + embedding
            var doctorOut = new StringWriter();
            var doctorErr = new StringWriter();
            var doctorCode = await CliCommands.ExecuteAsync(["doctor", "--config", isolatedConfig], doctorOut, doctorErr);
            Assert.Equal(0, doctorCode);
            var doctorText = doctorOut.ToString();
            Assert.Contains("[PASS] Control Plane SQLite", doctorText);
            Assert.Contains("[PASS] Storage (sqlite)", doctorText);
            Assert.Contains("[PASS] Embedding (none/none", doctorText);

            // 4. DownloadAndVerifyFileAsync enforces HTTPS + SHA-256 fail-closed + skip on verified
            var payloadBytes = Encoding.UTF8.GetBytes("verified-onnx-test-payload-0123456789");
            var expectedSha = Convert.ToHexString(SHA256.HashData(payloadBytes)).ToLowerInvariant();
            var wrongSha = new string('a', 64);

            using var mockHttp = new HttpClient(new DelegateHttpMessageHandler((_, _) =>
                Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new ByteArrayContent(payloadBytes)
                })));

            var dlFile = Path.Combine(tempDir, "model_test.bin");
            var errBuf = new StringWriter();

            // Non-HTTPS refused
            Assert.False(await CliCommands.DownloadAndVerifyFileAsync(
                mockHttp, "http://insecure.example/model.onnx", dlFile, 10, expectedSha, force: false, new StringWriter(), errBuf, CancellationToken.None));
            Assert.Contains("Refusing non-HTTPS URL", errBuf.ToString());

            // SHA-256 mismatch fails closed and leaves no .tmp or destination file
            Assert.False(await CliCommands.DownloadAndVerifyFileAsync(
                mockHttp, "https://huggingface.co/model.onnx", dlFile, 10, wrongSha, force: false, new StringWriter(), new StringWriter(), CancellationToken.None));
            Assert.False(File.Exists(dlFile));
            Assert.False(File.Exists(dlFile + ".tmp"));

            // Matching SHA-256 succeeds and skips on second run
            var okOut = new StringWriter();
            Assert.True(await CliCommands.DownloadAndVerifyFileAsync(
                mockHttp, "https://huggingface.co/model.onnx", dlFile, 10, expectedSha, force: false, okOut, new StringWriter(), CancellationToken.None));
            Assert.True(File.Exists(dlFile));
            Assert.Contains("[ok]", okOut.ToString());

            var skipOut = new StringWriter();
            Assert.True(await CliCommands.DownloadAndVerifyFileAsync(
                mockHttp, "https://huggingface.co/model.onnx", dlFile, 10, expectedSha, force: false, skipOut, new StringWriter(), CancellationToken.None));
            Assert.Contains("[skip]", skipOut.ToString());

            // 5. mirror-sync CLI subcommand reconciles primary store into target mirror directory
            var mirrorTargetDir = Path.Combine(tempDir, "cli-mirror");
            var mirrorConfig = Path.Combine(tempDir, "vaultra-mirror.json");
            await File.WriteAllTextAsync(mirrorConfig, JsonSerializer.Serialize(new
            {
                Vaultra = new
                {
                    ControlPlaneSqlitePath = Path.Combine(tempDir, "control.db"),
                    Storage = new
                    {
                        Provider = "sqlite",
                        DefaultNamespace = "default",
                        Sqlite = new { DbPath = Path.Combine(tempDir, "store.db") }
                    },
                    Mirror = new
                    {
                        Obsidian = new
                        {
                            Enabled = true,
                            TargetPath = mirrorTargetDir,
                            Preset = "obsidian",
                            IncludeWikilinks = true,
                            DeleteRemovedFiles = true
                        }
                    },
                    Embedding = new { Provider = "none" }
                }
            }));

            var mirrorOut = new StringWriter();
            var mirrorErr = new StringWriter();
            var mirrorCode = await CliCommands.ExecuteAsync(["mirror-sync", "--namespace", "default", "--config", mirrorConfig], mirrorOut, mirrorErr);
            Assert.Equal(0, mirrorCode);
            Assert.Contains("Mirror sync completed", mirrorOut.ToString());

            // 6. --version / -v / version print vaultra v<Current> and exit 0
            Assert.Equal("1.2.3-rc.1", VaultraVersion.NormalizeInformationalVersion("1.2.3-rc.1+abcdef0"));
            foreach (var flag in new[] { "--version", "-v", "version" })
            {
                Assert.True(CliCommands.IsCliSubcommand([flag]));
                var verOut = new StringWriter();
                var verCode = await CliCommands.ExecuteAsync([flag], verOut, new StringWriter());
                Assert.Equal(0, verCode);
                Assert.Equal($"vaultra v{VaultraVersion.Current}", verOut.ToString().Trim());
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
    public async Task StdioTransport_EndToEndChildProcess_EmitsPureJsonRpcOnStdoutWithZeroLogPollution()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"vaultra-stdio-e2e-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var configPath = Path.Combine(tempDir, "vaultra-stdio.json");
            await File.WriteAllTextAsync(configPath, JsonSerializer.Serialize(new
            {
                Vaultra = new
                {
                    Mode = "stdio",
                    AllowStdioDelete = true,
                    ControlPlaneSqlitePath = Path.Combine(tempDir, "control.db"),
                    Storage = new
                    {
                        Provider = "sqlite",
                        DefaultNamespace = "default",
                        Sqlite = new { DbPath = Path.Combine(tempDir, "store.db") }
                    },
                    Embedding = new { Provider = "none" }
                }
            }));

            var serverDll = typeof(Program).Assembly.Location;
            Assert.True(File.Exists(serverDll), $"Server assembly not found at '{serverDll}'.");
            Assert.Equal("vaultra.dll", Path.GetFileName(serverDll));

            var psi = new ProcessStartInfo
            {
                FileName = "dotnet",
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add(serverDll);
            psi.ArgumentList.Add("--stdio");
            psi.ArgumentList.Add("--config");
            psi.ArgumentList.Add(configPath);

            using var proc = Process.Start(psi);
            Assert.NotNull(proc);

            var stderrTask = proc.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));

            try
            {
                async Task<JsonDocument> RpcAsync(object payload)
                {
                    var line = JsonSerializer.Serialize(payload);
                    await proc.StandardInput.WriteLineAsync(line.AsMemory(), cts.Token);
                    await proc.StandardInput.FlushAsync(cts.Token);

                    while (true)
                    {
                        var responseLine = await proc.StandardOutput.ReadLineAsync(cts.Token);
                        Assert.NotNull(responseLine);
                        if (string.IsNullOrWhiteSpace(responseLine))
                        {
                            continue;
                        }

                        // CRITICAL AC-06: EVERY non-empty line on stdout MUST be valid JSON-RPC 2.0 (zero log pollution!)
                        var doc = JsonDocument.Parse(responseLine);
                        Assert.Equal("2.0", doc.RootElement.GetProperty("jsonrpc").GetString());
                        return doc;
                    }
                }

                // 1. initialize
                using (var initResp = await RpcAsync(new
                {
                    jsonrpc = "2.0",
                    id = 1,
                    method = "initialize",
                    @params = new
                    {
                        protocolVersion = "2024-11-05",
                        capabilities = new { },
                        clientInfo = new { name = "vaultra-stdio-test", version = "1.0.0" }
                    }
                }))
                {
                    Assert.Equal("vaultra", initResp.RootElement.GetProperty("result").GetProperty("serverInfo").GetProperty("name").GetString());
                }

                // 2. notifications/initialized
                await proc.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","method":"notifications/initialized"}""".AsMemory(), cts.Token);
                await proc.StandardInput.FlushAsync(cts.Token);

                // 3. tools/list
                using (var toolsResp = await RpcAsync(new { jsonrpc = "2.0", id = 2, method = "tools/list", @params = new { } }))
                {
                    var names = toolsResp.RootElement.GetProperty("result").GetProperty("tools")
                        .EnumerateArray()
                        .Select(t => t.GetProperty("name").GetString())
                        .ToHashSet(StringComparer.Ordinal);
                    Assert.Equal(9, names.Count);
                    Assert.Contains("memory_search", names);
                    Assert.Contains("memory_store", names);
                    Assert.Contains("memory_forget", names);
                    Assert.Contains("memory_status", names);
                    Assert.Contains("memory_list", names);
                    Assert.Contains("memory_get", names);
                    Assert.Contains("memory_forget_batch", names);
                    Assert.Contains("memory_namespaces", names);
                    Assert.Contains("memory_namespace_create", names);
                    Assert.DoesNotContain("memory_namespace_delete", names);
                }

                // 4. memory_status (both Content[0] text JSON and StructuredContent)
                using (var statusResp = await RpcAsync(new
                {
                    jsonrpc = "2.0",
                    id = 3,
                    method = "tools/call",
                    @params = new { name = "memory_status", arguments = new { } }
                }))
                {
                    var resultEl = statusResp.RootElement.GetProperty("result");
                    var text = resultEl.GetProperty("content")[0].GetProperty("text").GetString()!;
                    using var inner = JsonDocument.Parse(text);
                    Assert.Equal(VaultraVersion.Current, inner.RootElement.GetProperty("version").GetString());
                    Assert.Equal("sqlite", inner.RootElement.GetProperty("provider").GetString());
                    Assert.Equal("none", inner.RootElement.GetProperty("embedding_provider").GetString());
                    Assert.True(inner.RootElement.GetProperty("delete_enabled").GetBoolean());

                    var structured = resultEl.GetProperty("structuredContent");
                    Assert.Equal(VaultraVersion.Current, structured.GetProperty("version").GetString());
                    Assert.True(structured.GetProperty("delete_enabled").GetBoolean());
                }

                // 5. memory_store
                string pointId;
                using (var storeResp = await RpcAsync(new
                {
                    jsonrpc = "2.0",
                    id = 4,
                    method = "tools/call",
                    @params = new
                    {
                        name = "memory_store",
                        arguments = new
                        {
                            content = "Stdio transport runs cleanly with zero stdout log pollution.",
                            category = "pattern",
                            repo_name = "vaultra",
                            topic_key = "stdio-clean-stdout"
                        }
                    }
                }))
                {
                    var text = storeResp.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
                    using var inner = JsonDocument.Parse(text);
                    Assert.Equal("stored", inner.RootElement.GetProperty("status").GetString());
                    pointId = inner.RootElement.GetProperty("point_id").GetString()!;
                }

                // 6. memory_search
                using (var searchResp = await RpcAsync(new
                {
                    jsonrpc = "2.0",
                    id = 5,
                    method = "tools/call",
                    @params = new
                    {
                        name = "memory_search",
                        arguments = new { query = "zero stdout log pollution" }
                    }
                }))
                {
                    var text = searchResp.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
                    using var inner = JsonDocument.Parse(text);
                    Assert.Equal(1, inner.RootElement.GetProperty("hits").GetArrayLength());
                    Assert.Equal(pointId, inner.RootElement.GetProperty("hits")[0].GetProperty("point_id").GetString());
                }

                // 7. memory_forget (allowed in stdio via AllowStdioDelete=true, two-step confirm=false then confirm=true)
                using (var previewResp = await RpcAsync(new
                {
                    jsonrpc = "2.0",
                    id = 6,
                    method = "tools/call",
                    @params = new { name = "memory_forget", arguments = new { point_id = pointId, confirm = false } }
                }))
                {
                    var text = previewResp.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
                    Assert.Contains("confirmation_required", text);
                }

                using (var delResp = await RpcAsync(new
                {
                    jsonrpc = "2.0",
                    id = 7,
                    method = "tools/call",
                    @params = new { name = "memory_forget", arguments = new { point_id = pointId, confirm = true } }
                }))
                {
                    var text = delResp.RootElement.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
                    Assert.Contains("deleted", text);
                }

                // Close stdin to trigger graceful stdio host shutdown
                proc.StandardInput.Close();
                await proc.WaitForExitAsync(cts.Token);
                _ = await stderrTask;
            }
            finally
            {
                if (!proc.HasExited)
                {
                    try
                    {
                        proc.Kill(entireProcessTree: true);
                    }
                    catch
                    {
                    }
                }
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
    public async Task StdioClient_ListToolsAsync_ExposesExpectedAnnotationsAndBehavioralDescriptions()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"vaultra-stdio-meta-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var configPath = Path.Combine(tempDir, "vaultra-stdio-meta.json");
            await File.WriteAllTextAsync(configPath, JsonSerializer.Serialize(new
            {
                Vaultra = new
                {
                    Mode = "stdio",
                    ControlPlaneSqlitePath = Path.Combine(tempDir, "control.db"),
                    Storage = new
                    {
                        Provider = "sqlite",
                        DefaultNamespace = "default",
                        Sqlite = new { DbPath = Path.Combine(tempDir, "store.db") }
                    },
                    Embedding = new { Provider = "none" }
                }
            }));

            var serverDll = typeof(Program).Assembly.Location;
            Assert.True(File.Exists(serverDll), $"Server assembly not found at '{serverDll}'.");

            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            var transport = new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = "vaultra-stdio-meta-test",
                Command = "dotnet",
                Arguments = [serverDll, "--stdio", "--config", configPath]
            });

            await using var client = await McpClient.CreateAsync(transport, cancellationToken: cts.Token);
            Assert.NotNull(client.ServerInstructions);
            Assert.Contains("memory_list", client.ServerInstructions, StringComparison.Ordinal);
            Assert.Contains("memory_get", client.ServerInstructions, StringComparison.Ordinal);
            Assert.Contains("memory_forget_batch", client.ServerInstructions, StringComparison.Ordinal);
            Assert.Contains("memory_namespaces", client.ServerInstructions, StringComparison.Ordinal);
            Assert.Contains("memory_namespace_create", client.ServerInstructions, StringComparison.Ordinal);

            var tools = await client.ListToolsAsync(cancellationToken: cts.Token);
            var byName = tools.ToDictionary(t => t.Name, StringComparer.Ordinal);

            Assert.Equal(9, byName.Count);
            Assert.DoesNotContain("memory_namespace_delete", byName.Keys);

            // Every single tool must advertise a valid object OutputSchema
            foreach (var tool in tools)
            {
                Assert.True(tool.ProtocolTool.OutputSchema.HasValue, $"Tool '{tool.Name}' missing OutputSchema.");
                var outSchema = tool.ProtocolTool.OutputSchema.Value;
                Assert.Equal("object", outSchema.GetProperty("type").GetString());
                Assert.True(outSchema.TryGetProperty("properties", out _), $"Tool '{tool.Name}' OutputSchema missing properties.");
            }

            // 1. memory_search
            var search = Assert.Contains("memory_search", byName);
            var searchAnn = search.ProtocolTool.Annotations;
            Assert.NotNull(searchAnn);
            Assert.Equal("Search Memories", searchAnn.Title);
            Assert.True(searchAnn.ReadOnlyHint);
            Assert.False(searchAnn.DestructiveHint);
            Assert.True(searchAnn.IdempotentHint);
            Assert.False(searchAnn.OpenWorldHint);
            Assert.Contains("Read-only", search.Description, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("search_mode", search.Description, StringComparison.Ordinal);
            Assert.Contains("include_global", search.Description, StringComparison.Ordinal);
            Assert.Contains("min_score", search.Description, StringComparison.Ordinal);
            Assert.Contains("descending", search.Description, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("hits: []", search.Description, StringComparison.Ordinal);
            var searchProps = search.ProtocolTool.InputSchema.GetProperty("properties");
            Assert.Equal(1, searchProps.GetProperty("query").GetProperty("minLength").GetInt32());
            Assert.Equal(4000, searchProps.GetProperty("query").GetProperty("maxLength").GetInt32());
            Assert.Equal(1, searchProps.GetProperty("limit").GetProperty("minimum").GetInt32());
            Assert.Equal(20, searchProps.GetProperty("limit").GetProperty("maximum").GetInt32());
            Assert.Equal(0.0, searchProps.GetProperty("min_score").GetProperty("minimum").GetDouble());
            Assert.Equal(1.0, searchProps.GetProperty("min_score").GetProperty("maximum").GetDouble());
            Assert.Equal(
                new[] { "auto", "hybrid", "semantic", "lexical" },
                searchProps.GetProperty("search_mode").GetProperty("enum").EnumerateArray().Select(e => e.GetString()).ToArray());

            // 2. memory_store
            var store = Assert.Contains("memory_store", byName);
            var storeAnn = store.ProtocolTool.Annotations;
            Assert.NotNull(storeAnn);
            Assert.Equal("Store Memory", storeAnn.Title);
            Assert.False(storeAnn.ReadOnlyHint);
            Assert.False(storeAnn.DestructiveHint);
            Assert.True(storeAnn.IdempotentHint);
            Assert.False(storeAnn.OpenWorldHint);
            Assert.Contains("Secret-Guard", store.Description, StringComparison.Ordinal);
            Assert.Contains("IsError=true", store.Description, StringComparison.Ordinal);
            Assert.Contains("UUIDv5", store.Description, StringComparison.Ordinal);
            Assert.Contains("overwrites/replaces", store.Description, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("Obsidian Mode B", store.Description, StringComparison.Ordinal);
            Assert.Contains("Bearer auth", store.Description, StringComparison.OrdinalIgnoreCase);
            var storeProps = store.ProtocolTool.InputSchema.GetProperty("properties");
            Assert.Equal(1, storeProps.GetProperty("content").GetProperty("minLength").GetInt32());
            Assert.Equal(32000, storeProps.GetProperty("content").GetProperty("maxLength").GetInt32());
            Assert.Equal(50, storeProps.GetProperty("tags").GetProperty("maxItems").GetInt32());
            Assert.Equal(100, storeProps.GetProperty("links").GetProperty("maxItems").GetInt32());

            // 3. memory_forget
            var forget = Assert.Contains("memory_forget", byName);
            var forgetAnn = forget.ProtocolTool.Annotations;
            Assert.NotNull(forgetAnn);
            Assert.Equal("Forget Memory", forgetAnn.Title);
            Assert.False(forgetAnn.ReadOnlyHint);
            Assert.True(forgetAnn.DestructiveHint);
            Assert.True(forgetAnn.IdempotentHint);
            Assert.False(forgetAnn.OpenWorldHint);
            Assert.Contains("AllowRemoteDelete=true", forget.Description, StringComparison.Ordinal);
            Assert.Contains("confirm=false", forget.Description, StringComparison.Ordinal);
            Assert.Contains("confirm=true", forget.Description, StringComparison.Ordinal);
            Assert.Contains("DeleteRemovedFiles", forget.Description, StringComparison.Ordinal);
            Assert.Contains("IsError=true", forget.Description, StringComparison.Ordinal);
            var forgetProps = forget.ProtocolTool.InputSchema.GetProperty("properties");
            Assert.Equal(1, forgetProps.GetProperty("point_id").GetProperty("minLength").GetInt32());
            Assert.Equal(128, forgetProps.GetProperty("point_id").GetProperty("maxLength").GetInt32());

            // 4. memory_status
            var status = Assert.Contains("memory_status", byName);
            var statusAnn = status.ProtocolTool.Annotations;
            Assert.NotNull(statusAnn);
            Assert.Equal("Memory Server Status", statusAnn.Title);
            Assert.True(statusAnn.ReadOnlyHint);
            Assert.False(statusAnn.DestructiveHint);
            Assert.True(statusAnn.IdempotentHint);
            Assert.False(statusAnn.OpenWorldHint);
            Assert.Contains("read-only", status.Description, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("allowed_categories", status.Description, StringComparison.Ordinal);
            Assert.Contains("delete_enabled", status.Description, StringComparison.Ordinal);
            Assert.Contains("capabilities", status.Description, StringComparison.Ordinal);
            Assert.True(status.ProtocolTool.OutputSchema!.Value.GetProperty("properties").TryGetProperty("delete_enabled", out _));

            // 5. memory_list
            var listTool = Assert.Contains("memory_list", byName);
            var listAnn = listTool.ProtocolTool.Annotations;
            Assert.NotNull(listAnn);
            Assert.Equal("List Memories", listAnn.Title);
            Assert.True(listAnn.ReadOnlyHint);
            Assert.False(listAnn.DestructiveHint);
            Assert.True(listAnn.IdempotentHint);
            Assert.False(listAnn.OpenWorldHint);
            var listProps = listTool.ProtocolTool.InputSchema.GetProperty("properties");
            Assert.Equal(1, listProps.GetProperty("limit").GetProperty("minimum").GetInt32());
            Assert.Equal(100, listProps.GetProperty("limit").GetProperty("maximum").GetInt32());
            Assert.Equal(
                new[] { "newest", "oldest", "repo_asc" },
                listProps.GetProperty("sort").GetProperty("enum").EnumerateArray().Select(e => e.GetString()).ToArray());
            Assert.Equal(256, listProps.GetProperty("query").GetProperty("maxLength").GetInt32());

            // 6. memory_get
            var getTool = Assert.Contains("memory_get", byName);
            var getAnn = getTool.ProtocolTool.Annotations;
            Assert.NotNull(getAnn);
            Assert.Equal("Get Memory By ID", getAnn.Title);
            Assert.True(getAnn.ReadOnlyHint);
            Assert.False(getAnn.DestructiveHint);
            Assert.True(getAnn.IdempotentHint);
            Assert.False(getAnn.OpenWorldHint);
            var getProps = getTool.ProtocolTool.InputSchema.GetProperty("properties");
            Assert.Equal(1, getProps.GetProperty("point_id").GetProperty("minLength").GetInt32());
            Assert.Equal(128, getProps.GetProperty("point_id").GetProperty("maxLength").GetInt32());

            // 7. memory_forget_batch
            var forgetBatch = Assert.Contains("memory_forget_batch", byName);
            var forgetBatchAnn = forgetBatch.ProtocolTool.Annotations;
            Assert.NotNull(forgetBatchAnn);
            Assert.Equal("Forget Memories (Batch)", forgetBatchAnn.Title);
            Assert.False(forgetBatchAnn.ReadOnlyHint);
            Assert.True(forgetBatchAnn.DestructiveHint);
            Assert.True(forgetBatchAnn.IdempotentHint);
            Assert.False(forgetBatchAnn.OpenWorldHint);
            var forgetBatchProps = forgetBatch.ProtocolTool.InputSchema.GetProperty("properties");
            Assert.Equal(1, forgetBatchProps.GetProperty("point_ids").GetProperty("minItems").GetInt32());
            Assert.Equal(50, forgetBatchProps.GetProperty("point_ids").GetProperty("maxItems").GetInt32());

            // 8. memory_namespaces
            var namespacesTool = Assert.Contains("memory_namespaces", byName);
            var namespacesAnn = namespacesTool.ProtocolTool.Annotations;
            Assert.NotNull(namespacesAnn);
            Assert.Equal("List Namespaces", namespacesAnn.Title);
            Assert.True(namespacesAnn.ReadOnlyHint);
            Assert.False(namespacesAnn.DestructiveHint);
            Assert.True(namespacesAnn.IdempotentHint);
            Assert.False(namespacesAnn.OpenWorldHint);
            Assert.Equal(64, namespacesTool.ProtocolTool.InputSchema.GetProperty("properties").GetProperty("namespace").GetProperty("maxLength").GetInt32());

            // 9. memory_namespace_create
            var createNsTool = Assert.Contains("memory_namespace_create", byName);
            var createNsAnn = createNsTool.ProtocolTool.Annotations;
            Assert.NotNull(createNsAnn);
            Assert.Equal("Create Namespace", createNsAnn.Title);
            Assert.False(createNsAnn.ReadOnlyHint);
            Assert.False(createNsAnn.DestructiveHint);
            Assert.True(createNsAnn.IdempotentHint);
            Assert.False(createNsAnn.OpenWorldHint);
            var createNsProps = createNsTool.ProtocolTool.InputSchema.GetProperty("properties");
            Assert.Equal(1, createNsProps.GetProperty("namespace").GetProperty("minLength").GetInt32());
            Assert.Equal(64, createNsProps.GetProperty("namespace").GetProperty("maxLength").GetInt32());

            // Verify CallToolAsync populates BOTH Content[0] JSON text AND StructuredContent across new tools!
            var createNsCall = await client.CallToolAsync(
                "memory_namespace_create",
                new Dictionary<string, object?> { ["namespace"] = "stdio-project" },
                cancellationToken: cts.Token);
            Assert.False(createNsCall.IsError ?? false);
            Assert.True(createNsCall.StructuredContent.HasValue);
            Assert.Equal("created", createNsCall.StructuredContent.Value.GetProperty("status").GetString());
            var createNsText = Assert.IsType<ModelContextProtocol.Protocol.TextContentBlock>(Assert.Single(createNsCall.Content)).Text;
            using (var parsed = JsonDocument.Parse(createNsText))
            {
                Assert.Equal("created", parsed.RootElement.GetProperty("status").GetString());
                Assert.Equal("stdio-project", parsed.RootElement.GetProperty("namespace").GetProperty("name").GetString());
            }

            var statusCall = await client.CallToolAsync("memory_status", new Dictionary<string, object?>(), cancellationToken: cts.Token);
            Assert.False(statusCall.IsError ?? false);
            Assert.True(statusCall.StructuredContent.HasValue);
            Assert.Equal(VaultraVersion.Current, statusCall.StructuredContent.Value.GetProperty("version").GetString());
            Assert.False(statusCall.StructuredContent.Value.GetProperty("delete_enabled").GetBoolean());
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
