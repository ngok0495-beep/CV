using System.Globalization;
using BusBooking.Contracts.Dispatch.V1;
using Grpc.Core;
using Npgsql;

public sealed class AssignmentQueryGrpcService(NpgsqlDataSource db) : AssignmentQuery.AssignmentQueryBase
{
    public override async Task<AssignmentSnapshot> GetAssignmentSnapshot(GetAssignmentSnapshotRequest request, ServerCallContext context)
    {
        if (context.RequestHeaders.GetValue("x-api-key") != Environment.GetEnvironmentVariable("INTERNAL_API_KEY"))
            throw new RpcException(new Status(StatusCode.Unauthenticated, "Invalid internal key"));
        if (request.TripId < 1) throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid trip"));
        await using var cmd = db.CreateCommand("""
            SELECT id,trip_id,driver_id,operator_id,vehicle_id,status,starts_at,ends_at
            FROM trip_assignments WHERE trip_id=@trip AND status IN ('ASSIGNED','ACCEPTED')
            """);
        cmd.Parameters.AddWithValue("trip", request.TripId);
        await using var reader = await cmd.ExecuteReaderAsync(context.CancellationToken);
        if (!await reader.ReadAsync(context.CancellationToken)) throw new RpcException(new Status(StatusCode.NotFound, "Active assignment not found"));
        return new AssignmentSnapshot
        {
            AssignmentId = reader.GetInt64(0), TripId = reader.GetInt64(1), DriverId = reader.GetInt64(2),
            OperatorId = reader.GetInt64(3), VehicleId = reader.GetInt64(4), Status = reader.GetString(5),
            DepartureAtUtc = reader.GetDateTime(6).ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            ArrivalAtUtc = reader.GetDateTime(7).ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
        };
    }
}
