using System.Globalization;
using System.Data;
using BusBooking.Contracts.Catalog.V1;
using BusBooking.Contracts.Fleet.V1;
using Grpc.Core;
using Npgsql;

public sealed class VehicleQueryGrpcService(NpgsqlDataSource db, RouteQuery.RouteQueryClient catalog)
    : VehicleQuery.VehicleQueryBase
{
    public override async Task<VehicleSnapshot> GetVehicleSnapshot(GetVehicleSnapshotRequest request, ServerCallContext context)
    {
        RequireKey(context);
        if (request.VehicleId < 1
            || !DateTime.TryParse(request.DepartureAtUtc, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var departure)
            || !DateTime.TryParse(request.ArrivalAtUtc, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var arrival)
            || arrival <= departure)
            throw Error(StatusCode.InvalidArgument, "Invalid vehicle or schedule");

        await using var connection = await db.OpenConnectionAsync(context.CancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, context.CancellationToken);
        VehicleSnapshot result;
        string status;
        await using (var command = new NpgsqlCommand("""
            SELECT id,operator_id,plate_number,total_seats,version,status
            FROM vehicles WHERE id=@id
            """, connection, transaction))
        {
            command.Parameters.AddWithValue("id", request.VehicleId);
            await using var reader = await command.ExecuteReaderAsync(context.CancellationToken);
            if (!await reader.ReadAsync(context.CancellationToken)) throw Error(StatusCode.NotFound, "Vehicle not found");
            result = new VehicleSnapshot
            {
                VehicleId = reader.GetInt64(0), OperatorId = reader.GetInt64(1),
                PlateNumber = reader.GetString(2), TotalSeats = reader.GetInt32(3), Version = reader.GetInt64(4)
            };
            status = reader.GetString(5);
        }
        if (status != "ACTIVE") throw Error(StatusCode.FailedPrecondition, "Vehicle is unavailable");
        await using (var maintenance = new NpgsqlCommand("""
            SELECT EXISTS (SELECT 1 FROM maintenance_records WHERE vehicle_id=@id AND status='PLANNED'
                AND tstzrange(starts_at,ends_at,'[)') && tstzrange(@departure,@arrival,'[)'))
            """, connection, transaction))
        {
            maintenance.Parameters.AddWithValue("id", request.VehicleId);
            maintenance.Parameters.AddWithValue("departure", departure);
            maintenance.Parameters.AddWithValue("arrival", arrival);
            if (await maintenance.ExecuteScalarAsync(context.CancellationToken) is true)
                throw Error(StatusCode.FailedPrecondition, "Vehicle has maintenance during trip");
        }
        await using var seats = new NpgsqlCommand("""
            SELECT seat_code,floor,row_no,col_no FROM seat_layouts WHERE vehicle_id=@id
            ORDER BY floor,row_no,col_no,seat_code
            """, connection, transaction);
        seats.Parameters.AddWithValue("id", request.VehicleId);
        await using (var seatReader = await seats.ExecuteReaderAsync(context.CancellationToken))
            while (await seatReader.ReadAsync(context.CancellationToken)) result.Seats.Add(new VehicleSeat
            {
                SeatCode = seatReader.GetString(0), Floor = seatReader.GetInt16(1),
                RowNo = seatReader.GetInt16(2), ColNo = seatReader.GetInt16(3)
            });
        if (result.Seats.Count == 0 || result.Seats.Count != result.TotalSeats)
            throw Error(StatusCode.FailedPrecondition, "Vehicle seat layout is incomplete");
        await transaction.CommitAsync(context.CancellationToken);
        var operatorStatus = await catalog.GetOperatorSnapshotAsync(new GetOperatorSnapshotRequest
        {
            OperatorId = result.OperatorId
        }, new Metadata { { "x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY")! } },
            deadline: DateTime.UtcNow.AddSeconds(3), cancellationToken: context.CancellationToken);
        if (!operatorStatus.Active) throw Error(StatusCode.FailedPrecondition, "Operator is inactive");
        return result;
    }

    private static void RequireKey(ServerCallContext context)
    {
        if (context.RequestHeaders.GetValue("x-api-key") != Environment.GetEnvironmentVariable("INTERNAL_API_KEY"))
            throw Error(StatusCode.Unauthenticated, "Invalid internal key");
    }
    private static RpcException Error(StatusCode status, string message) => new(new Status(status, message));
}
