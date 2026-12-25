using LearnFast.Contracts;
using LearnFast.Contracts.Serialization;
using LearnFast.Contracts.Tutor;
using LearnFast.Core.Abstractions;

namespace LearnFast.Infrastructure.Persistence;

/// <summary>
/// 数据目录 <c>memory.json</c> 持久化仓储：原子写入、备份回退、高版本拒存与基线哈希并发保护。
/// </summary>
public sealed class FileSystemMemoryStoreRepository : IMemoryStoreRepository
{
    private readonly string _filePath;

    public FileSystemMemoryStoreRepository(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _filePath = Path.Combine(Path.GetFullPath(dataDirectory), "memory.json");
    }

    public string FilePath => _filePath;

    public async Task<(MemoryStorePayload Store, string? BaselineHash)> LoadAsync(CancellationToken cancellationToken = default)
    {
        var result = await AtomicJsonStore.ReadAsync(
            _filePath,
            ContractsJsonContext.Default.MemoryStorePayload,
            cancellationToken).ConfigureAwait(false);
        return (result.Value ?? new MemoryStorePayload(), result.ContentHash);
    }

    public async Task<string> SaveAsync(
        MemoryStorePayload store,
        string? expectedBaselineHash = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        return await AtomicJsonStore.WriteAsync(
            _filePath,
            store,
            ContractsJsonContext.Default.MemoryStorePayload,
            LearnFastDomainConstants.CurrentMemorySchemaVersion,
            store.SchemaVersion,
            expectedBaselineHash,
            cancellationToken).ConfigureAwait(false);
    }
}
