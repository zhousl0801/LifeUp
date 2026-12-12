using System.Collections.Concurrent;
using LifeUp.Application.History;

namespace LifeUp.Infrastructure.Persistence;

/// <summary>
/// 只读回放数据和账本元数据的进程内缓存。账本、计划写入和备份恢复后立即失效。
/// 同一账本的并发未命中会合并为一次加载，避免首页多个请求重复读取全部表。
/// 缓存为进程内缓存；多实例部署需要改为分布式失效或缩短有效期。
/// </summary>
public sealed class ReplayDataCache
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(15);

    private readonly ConcurrentDictionary<(Type Type, Guid LedgerId), Entry> _entries = new();
    private readonly ConcurrentDictionary<(Type Type, Guid LedgerId), SemaphoreSlim> _gates = new();
    private readonly object _sync = new();
    private readonly TimeProvider _timeProvider;
    private long _version;
    private long _valuationVersion;

    public ReplayDataCache(TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public long Version => Volatile.Read(ref _version);

    internal long ValuationVersion => Volatile.Read(ref _valuationVersion);

    public Task<LedgerReplayData> GetOrCreateAsync(
        Guid ledgerId,
        Func<CancellationToken, Task<LedgerReplayData>> load,
        CancellationToken cancellationToken)
    {
        return GetOrCreateAsync<LedgerReplayData>(ledgerId, load, cancellationToken);
    }

    internal async Task<T> GetOrCreateAsync<T>(
        Guid ledgerId,
        Func<CancellationToken, Task<T>> load,
        CancellationToken cancellationToken)
    {
        var key = (typeof(T), ledgerId);

        if (TryRead<T>(key, out var cached))
        {
            return cached;
        }

        var gate = _gates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken);

        try
        {
            if (TryRead<T>(key, out cached))
            {
                return cached;
            }

            // 在拿锁后、真正加载前采样版本号，避免等待锁期间的失效误伤本次最新加载结果。
            var version = Volatile.Read(ref _version);
            var data = await load(cancellationToken);

            // 加载期间发生过写入时不写入缓存，避免把旧快照留给后续请求。
            lock (_sync)
            {
                if (version == _version)
                {
                    _entries[key] = new Entry(_timeProvider.GetUtcNow().Add(Lifetime), data);
                }
            }

            return data;
        }
        finally
        {
            gate.Release();
        }
    }

    public void InvalidateAll() => Invalidate(valuationChanged: true);

    internal void Invalidate(bool valuationChanged)
    {
        lock (_sync)
        {
            _entries.Clear();
            Interlocked.Increment(ref _version);
            if (valuationChanged)
            {
                Interlocked.Increment(ref _valuationVersion);
            }
        }
    }

    private bool TryRead<T>((Type Type, Guid LedgerId) key, out T data)
    {
        if (_entries.TryGetValue(key, out var entry) && entry.ExpiresAt > _timeProvider.GetUtcNow())
        {
            data = (T)entry.Data!;
            return true;
        }

        data = default!;
        return false;
    }

    private sealed record Entry(DateTimeOffset ExpiresAt, object? Data);
}
