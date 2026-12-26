using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using VaultraMcp.Abstractions;
using VaultraMcp.Core.Common;
using VaultraMcp.Core.Common.Markdown;
using VaultraMcp.Core.Common.Security;

namespace VaultraMcp.Providers.Obsidian;

/// <summary>
/// Mode B — One-Way Obsidian / Markdown <see cref="IMemoryMirror"/> projection.
/// Writes clean YAML frontmatter + Markdown + <c>[[wikilinks]]</c> files from any primary store
/// (<c>sqlite</c> or <c>qdrant</c>) while NEVER deleting unrelated human-authored notes that lack Vaultra frontmatter provenance.
/// </summary>
public sealed class ObsidianMemoryMirror : IMemoryMirror, IDisposable
{
    private readonly VaultraOptions _rootOptions;
    private readonly ObsidianMirrorOptions _options;
    private readonly ILogger<ObsidianMemoryMirror> _logger;
    private readonly Lock _stateLock = new();
    private readonly SemaphoreSlim _ioLock = new(1, 1);

    private DateTime? _lastSyncUtc;
    private int _syncedCount;
    private string? _lastError;
    private volatile bool _disposed;

    public ObsidianMemoryMirror(
        IOptions<VaultraOptions> options,
        ILogger<ObsidianMemoryMirror> logger)
    {
        _rootOptions = options.Value;
        _options = _rootOptions.Mirror.Obsidian;
        _logger = logger;
    }

    public string MirrorId => VaultraConstants.StorageProviders.Obsidian;

    public bool IsEnabled => _options.Enabled && !string.IsNullOrWhiteSpace(_options.TargetPath);

    public MirrorStatusDto GetStatus()
    {
        lock (_stateLock)
        {
            return new MirrorStatusDto(
                Enabled: IsEnabled,
                MirrorId: MirrorId,
                TargetPath: string.IsNullOrWhiteSpace(_options.TargetPath) ? null : _options.TargetPath.Trim(),
                Preset: _options.Preset,
                LastSyncUtc: _lastSyncUtc,
                SyncedCount: _syncedCount,
                LastError: _lastError);
        }
    }

