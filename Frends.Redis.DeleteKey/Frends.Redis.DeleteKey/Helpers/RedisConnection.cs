using System;
using System.Threading;
using System.Threading.Tasks;
using StackExchange.Redis;

namespace Frends.Redis.DeleteKey.Helpers;

/// <summary>
/// Connection in use by a single Task execution. Disposing it closes a non-cached connection
/// and only releases a cached one.
/// </summary>
internal sealed class RedisConnection : IAsyncDisposable
{
    private readonly ConnectionHandler.CacheEntry entry;
    private int released;

    internal RedisConnection(ConnectionMultiplexer multiplexer, ConnectionHandler.CacheEntry entry)
    {
        Multiplexer = multiplexer;
        this.entry = entry;
    }

    internal ConnectionMultiplexer Multiplexer { get; }

    /// <summary>
    /// Closes the connection when it is not cached, otherwise only releases it back to the cache.
    /// </summary>
    /// <returns>A task that completes when the connection is released.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref released, 1) == 1) return;

        if (entry == null)
        {
            await Multiplexer.DisposeAsync().ConfigureAwait(false);
            return;
        }

        ConnectionHandler.Release(entry);
    }
}
