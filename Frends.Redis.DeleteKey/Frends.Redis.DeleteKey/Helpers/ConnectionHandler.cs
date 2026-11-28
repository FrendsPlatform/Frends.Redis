using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.Caching;
using System.Runtime.Loader;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Azure.Identity;
using Frends.Redis.DeleteKey.Definitions;
using StackExchange.Redis;

namespace Frends.Redis.DeleteKey.Helpers;

internal static class ConnectionHandler
{
    private static readonly object Sync = new object();
    private static readonly Lazy<DefaultAzureCredential> Credential = new Lazy<DefaultAzureCredential>(() => new DefaultAzureCredential());

    private static MemoryCache cache;

    // Releases cached connections when Frends unloads the Task's assembly load context.
    static ConnectionHandler()
    {
        var context = AssemblyLoadContext.GetLoadContext(typeof(ConnectionHandler).Assembly);
        if (context != null)
        {
            context.Unloading += OnUnloading;
        }
    }

    // Cached connections that have not been used for this long are disposed.
    internal static TimeSpan IdleTimeout { get; set; } = TimeSpan.FromHours(1);

    internal static long CachedCount
    {
        get
        {
            lock (Sync)
            {
                return cache?.GetCount() ?? 0;
            }
        }
    }

    internal static async Task<RedisConnection> GetConnectionAsync(Connection connection)
    {
        if (!connection.CacheConnection)
        {
            var multiplexer = await CreateAsync(connection).ConfigureAwait(false);
            return new RedisConnection(multiplexer, null);
        }

        var key = CacheKey(connection);
        CacheEntry entry;

        lock (Sync)
        {
            cache ??= CreateCache();
            entry = cache.Get(key) as CacheEntry;

            if (entry == null)
            {
                // Lazy ensures that concurrent first calls start only one connect.
                entry = new CacheEntry(key, new Lazy<Task<ConnectionMultiplexer>>(() => CreateAsync(connection)))
                {
                    ActiveUsers = 1,
                };
                cache.Set(key, entry, CreatePolicy(cache, isActive: true));
            }
            else
            {
                entry.ActiveUsers++;
                if (entry.ActiveUsers == 1)
                {
                    cache.Set(key, entry, CreatePolicy(cache, isActive: true));
                }
            }
        }

        try
        {
            var multiplexer = await entry.Connection.Value.ConfigureAwait(false);
            return new RedisConnection(multiplexer, entry);
        }
        catch
        {
            // A failed connect must not stay in the cache.
            lock (Sync)
            {
                entry.ActiveUsers--;
                if (cache != null && ReferenceEquals(cache.Get(key), entry))
                {
                    entry.Evicted = true;
                    cache.Remove(key);
                }
            }

            throw;
        }
    }

    // For tests only: dispose and forget all cached connections.
    internal static async Task ResetAsync()
    {
        await DisposeCachedConnectionsAsync(resetIdleTimeout: true).ConfigureAwait(false);
    }

    internal static void OnUnloading(AssemblyLoadContext context)
    {
        // Drop the static event reference so the context can be collected.
        context.Unloading -= OnUnloading;

        // Sockets and threads of cached connections are not freed by unloading, so close them here.
        DisposeCachedConnectionsAsync().GetAwaiter().GetResult();
    }

    internal static void Release(CacheEntry entry)
    {
        bool dispose;

        lock (Sync)
        {
            entry.ActiveUsers--;
            dispose = entry.Evicted && entry.ActiveUsers == 0 && !entry.DisposalStarted;
            if (dispose)
            {
                entry.DisposalStarted = true;
            }
            else if (!entry.Evicted && entry.ActiveUsers == 0 &&
                cache != null && ReferenceEquals(cache.Get(entry.Key), entry))
            {
                cache.Set(entry.Key, entry, CreatePolicy(cache, isActive: false));
            }
        }

        if (dispose)
        {
            _ = DisposeAsync(entry);
        }
    }

