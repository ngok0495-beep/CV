using System.Globalization;
using BusBooking.Contracts.Trip.V1;
using Grpc.Core;
using Npgsql;

public sealed class TripQueryGrpcService(NpgsqlDataSource db) : TripQuery.TripQueryBase
{
    public override async Task<AssignmentTripSnapshot> GetAssignmentTripSnapshot(GetAssignmentTripSnapshotRequest request, ServerCallContext context)
    {
        if (context.RequestHeaders.GetValue("x-api-key") != Environment.GetEnvironmentVariable("INTERNAL_API_KEY"))
            throw new RpcException(new Status(StatusCode.Unauthenticated, "Invalid internal key"));
        if (request.TripId < 1) throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid trip"));
        await using var command = db.CreateCommand("SELECT id,operator_id,bus_id,departure_time,arrival_time,status,snapshot_at,route_id,origin_city,destination_city FROM trips WHERE id=@id");
        command.Parameters.AddWithValue("id", request.TripId);
        await using var reader = await command.ExecuteReaderAsync(context.CancellationToken);
        if (!await reader.ReadAsync(context.CancellationToken)) throw new RpcException(new Status(StatusCode.NotFound, "Trip not found"));
        if (reader.IsDBNull(1) || reader.IsDBNull(6)) throw new RpcException(new Status(StatusCode.FailedPrecondition, "Trip snapshot incomplete"));
        return new AssignmentTripSnapshot
        {
            TripId = reader.GetInt64(0), OperatorId = reader.GetInt64(1), VehicleId = reader.GetInt64(2),
            DepartureAtUtc = reader.GetDateTime(3).ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            ArrivalAtUtc = reader.GetDateTime(4).ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            Status = reader.GetString(5), RouteId = reader.GetInt64(7),
            OriginCity = reader.IsDBNull(8) ? "" : reader.GetString(8),
            DestinationCity = reader.IsDBNull(9) ? "" : reader.GetString(9)
        };
    }
}
