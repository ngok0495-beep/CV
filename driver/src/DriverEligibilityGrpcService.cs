using System.Globalization;
using System.Net.Http.Json;
using BusBooking.Contracts.Driver.V1;
using Grpc.Core;
using Npgsql;

public sealed class DriverEligibilityGrpcService(NpgsqlDataSource db, IHttpClientFactory clients)
    : DriverEligibility.DriverEligibilityBase
{
    public override async Task<DriverEligibilityReply> GetDriverEligibility(GetDriverEligibilityRequest request, ServerCallContext context)
    {
        if (context.RequestHeaders.GetValue("x-api-key") != Environment.GetEnvironmentVariable("INTERNAL_API_KEY"))
            throw Rpc(StatusCode.Unauthenticated, "Invalid internal key");
        if (request.DriverId < 1 || !DateTime.TryParse(request.DepartureAtUtc, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var departure)
            || !DateTime.TryParse(request.ArrivalAtUtc, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var arrival)
            || arrival <= departure) throw Rpc(StatusCode.InvalidArgument, "Invalid driver or schedule");
        long operatorId;
        bool localActive, license, unavailable;
        await using (var command = db.CreateCommand("""
            SELECT operator_id,auth_active,
                EXISTS(SELECT 1 FROM driving_licenses l WHERE l.driver_id=d.id AND l.expires_on>=@arrival_date),
                EXISTS(SELECT 1 FROM driver_availabilities a WHERE a.driver_id=d.id AND a.kind='UNAVAILABLE'
                    AND tstzrange(a.starts_at,a.ends_at,'[)') && tstzrange(@departure,@arrival,'[)'))
            FROM drivers d WHERE d.id=@id
            """))
        {
            command.Parameters.AddWithValue("id", request.DriverId);
            command.Parameters.AddWithValue("departure", departure);
            command.Parameters.AddWithValue("arrival", arrival);
            command.Parameters.AddWithValue("arrival_date", DateOnly.FromDateTime(arrival));
            await using var reader = await command.ExecuteReaderAsync(context.CancellationToken);
            if (!await reader.ReadAsync(context.CancellationToken)) throw Rpc(StatusCode.NotFound, "Driver not found");
            operatorId = reader.IsDBNull(0) ? 0 : reader.GetInt64(0);
            localActive = reader.GetBoolean(1);
            license = reader.GetBoolean(2);
            unavailable = reader.GetBoolean(3);
        }
        using var message = new HttpRequestMessage(HttpMethod.Get, $"/internal/auth/accounts/{request.DriverId}/driver-eligibility");
        message.Headers.Add("x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY"));
        try
        {
            using var response = await clients.CreateClient("auth-account").SendAsync(message, context.CancellationToken);
            if (!response.IsSuccessStatusCode) throw Rpc(StatusCode.Unavailable, "Auth account check unavailable");
            var account = await response.Content.ReadFromJsonAsync<AuthEligibility>(cancellationToken: context.CancellationToken);
            if (account is null || !account.Eligible) return new DriverEligibilityReply { DriverId = request.DriverId, OperatorId = operatorId, Reason = "Auth account inactive" };
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException)
        { throw Rpc(StatusCode.Unavailable, "Auth account check unavailable"); }
        var reason = operatorId == 0 ? "Operator unassigned" : !localActive ? "Local account inactive" : !license ? "License expired or missing" : unavailable ? "Driver unavailable" : "";
        return new DriverEligibilityReply { DriverId = request.DriverId, OperatorId = operatorId, Eligible = reason == "", Reason = reason };
    }

    private sealed record AuthEligibility(bool Eligible);
    private static RpcException Rpc(StatusCode status, string message) => new(new Status(status, message));
}