    private static async Task DisposeCachedConnectionsAsync(bool resetIdleTimeout = false)
    {
        MemoryCache detachedCache;
        List<CacheEntry> entriesToDispose;

        lock (Sync)
        {
            detachedCache = cache;
            cache = null;
            if (resetIdleTimeout)
            {
                IdleTimeout = TimeSpan.FromHours(1);
            }

            entriesToDispose = new List<CacheEntry>();
            if (detachedCache != null)
            {
                foreach (var item in detachedCache)
                {
                    var entry = (CacheEntry)item.Value;
                    entry.Evicted = true;
                    if (entry.ActiveUsers == 0 && !entry.DisposalStarted)
                    {
                        entry.DisposalStarted = true;
                        entriesToDispose.Add(entry);
                    }
                }
            }
        }

        detachedCache?.Dispose();
        foreach (var entry in entriesToDispose)
        {
            await DisposeAsync(entry).ConfigureAwait(false);
        }
    }

    private static MemoryCache CreateCache()
    {
        return new MemoryCache("Frends.Redis.DeleteKey.Connections");
    }

    private static CacheItemPolicy CreatePolicy(MemoryCache owner, bool isActive)
    {
        var policy = new CacheItemPolicy
        {
            RemovedCallback = args => OnRemoved(owner, args),
        };
        if (!isActive)
        {
            policy.SlidingExpiration = IdleTimeout;
        }

        return policy;
    }

    // Explicit removals are disposed by the code that removed them.
    private static void OnRemoved(MemoryCache owner, CacheEntryRemovedArguments args)
    {
        if (args.RemovedReason == CacheEntryRemovedReason.Removed || args.CacheItem.Value is not CacheEntry entry)
        {
            return;
        }

        bool dispose;

        lock (Sync)
        {
            if (!ReferenceEquals(cache, owner) || ReferenceEquals(owner.Get(args.CacheItem.Key), entry))
            {
                return;
            }

            // A connection that is still in use is disposed when it is released by its last user.
            entry.Evicted = true;
            dispose = entry.ActiveUsers == 0 && !entry.DisposalStarted;
            if (dispose)
            {
                entry.DisposalStarted = true;
            }
        }

        if (dispose)
        {
            _ = DisposeAsync(entry);
        }
    }

    private static async Task DisposeAsync(CacheEntry entry)
    {
        try
        {
            var multiplexer = await entry.Connection.Value.ConfigureAwait(false);
            await multiplexer.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
            // The connection had failed, so there is nothing to dispose.
        }
    }

    private static Task<ConnectionMultiplexer> CreateAsync(Connection connection)
    {
        return connection.ConnectionMethod switch
        {
            ConnectionMethod.SimpleConnectionString => ConnectionMultiplexer.ConnectAsync(connection.ConnectionString),
            ConnectionMethod.MicrosoftEntraId => MicrosoftEntraIdConnection(connection.ConnectionString),
            _ => throw new ArgumentOutOfRangeException(nameof(connection), connection.ConnectionMethod, null),
        };
    }

    [ExcludeFromCodeCoverage(Justification = "Unable to test EntraId due to lack of testing environment")]
    private static async Task<ConnectionMultiplexer> MicrosoftEntraIdConnection(string connectionString)
    {
        var options = ConfigurationOptions.Parse(connectionString);
        await options.ConfigureForAzureWithTokenCredentialAsync(Credential.Value).ConfigureAwait(false);
        return await ConnectionMultiplexer.ConnectAsync(options).ConfigureAwait(false);
    }

    // The connection string may contain a password, so it is never used as a key directly.
    private static string CacheKey(Connection connection)
    {
        var raw = $"{connection.ConnectionMethod}|{connection.ConnectionString}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw)));
    }

    internal sealed class CacheEntry
    {
        internal CacheEntry(string key, Lazy<Task<ConnectionMultiplexer>> connection)
        {
            Key = key;
            Connection = connection;
        }

        internal string Key { get; }

        internal Lazy<Task<ConnectionMultiplexer>> Connection { get; }

        internal int ActiveUsers { get; set; }

        internal bool Evicted { get; set; }

        internal bool DisposalStarted { get; set; }
    }
}