    public async Task OnStoredAsync(string namespaceName, MemoryRecord record, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(record);
        if (!IsEnabled)
        {
            return;
        }

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var (mirrorRoot, targetDir) = ResolveTargetDirectory(namespaceName);
            VaultPathGuard.EnsureNoSymlinkEscape(mirrorRoot, targetDir, allowExactRoot: true);
            Directory.CreateDirectory(targetDir);

            var managedMap = await ScanManagedFilesAsync(mirrorRoot, targetDir, ct).ConfigureAwait(false);
            var desiredFileName = MarkdownMemoryCodec.BuildSafeFileName(record);
            var desiredFullPath = VaultPathGuard.ResolveSafeChildPath(targetDir, desiredFileName);
            VaultPathGuard.EnsureNoSymlinkEscape(mirrorRoot, desiredFullPath);

            var markdown = MarkdownMemoryCodec.Serialize(
                record with { Namespace = string.IsNullOrWhiteSpace(namespaceName) ? record.Namespace : namespaceName.Trim() },
                includeWikilinks: _options.IncludeWikilinks,
                preset: _options.Preset);

            await WriteFileAtomicallyAsync(mirrorRoot, desiredFullPath, markdown, ct).ConfigureAwait(false);

            // Remove previous managed file if topic/category changed filename for the same record ID
            if (managedMap.TryGetValue(record.Id, out var previousPath) &&
                !string.Equals(Path.GetFullPath(previousPath), Path.GetFullPath(desiredFullPath),
                    OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) &&
                File.Exists(previousPath))
            {
                VaultPathGuard.EnsureNoSymlinkEscape(mirrorRoot, previousPath);
                File.Delete(previousPath);
            }

            managedMap[record.Id] = desiredFullPath;
            UpdateState(DateTime.UtcNow, managedMap.Count, lastError: null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Obsidian mirror write failed for record {RecordId}.", LogSanitizer.Sanitize(record.Id));
            UpdateError($"Mirror write failed ({ex.GetType().Name}).");
            throw;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task OnDeletedAsync(string namespaceName, string id, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsEnabled || !_options.DeleteRemovedFiles || string.IsNullOrWhiteSpace(id))
        {
            return;
        }

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var (mirrorRoot, targetDir) = ResolveTargetDirectory(namespaceName);
            VaultPathGuard.EnsureNoSymlinkEscape(mirrorRoot, targetDir, allowExactRoot: true);
            if (!Directory.Exists(targetDir))
            {
                return;
            }

            var managedMap = await ScanManagedFilesAsync(mirrorRoot, targetDir, ct).ConfigureAwait(false);
            if (managedMap.TryGetValue(id.Trim(), out var existingPath) && File.Exists(existingPath))
            {
                VaultPathGuard.EnsureNoSymlinkEscape(mirrorRoot, existingPath);
                File.Delete(existingPath);
                managedMap.Remove(id.Trim());
            }

            UpdateState(DateTime.UtcNow, managedMap.Count, lastError: null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Obsidian mirror delete failed for record {RecordId}.", LogSanitizer.Sanitize(id));
            UpdateError($"Mirror delete failed ({ex.GetType().Name}).");
            throw;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task OnDeletedManyAsync(string namespaceName, IReadOnlyList<string> ids, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsEnabled || !_options.DeleteRemovedFiles || ids is null || ids.Count == 0)
        {
            return;
        }

        var targetIds = new HashSet<string>(
            ids.Where(id => !string.IsNullOrWhiteSpace(id)).Select(id => id.Trim()),
            StringComparer.Ordinal);
        if (targetIds.Count == 0)
        {
            return;
        }

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var (mirrorRoot, targetDir) = ResolveTargetDirectory(namespaceName);
            VaultPathGuard.EnsureNoSymlinkEscape(mirrorRoot, targetDir, allowExactRoot: true);
            if (!Directory.Exists(targetDir))
            {
                return;
            }

            // Single directory scan strictly enforcing managed-frontmatter provenance (id: + stored_by:/stored_at:)
            // so unrelated human Zettelkasten/Templater notes are NEVER deleted.
            var managedMap = await ScanManagedFilesAsync(mirrorRoot, targetDir, ct).ConfigureAwait(false);
            foreach (var id in targetIds)
            {
                if (managedMap.TryGetValue(id, out var existingPath) && File.Exists(existingPath))
                {
                    VaultPathGuard.EnsureNoSymlinkEscape(mirrorRoot, existingPath);
                    File.Delete(existingPath);
                    managedMap.Remove(id);
                }
            }

            UpdateState(DateTime.UtcNow, managedMap.Count, lastError: null);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            _logger.LogWarning(ex, "Obsidian mirror batch delete failed for {Count} records.", targetIds.Count);
            UpdateError($"Mirror batch delete failed ({ex.GetType().Name}).");
            throw;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    public async Task<MirrorSyncSummaryDto> FullSyncAsync(
        IMemoryStore primaryStore,
        string namespaceName,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(primaryStore);
        if (!IsEnabled)
        {
            return new MirrorSyncSummaryDto(0, 0, 0, 0, DateTime.UtcNow);
        }

        var sw = Stopwatch.StartNew();
        var ns = string.IsNullOrWhiteSpace(namespaceName)
            ? _rootOptions.Storage.GetEffectiveDefaultNamespace()
            : namespaceName.Trim();

        await _ioLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var (mirrorRoot, targetDir) = ResolveTargetDirectory(ns);
            VaultPathGuard.EnsureNoSymlinkEscape(mirrorRoot, targetDir, allowExactRoot: true);
            Directory.CreateDirectory(targetDir);

            // 1. Collect all records from primary store via paginated BrowseAsync
            var records = new List<MemoryRecord>();
            string? offset = null;
            const int maxSyncRecords = 50_000;
            while (records.Count < maxSyncRecords)
            {
                var page = await primaryStore.BrowseAsync(
                    new MemoryBrowseRequest(
                        Namespace: ns,
                        Limit: 100,
                        Offset: offset,
                        Sort: VaultraConstants.MemorySortModes.Newest),
                    ct).ConfigureAwait(false);

                if (page.Records.Count == 0)
                {
                    break;
                }

                records.AddRange(page.Records);
                if (string.IsNullOrWhiteSpace(page.NextOffset))
                {
                    break;
                }

                offset = page.NextOffset;
            }

            // 2. Scan ONLY Vaultra-managed markdown files (files with frontmatter `id:`) — human notes stay untouched!
            var managedFiles = await ScanManagedFilesWithHashesAsync(mirrorRoot, targetDir, ct).ConfigureAwait(false);
            var activeIds = new HashSet<string>(StringComparer.Ordinal);
            var syncedCount = 0;
            var skippedCount = 0;
            var deletedCount = 0;

            foreach (var rec in records)
            {
                ct.ThrowIfCancellationRequested();
                activeIds.Add(rec.Id);

                var desiredFileName = MarkdownMemoryCodec.BuildSafeFileName(rec);
                var desiredFullPath = VaultPathGuard.ResolveSafeChildPath(targetDir, desiredFileName);
                VaultPathGuard.EnsureNoSymlinkEscape(mirrorRoot, desiredFullPath);

                var markdown = MarkdownMemoryCodec.Serialize(
                    rec with { Namespace = ns },
                    includeWikilinks: _options.IncludeWikilinks,
                    preset: _options.Preset);
                var desiredHash = ComputeSha256Hex(markdown);

                if (managedFiles.TryGetValue(rec.Id, out var existing))
                {
                    var samePath = string.Equals(
                        Path.GetFullPath(existing.FullPath),
                        Path.GetFullPath(desiredFullPath),
                        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

                    if (samePath && string.Equals(existing.Sha256, desiredHash, StringComparison.Ordinal))
                    {
                        skippedCount++;
                        continue;
                    }

                    await WriteFileAtomicallyAsync(mirrorRoot, desiredFullPath, markdown, ct).ConfigureAwait(false);
                    if (!samePath && File.Exists(existing.FullPath))
                    {
                        VaultPathGuard.EnsureNoSymlinkEscape(mirrorRoot, existing.FullPath);
                        File.Delete(existing.FullPath);
                    }

                    syncedCount++;
                }
                else
                {
                    await WriteFileAtomicallyAsync(mirrorRoot, desiredFullPath, markdown, ct).ConfigureAwait(false);
                    syncedCount++;
                }
            }

            // 3. Prune stale Vaultra-managed files (never touches human notes without frontmatter `id:`)
            if (_options.DeleteRemovedFiles)
            {
                foreach (var (managedId, info) in managedFiles)
                {
                    if (!activeIds.Contains(managedId) && File.Exists(info.FullPath))
                    {
                        VaultPathGuard.EnsureNoSymlinkEscape(mirrorRoot, info.FullPath);
                        File.Delete(info.FullPath);
                        deletedCount++;
                    }
                }
            }

            sw.Stop();
            var syncedUtc = DateTime.UtcNow;
            UpdateState(syncedUtc, activeIds.Count, lastError: null);
            return new MirrorSyncSummaryDto(syncedCount, deletedCount, skippedCount, sw.ElapsedMilliseconds, syncedUtc);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            sw.Stop();
            _logger.LogWarning(ex, "Obsidian mirror full sync failed for namespace {Namespace}.", LogSanitizer.Sanitize(ns));
            UpdateError($"Mirror full sync failed ({ex.GetType().Name}).");
            throw;
        }
        finally
        {
            _ioLock.Release();
        }
    }

    private (string MirrorRoot, string TargetDir) ResolveTargetDirectory(string namespaceName)
    {
        var mirrorRoot = VaultPathGuard.CanonicalizeRoot(_options.TargetPath);
        var defaultNs = _rootOptions.Storage.GetEffectiveDefaultNamespace();
        var ns = string.IsNullOrWhiteSpace(namespaceName)
            ? defaultNs
            : VaultPathGuard.SanitizeNamespaceSegment(namespaceName);

        var targetDir = string.Equals(ns, defaultNs, StringComparison.Ordinal)
            ? mirrorRoot
            : VaultPathGuard.ResolveSafeChildPath(mirrorRoot, ns);
        return (mirrorRoot, targetDir);
    }

    private async Task<Dictionary<string, string>> ScanManagedFilesAsync(string mirrorRoot, string targetDir, CancellationToken ct)
    {
        var withHashes = await ScanManagedFilesWithHashesAsync(mirrorRoot, targetDir, ct).ConfigureAwait(false);
        return withHashes.ToDictionary(kv => kv.Key, kv => kv.Value.FullPath, StringComparer.Ordinal);
    }

    private async Task<Dictionary<string, (string FullPath, string Sha256)>> ScanManagedFilesWithHashesAsync(
        string mirrorRoot,
        string targetDir,
        CancellationToken ct)
    {
        var result = new Dictionary<string, (string FullPath, string Sha256)>(StringComparer.Ordinal);
        VaultPathGuard.EnsureNoSymlinkEscape(mirrorRoot, targetDir, allowExactRoot: true);
        if (!Directory.Exists(targetDir))
        {
            return result;
        }

        var enumOptions = new EnumerationOptions
        {
            RecurseSubdirectories = false,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.Hidden | FileAttributes.System
        };

        foreach (var file in Directory.EnumerateFiles(targetDir, "*.md", enumOptions))
        {
            ct.ThrowIfCancellationRequested();
            VaultPathGuard.EnsurePathWithinRoot(mirrorRoot, file);
            var relPath = VaultPathGuard.ToRelativeForwardSlashPath(mirrorRoot, file);

            string content;
            try
            {
                VaultPathGuard.EnsureNoSymlinkEscape(mirrorRoot, file);

                var fileInfo = new FileInfo(file);
                if (!fileInfo.Exists)
                {
                    continue;
                }

                if ((fileInfo.Attributes & FileAttributes.ReparsePoint) != 0 || fileInfo.LinkTarget is not null)
                {
                    _logger.LogWarning("Skipping symlink or reparse-point mirror file {RelativePath} during scan.", LogSanitizer.Sanitize(relPath));
                    continue;
                }

                if (fileInfo.Length > VaultPathGuard.MaxMarkdownFileBytes)
                {
                    _logger.LogWarning(
                        "Skipping oversized mirror file {RelativePath} ({FileBytes} bytes exceeds {MaxBytes} bytes limit).",
                        LogSanitizer.Sanitize(relPath),
                        fileInfo.Length,
                        VaultPathGuard.MaxMarkdownFileBytes);
                    continue;
                }

                content = await File.ReadAllTextAsync(file, Encoding.UTF8, ct).ConfigureAwait(false);
            }
            catch (InvalidOperationException)
            {
                _logger.LogWarning("Skipping symlink or reparse-point mirror file {RelativePath} during scan.", LogSanitizer.Sanitize(relPath));
                continue;
            }
            catch (IOException)
            {
                continue;
            }

            if (TryExtractManagedFrontmatterId(content, out var managedId))
            {
                result[managedId] = (file, ComputeSha256Hex(content));
            }
        }

        return result;
    }

    /// <summary>
    /// Returns <see langword="true"/> ONLY for Markdown files that begin with YAML frontmatter
    /// containing BOTH an explicit non-empty <c>id:</c> field AND a Vaultra provenance key
    /// (<c>stored_by:</c> or <c>stored_at:</c>), preventing accidental pruning of unrelated
    /// Zettelkasten/Templater human notes that happen to define an <c>id:</c> field.
    /// </summary>
    internal static bool TryExtractManagedFrontmatterId(string markdown, out string managedId)
    {
        managedId = string.Empty;
        var normalized = (markdown ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal);
        if (!normalized.StartsWith("---\n", StringComparison.Ordinal))
        {
            return false;
        }

        string? candidateId = null;
        var hasVaultraProvenance = false;
        var foundClosingFence = false;

        var lines = normalized.Split('\n');
        for (var i = 1; i < lines.Length; i++)
        {
            var trimmed = lines[i].Trim();
            if (trimmed is "---" or "...")
            {
                foundClosingFence = true;
                break;
            }

            if (trimmed.StartsWith("id:", StringComparison.OrdinalIgnoreCase))
            {
                var rawVal = trimmed[3..].Trim().Trim('"', '\'');
                if (!string.IsNullOrWhiteSpace(rawVal))
                {
                    candidateId = rawVal;
                }
            }
            else if (trimmed.StartsWith("stored_by:", StringComparison.OrdinalIgnoreCase) ||
                     trimmed.StartsWith("stored_at:", StringComparison.OrdinalIgnoreCase))
            {
                var colonIdx = trimmed.IndexOf(':');
                var rawVal = trimmed[(colonIdx + 1)..].Trim().Trim('"', '\'');
                if (!string.IsNullOrWhiteSpace(rawVal))
                {
                    hasVaultraProvenance = true;
                }
            }
        }

        if (foundClosingFence && hasVaultraProvenance && !string.IsNullOrWhiteSpace(candidateId))
        {
            managedId = candidateId;
            return true;
        }

        return false;
    }

    private static async Task WriteFileAtomicallyAsync(string canonicalRoot, string destinationPath, string content, CancellationToken ct)
    {
        var parentDir = Path.GetDirectoryName(destinationPath)!;
        VaultPathGuard.EnsureNoSymlinkEscape(canonicalRoot, parentDir, allowExactRoot: true);
        VaultPathGuard.EnsureNoSymlinkEscape(canonicalRoot, destinationPath);

        var tempPath = $"{destinationPath}.{Guid.NewGuid():N}.tmp";
        VaultPathGuard.EnsureNoSymlinkEscape(canonicalRoot, tempPath);
        try
        {
            await File.WriteAllTextAsync(tempPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), ct).ConfigureAwait(false);
            VaultPathGuard.EnsureNoSymlinkEscape(canonicalRoot, parentDir, allowExactRoot: true);
            VaultPathGuard.EnsureNoSymlinkEscape(canonicalRoot, destinationPath);
            VaultPathGuard.EnsureNoSymlinkEscape(canonicalRoot, tempPath);
            File.Move(tempPath, destinationPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath) && !VaultPathGuard.IsReparsePoint(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                }
            }
        }
    }

    private static string ComputeSha256Hex(string content)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(content));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private void UpdateState(DateTime syncedUtc, int syncedCount, string? lastError)
    {
        lock (_stateLock)
        {
            _lastSyncUtc = syncedUtc;
            _syncedCount = syncedCount;
            _lastError = lastError;
        }
    }

    private void UpdateError(string message)
    {
        lock (_stateLock)
        {
            _lastError = message;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _ioLock.Dispose();
    }
}
