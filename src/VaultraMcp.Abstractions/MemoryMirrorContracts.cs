namespace VaultraMcp.Abstractions;

public sealed record MirrorStatusDto(
    bool Enabled,
    string MirrorId,
    string? TargetPath,
    string? Preset,
    DateTime? LastSyncUtc,
    int SyncedCount,
    string? LastError);

public sealed record MirrorSyncSummaryDto(
    int SyncedCount,
    int DeletedCount,
    int SkippedCount,
    long DurationMs,
    DateTime SyncedUtc);

public interface IMemoryMirror
{
    string MirrorId { get; }

    bool IsEnabled { get; }

    MirrorStatusDto GetStatus();

    Task OnStoredAsync(string namespaceName, MemoryRecord record, CancellationToken ct = default);

    Task OnDeletedAsync(string namespaceName, string id, CancellationToken ct = default);

    Task OnDeletedManyAsync(string namespaceName, IReadOnlyList<string> ids, CancellationToken ct = default);

    Task<MirrorSyncSummaryDto> FullSyncAsync(IMemoryStore primaryStore, string namespaceName, CancellationToken ct = default);
}
