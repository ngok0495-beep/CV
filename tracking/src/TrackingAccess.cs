using System.Net.Http.Json;
using Bus.Api;
using BusBooking.Contracts.Dispatch.V1;
using BusBooking.Contracts.Trip.V1;
using Grpc.Core;
using Npgsql;

public sealed class TrackingAccess(TripQuery.TripQueryClient trips, AssignmentQuery.AssignmentQueryClient assignments,
    IHttpClientFactory clients)
{
    public async Task<IResult?> CheckAsync(long tripId, HttpRequest request, bool history = false)
    {
        if (tripId < 1) return Results.BadRequest();
        if (request.HttpContext.User.Identity?.IsAuthenticated != true) return Results.Challenge();
        if (request.HttpContext.User.HasClaim("pwd_change", "true")) return Results.Forbid();
        if (!await ServiceSessionValidation.IsActiveAsync(request, clients)) return Results.Challenge();
        AssignmentTripSnapshot trip;
        try { trip = await trips.GetAssignmentTripSnapshotAsync(new() { TripId = tripId },
            new Metadata { { "x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY")! } }, deadline: DateTime.UtcNow.AddSeconds(3)); }
        catch (RpcException error) when (error.StatusCode == StatusCode.NotFound) { return Results.NotFound(); }
        catch (RpcException) { return Results.StatusCode(503); }
        if (request.HttpContext.User.IsInRole("ADMIN")) return null;
        if (request.HttpContext.User.IsInRole("USER"))
        {
            if (history) return Results.NotFound();
            using var query = new HttpRequestMessage(HttpMethod.Get, $"/internal/trips/{tripId}/users/{StaffAccess.AccountId(request)}/access");
            query.Headers.Add("x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY"));
            try
            {
                using var response = await clients.CreateClient("ticket-access").SendAsync(query);
                if (!response.IsSuccessStatusCode) return Results.StatusCode(503);
                var result = await response.Content.ReadFromJsonAsync<TicketAccessResult>();
                return result?.Allowed == true ? null : Results.NotFound();
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException) { return Results.StatusCode(503); }
        }
        if (request.HttpContext.User.IsInRole("EMPLOYEE"))
        {
            var scope = await EmployeeOperatorScope.GetAsync(request, clients);
            return scope.Error ?? (scope.OperatorId == trip.OperatorId ? null : Results.NotFound());
        }
        if (request.HttpContext.User.IsInRole("DRIVER"))
        {
            try
            {
                var assignment = await assignments.GetAssignmentSnapshotAsync(new() { TripId = tripId },
                    new Metadata { { "x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY")! } }, deadline: DateTime.UtcNow.AddSeconds(3));
                if (assignment.DriverId != StaffAccess.AccountId(request) || assignment.Status != "ACCEPTED") return Results.NotFound();
                return await DriverOperatorScope.VerifyAsync(request, clients, trip.OperatorId);
            }
            catch (RpcException error) when (error.StatusCode == StatusCode.NotFound) { return Results.NotFound(); }
            catch (RpcException) { return Results.StatusCode(503); }
        }
        return Results.Forbid();
    }
    private sealed record TicketAccessResult(bool Allowed);
}
