using System.Net.Http.Headers;
using Microsoft.AspNetCore.Http;

namespace Bus.Api;

public static class ServiceSessionValidation
{
    public static async Task<bool> IsActiveAsync(HttpRequest request, IHttpClientFactory clients)
    {
        AuthenticationHeaderValue? bearer;
        if (!AuthenticationHeaderValue.TryParse(request.Headers.Authorization, out bearer)
            && request.Path.StartsWithSegments("/hubs/tracking") && request.Query.TryGetValue("access_token", out var token))
            bearer = new AuthenticationHeaderValue("Bearer", token.ToString());
        if (bearer?.Scheme != "Bearer" || string.IsNullOrWhiteSpace(bearer.Parameter)) return false;
        using var message = new HttpRequestMessage(HttpMethod.Get, "/internal/auth/session");
        message.Headers.Authorization = bearer;
        message.Headers.Add("x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY"));
        try
        {
            using var response = await clients.CreateClient("auth-session").SendAsync(message);
            return response.IsSuccessStatusCode;
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        {
            return false;
        }
    }
}
