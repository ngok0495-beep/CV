using System.Net.Http.Headers;
using Microsoft.AspNetCore.Http;

namespace Bus.Api;

public static class ServiceSessionValidation
{
    private static readonly object CircuitLock = new();
    private static int consecutiveFailures;
    private static DateTimeOffset openUntil;
    private static bool probeInProgress;
    private static long totalFailures;
    private static long shortCircuits;
    private static long openedCount;

    public static object CircuitSnapshot()
    {
        lock (CircuitLock)
            return new { state = openUntil > DateTimeOffset.UtcNow ? "OPEN" :
                    openUntil != default || probeInProgress ? "HALF_OPEN" : "CLOSED",
                consecutive_failures = consecutiveFailures, total_failures = totalFailures,
                short_circuits = shortCircuits, opened_count = openedCount };
    }

    public static async Task<bool> IsActiveAsync(HttpRequest request, IHttpClientFactory clients)
    {
        AuthenticationHeaderValue? bearer;
        if (!AuthenticationHeaderValue.TryParse(request.Headers.Authorization, out bearer)
            && request.Path.StartsWithSegments("/hubs/tracking") && request.Query.TryGetValue("access_token", out var token))
            bearer = new AuthenticationHeaderValue("Bearer", token.ToString());
        if (bearer?.Scheme != "Bearer" || string.IsNullOrWhiteSpace(bearer.Parameter)) return false;
        bool halfOpen;
        lock (CircuitLock)
        {
            if (openUntil > DateTimeOffset.UtcNow || openUntil != default && probeInProgress)
            { shortCircuits++; throw new SessionServiceUnavailableException(); }
            halfOpen = openUntil != default;
            if (halfOpen) probeInProgress = true;
        }
        using var message = new HttpRequestMessage(HttpMethod.Get, "/internal/auth/session");
        message.Headers.Authorization = bearer;
        message.Headers.Add("x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY"));
        try
        {
            using var response = await clients.CreateClient("auth-session").SendAsync(message);
            if ((int)response.StatusCode >= 500 || (int)response.StatusCode == 429)
            { RecordFailure(halfOpen); throw new SessionServiceUnavailableException(); }
            lock (CircuitLock)
            { consecutiveFailures = 0; openUntil = default; probeInProgress = false; }
            return response.IsSuccessStatusCode;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        {
            RecordFailure(halfOpen);
            throw new SessionServiceUnavailableException();
        }
    }

    private static void RecordFailure(bool halfOpen)
    {
        lock (CircuitLock)
        {
            totalFailures++;
            probeInProgress = false;
            if (halfOpen || ++consecutiveFailures >= 5)
            {
                if (openUntil <= DateTimeOffset.UtcNow) openedCount++;
                openUntil = DateTimeOffset.UtcNow.AddSeconds(10);
            }
        }
    }
}

public sealed class SessionServiceUnavailableException : Exception
{
    public SessionServiceUnavailableException() : base("Authentication service unavailable") { }
}
