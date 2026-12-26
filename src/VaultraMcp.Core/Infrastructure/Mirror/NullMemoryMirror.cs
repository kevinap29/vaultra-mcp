using VaultraMcp.Abstractions;

namespace VaultraMcp.Core.Infrastructure.Mirror;

/// <summary>
/// Safe default no-op <see cref="IMemoryMirror"/> when one-way mirroring is disabled.
/// </summary>
public sealed class NullMemoryMirror : IMemoryMirror
{
    public string MirrorId => "none";
    public bool IsEnabled => false;

    public MirrorStatusDto GetStatus() => new(
        Enabled: false,
        MirrorId: MirrorId,
        TargetPath: null,
        Preset: null,
        LastSyncUtc: null,
        SyncedCount: 0,
        LastError: null);

    public Task OnStoredAsync(string namespaceName, MemoryRecord record, CancellationToken ct = default) =>
        Task.CompletedTask;

    public Task OnDeletedAsync(string namespaceName, string id, CancellationToken ct = default) =>
        Task.CompletedTask;

    public Task OnDeletedManyAsync(string namespaceName, IReadOnlyList<string> ids, CancellationToken ct = default) =>
        Task.CompletedTask;

    public Task<MirrorSyncSummaryDto> FullSyncAsync(
        IMemoryStore primaryStore,
        string namespaceName,
        CancellationToken ct = default) =>
        Task.FromResult(new MirrorSyncSummaryDto(0, 0, 0, 0, DateTime.UtcNow));
}
