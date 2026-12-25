using Grpc.Core;
using StackExchange.Redis;

// Redis narrows contention across Trip instances. PostgreSQL row locks and seat status
// remain the authority, including if a Redis lease expires during a slow transaction.
public sealed class SeatRedisLock : IAsyncDisposable
{
    private const string ReleaseScript = "if redis.call('GET', KEYS[1]) == ARGV[1] then return redis.call('DEL', KEYS[1]) else return 0 end";
    private static readonly TimeSpan LeaseTime = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan WaitTime = TimeSpan.FromSeconds(2);
    private readonly Lazy<Task<IConnectionMultiplexer>>? connection;
    private readonly ILogger<SeatRedisLock> logger;

    public SeatRedisLock(ILogger<SeatRedisLock> logger)
    {
        this.logger = logger;
        var url = Environment.GetEnvironmentVariable("REDIS_URL");
        if (!string.IsNullOrWhiteSpace(url))
            connection = new Lazy<Task<IConnectionMultiplexer>>(async () => await ConnectionMultiplexer.ConnectAsync(url));
    }

    public async Task<IAsyncDisposable> AcquireAsync(long tripId, IReadOnlyList<string> seatCodes, CancellationToken token)
    {
        if (connection is null) return EmptyLease.Instance;
        var held = new List<RedisKey>();
        var value = Guid.NewGuid().ToString("N");
        IDatabase database;
        try
        {
            database = (await connection.Value.WaitAsync(token)).GetDatabase();
            var deadline = DateTime.UtcNow.Add(WaitTime);
            foreach (var code in seatCodes)
            {
                var key = (RedisKey)$"seat-hold:{tripId}:{code}";
                while (!await database.StringSetAsync(key, value, LeaseTime, When.NotExists))
                {
                    if (DateTime.UtcNow >= deadline)
                        throw new RpcException(new Status(StatusCode.FailedPrecondition, "Seat is being reserved; please retry"));
                    await Task.Delay(50, token);
                }
                held.Add(key);
            }
            return new Lease(database, held, value, logger);
        }
        catch (Exception error)
        {
            if (held.Count > 0)
            {
                try
                {
                    database = (await connection.Value.WaitAsync(CancellationToken.None)).GetDatabase();
                    await Lease.ReleaseAsync(database, held, value);
                }
                catch (Exception releaseError) { logger.LogWarning(releaseError, "Redis seat lease release failed"); }
            }
            if (error is RpcException or OperationCanceledException) throw;
            logger.LogWarning(error, "Redis seat lease unavailable");
            throw new RpcException(new Status(StatusCode.Unavailable, "Seat reservation is temporarily unavailable"));
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (connection is { IsValueCreated: true })
            (await connection.Value).Dispose();
    }

    private sealed class Lease(IDatabase database, List<RedisKey> keys, string value, ILogger logger) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            try { await ReleaseAsync(database, keys, value); }
            catch (Exception error) { logger.LogWarning(error, "Redis seat lease release failed"); }
        }

        public static async Task ReleaseAsync(IDatabase database, List<RedisKey> keys, string value)
        {
            foreach (var key in keys)
                await database.ScriptEvaluateAsync(ReleaseScript, [key], [(RedisValue)value]);
        }
    }

    private sealed class EmptyLease : IAsyncDisposable
    {
        public static readonly EmptyLease Instance = new();
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
