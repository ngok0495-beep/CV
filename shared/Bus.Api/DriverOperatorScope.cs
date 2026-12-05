using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Bus.Api;

public static class DriverOperatorScope
{
    public static async Task<IResult?> VerifyAsync(HttpRequest request, IHttpClientFactory clients, long expectedOperator)
    {
        using var scopeRequest = new HttpRequestMessage(HttpMethod.Get, $"/internal/drivers/{StaffAccess.AccountId(request)}/scope");
        scopeRequest.Headers.Add("x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY"));
        try
        {
            using var response = await clients.CreateClient("driver-scope").SendAsync(scopeRequest);
            if (!response.IsSuccessStatusCode) return Results.StatusCode(503);
            using var payload = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
            var root = payload.RootElement;
            if (!root.GetProperty("auth_active").GetBoolean()) return Results.Forbid();
            if (!root.TryGetProperty("operator_id", out var value) || value.ValueKind == JsonValueKind.Null ||
                !long.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var operatorId) ||
                operatorId != expectedOperator) return Results.NotFound();
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        { return Results.StatusCode(503); }
    }
}
