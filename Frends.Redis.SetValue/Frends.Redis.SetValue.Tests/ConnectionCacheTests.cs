using System;
using System.Linq;
using System.Runtime.Loader;
using System.Threading;
using System.Threading.Tasks;
using Frends.Redis.SetValue.Definitions;
using Frends.Redis.SetValue.Helpers;
using NUnit.Framework;
using StackExchange.Redis;
using Testcontainers.Redis;

namespace Frends.Redis.SetValue.Tests;

[TestFixture]
public class ConnectionCacheTests
{
    private RedisContainer redisContainer;
    private string connectionString;
    private Connection cachedConnection;
    private Connection uncachedConnection;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        redisContainer = new RedisBuilder()
            .WithImage("redis:latest")
            .WithPortBinding(6379, true)
            .Build();

        await redisContainer.StartAsync();
        connectionString = redisContainer.GetConnectionString();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        await ConnectionHandler.ResetAsync();

        if (redisContainer != null)
        {
            await redisContainer.DisposeAsync();
        }
    }

    [SetUp]
    public async Task SetUp()
    {
        await ConnectionHandler.ResetAsync();
        cachedConnection = new Connection
        {
            ConnectionString = connectionString,
            CacheConnection = true,
        };
        uncachedConnection = new Connection { ConnectionString = connectionString };
    }

    [TearDown]
    public async Task TearDown()
    {
        await ConnectionHandler.ResetAsync();
    }

    [Test]
    public async Task CachedConnection_IsReusedBetweenCalls()
    {
        await using var first = await ConnectionHandler.GetConnectionAsync(cachedConnection);
        await using var second = await ConnectionHandler.GetConnectionAsync(cachedConnection);

        Assert.That(second.Multiplexer, Is.SameAs(first.Multiplexer));
        Assert.That(ConnectionHandler.CachedCount, Is.EqualTo(1));
    }

    [Test]
    public async Task CachedConnection_StaysOpenAfterReleased()
    {
        ConnectionMultiplexer multiplexer;
        await using (var redis = await ConnectionHandler.GetConnectionAsync(cachedConnection))
        {
            multiplexer = redis.Multiplexer;
        }

        Assert.That(multiplexer.IsConnected, Is.True);

        await using var next = await ConnectionHandler.GetConnectionAsync(cachedConnection);
        Assert.That(next.Multiplexer, Is.SameAs(multiplexer));
    }

    [Test]
    public async Task CachedConnection_DifferentConnectionStringsGetDifferentConnections()
    {
        var other = new Connection
        {
            ConnectionString = connectionString + ",defaultDatabase=1",
            CacheConnection = true,
        };

        await using var first = await ConnectionHandler.GetConnectionAsync(cachedConnection);
        await using var second = await ConnectionHandler.GetConnectionAsync(other);

        Assert.That(second.Multiplexer, Is.Not.SameAs(first.Multiplexer));
        Assert.That(ConnectionHandler.CachedCount, Is.EqualTo(2));
    }

    [Test]
    public async Task NotCachedConnection_IsOpenedAndDisposedEveryTime()
    {
        await using var first = await ConnectionHandler.GetConnectionAsync(uncachedConnection);
        await using var second = await ConnectionHandler.GetConnectionAsync(uncachedConnection);

        Assert.That(second.Multiplexer, Is.Not.SameAs(first.Multiplexer));
        Assert.That(ConnectionHandler.CachedCount, Is.EqualTo(0));

        await first.DisposeAsync();
        await second.DisposeAsync();

        Assert.That(first.Multiplexer.IsConnected, Is.False);
        Assert.That(second.Multiplexer.IsConnected, Is.False);
    }

    [Test]
    public async Task CachedConnection_ConcurrentFirstCallsOpenSingleConnection()
    {
        var redisConnections = await Task.WhenAll(Enumerable.Range(0, 20)
            .Select(_ => Task.Run(() => ConnectionHandler.GetConnectionAsync(cachedConnection))));

        try
        {
            Assert.That(redisConnections.Select(x => x.Multiplexer).Distinct().Count(), Is.EqualTo(1));
            Assert.That(ConnectionHandler.CachedCount, Is.EqualTo(1));
        }
        finally
        {
            foreach (var redis in redisConnections)
            {
                await redis.DisposeAsync();
            }
        }
    }

    [Test]
    public void FailedConnect_IsNotKeptInCache()
    {
        var unreachable = new Connection
        {
            ConnectionString = "localhost:1,connectTimeout=500,abortConnect=true",
            CacheConnection = true,
        };

        Assert.ThrowsAsync<RedisConnectionException>(() => ConnectionHandler.GetConnectionAsync(unreachable));

        Assert.That(ConnectionHandler.CachedCount, Is.EqualTo(0));
    }

    [Test]
    public async Task IdleConnection_IsEvictedAndDisposed()
    {
        ConnectionHandler.IdleTimeout = TimeSpan.FromMilliseconds(300);

        ConnectionMultiplexer multiplexer;
        await using (var redis = await ConnectionHandler.GetConnectionAsync(cachedConnection))
        {
            multiplexer = redis.Multiplexer;
        }

        await Task.Delay(600);

        // MemoryCache drops an expired entry when it is accessed.
        await using var fresh = await ConnectionHandler.GetConnectionAsync(cachedConnection);
        await WaitUntil(() => !multiplexer.IsConnected);

        Assert.That(fresh.Multiplexer, Is.Not.SameAs(multiplexer));
        Assert.That(fresh.Multiplexer.IsConnected, Is.True);
        Assert.That(multiplexer.IsConnected, Is.False);
        Assert.That(ConnectionHandler.CachedCount, Is.EqualTo(1));
    }

    [Test]
    public async Task IdleTimeoutStartsAfterLastActiveLeaseIsReleased()
    {
        ConnectionHandler.IdleTimeout = TimeSpan.FromMilliseconds(300);

        ConnectionMultiplexer multiplexer;
        await using (var redis = await ConnectionHandler.GetConnectionAsync(cachedConnection))
        {
            multiplexer = redis.Multiplexer;
            await Task.Delay(600);

            await using var next = await ConnectionHandler.GetConnectionAsync(cachedConnection);
            Assert.That(next.Multiplexer, Is.SameAs(multiplexer));
            Assert.That(multiplexer.IsConnected, Is.True);
        }

        await Task.Delay(600);
        await using var fresh = await ConnectionHandler.GetConnectionAsync(cachedConnection);
        Assert.That(fresh.Multiplexer, Is.Not.SameAs(multiplexer));
        await WaitUntil(() => !multiplexer.IsConnected);
        Assert.That(multiplexer.IsConnected, Is.False);
    }

    [Test]
    public async Task Unloading_DisposesCachedConnections()
    {
        ConnectionMultiplexer multiplexer;
        await using (var redis = await ConnectionHandler.GetConnectionAsync(cachedConnection))
        {
            multiplexer = redis.Multiplexer;
        }

        ConnectionHandler.OnUnloading(AssemblyLoadContext.GetLoadContext(typeof(ConnectionHandler).Assembly));

        Assert.That(multiplexer.IsConnected, Is.False);
        Assert.That(ConnectionHandler.CachedCount, Is.EqualTo(0));

        // The cache is recreated on demand, so the Task keeps working after the handler has run.
        await using var fresh = await ConnectionHandler.GetConnectionAsync(cachedConnection);
        Assert.That(fresh.Multiplexer.IsConnected, Is.True);
    }

    [Test]
    public async Task Reset_DetachesCacheAndDefersDisposalForActiveUsers()
    {
        await using var active = await ConnectionHandler.GetConnectionAsync(cachedConnection);
        var oldMultiplexer = active.Multiplexer;

        await ConnectionHandler.ResetAsync();

        Assert.That(oldMultiplexer.IsConnected, Is.True);
        await using var replacement = await ConnectionHandler.GetConnectionAsync(cachedConnection);
        Assert.That(replacement.Multiplexer, Is.Not.SameAs(oldMultiplexer));
        Assert.That(ConnectionHandler.CachedCount, Is.EqualTo(1));

        await active.DisposeAsync();
        await WaitUntil(() => !oldMultiplexer.IsConnected);

        Assert.That(replacement.Multiplexer.IsConnected, Is.True);
        Assert.That(ConnectionHandler.CachedCount, Is.EqualTo(1));
    }

    [Test]
    public async Task Task_ReusesConnectionWhenCacheConnectionIsEnabled()
    {
        var input = new Input { Key = Guid.NewGuid().ToString("N"), StringValue = "value" };
        var options = new Options();

        var first = await Redis.SetValue(input, cachedConnection, options, CancellationToken.None);
        var second = await Redis.SetValue(input, cachedConnection, options, CancellationToken.None);
        await using var reader = await ConnectionMultiplexer.ConnectAsync(connectionString);
        var value = await reader.GetDatabase().StringGetAsync(input.Key);

        Assert.That(first.Success, Is.True);
        Assert.That(second.Success, Is.True);
        Assert.That(value.ToString(), Is.EqualTo(input.StringValue));
        Assert.That(ConnectionHandler.CachedCount, Is.EqualTo(1));
    }

    [Test]
    public async Task Task_DoesNotCacheConnectionByDefault()
    {
        var input = new Input { Key = Guid.NewGuid().ToString("N"), StringValue = "value" };
        var options = new Options();

        var result = await Redis.SetValue(input, uncachedConnection, options, CancellationToken.None);
        await using var reader = await ConnectionMultiplexer.ConnectAsync(connectionString);
        var value = await reader.GetDatabase().StringGetAsync(input.Key);

        Assert.That(new Connection().CacheConnection, Is.False);
        Assert.That(result.Success, Is.True);
        Assert.That(value.ToString(), Is.EqualTo(input.StringValue));
        Assert.That(ConnectionHandler.CachedCount, Is.EqualTo(0));
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        for (var i = 0; i < 100 && !condition(); i++)
        {
            await Task.Delay(100);
        }
    }
}
