using StackExchange.Redis;

// This cache only holds public route suggestions. Seat availability and bookability
// remain live PostgreSQL reads because a hold can change them at any time.
public sealed class TripLocationsCache : IAsyncDisposable
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(15);
    private const string Key = "trip:locations:v1";
    private readonly Lazy<Task<IConnectionMultiplexer>>? connection;
    private readonly ILogger<TripLocationsCache> logger;

    public TripLocationsCache(ILogger<TripLocationsCache> logger)
    {
        this.logger = logger;
        var url = Environment.GetEnvironmentVariable("REDIS_URL");
        if (!string.IsNullOrWhiteSpace(url))
            connection = new Lazy<Task<IConnectionMultiplexer>>(async () => await ConnectionMultiplexer.ConnectAsync(url));
    }

    public async Task<string?> GetAsync()
    {
        if (connection is null) return null;
        try
        {
            var value = await (await connection.Value).GetDatabase().StringGetAsync(Key);
            return value.HasValue ? value.ToString() : null;
        }
        catch (RedisException error)
        {
            logger.LogWarning(error, "Trip location cache read unavailable");
            return null;
        }
    }

    public async Task SetAsync(string json)
    {
        if (connection is null) return;
        try { await (await connection.Value).GetDatabase().StringSetAsync(Key, json, Lifetime); }
        catch (RedisException error) { logger.LogWarning(error, "Trip location cache write unavailable"); }
    }

    public async ValueTask DisposeAsync()
    {
        if (connection is { IsValueCreated: true }) (await connection.Value).Dispose();
    }
}
