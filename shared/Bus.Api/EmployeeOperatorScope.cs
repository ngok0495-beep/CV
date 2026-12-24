using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Http;

namespace Bus.Api;

public static class EmployeeOperatorScope
{
    public static async Task<(long? OperatorId, long? ActiveShiftId, IResult? Error)> GetAsync(HttpRequest request, IHttpClientFactory clients)
    {
        using var scopeRequest = new HttpRequestMessage(HttpMethod.Get, $"/internal/employees/{StaffAccess.AccountId(request)}/scope");
        scopeRequest.Headers.Add("x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY"));
        try
        {
            using var response = await clients.CreateClient("employee-scope").SendAsync(scopeRequest);
            if (!response.IsSuccessStatusCode) return (null, null, Results.StatusCode(503));
            using var payload = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
            var root = payload.RootElement;
            if (!root.GetProperty("auth_active").GetBoolean()) return (null, null, Results.Forbid());
            if (!root.TryGetProperty("operator_id", out var value) || value.ValueKind == JsonValueKind.Null ||
                !long.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var operatorId))
                return (null, null, Results.Forbid());
            long? shiftId = root.TryGetProperty("active_shift_id", out var shift) &&
                long.TryParse(shift.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var active)
                ? active : null;
            return (operatorId, shiftId, null);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        { return (null, null, Results.StatusCode(503)); }
    }
}
