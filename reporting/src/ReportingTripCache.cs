using Microsoft.Extensions.Caching.Distributed;

public sealed class ReportingTripCache(IDistributedCache cache, ILogger<ReportingTripCache> logger)
{
    public async Task<string?> GetAsync(string key, CancellationToken token)
    {
        try { return await cache.GetStringAsync(key, token); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) { logger.LogWarning(error, "Trip cache unavailable; reading projection"); return null; }
    }

    public async Task SetAsync(string key, string value, CancellationToken token)
    {
        try
        {
            await cache.SetStringAsync(key, value,
                new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(30) }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) { logger.LogWarning(error, "Trip cache unavailable; projection result returned"); }
    }
}
