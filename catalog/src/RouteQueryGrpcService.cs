using System.Globalization;
using System.Data;
using BusBooking.Contracts.Catalog.V1;
using Grpc.Core;
using Npgsql;

public sealed class RouteQueryGrpcService(NpgsqlDataSource db) : RouteQuery.RouteQueryBase
{
    public override async Task<OperatorSnapshot> GetOperatorSnapshot(GetOperatorSnapshotRequest request, ServerCallContext context)
    {
        RequireKey(context);
        if (request.OperatorId < 1) throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid operator"));
        await using var command = db.CreateCommand("SELECT status FROM operators WHERE id=@id");
        command.Parameters.AddWithValue("id", request.OperatorId);
        var status = await command.ExecuteScalarAsync(context.CancellationToken) as string
            ?? throw new RpcException(new Status(StatusCode.NotFound, "Operator not found"));
        return new OperatorSnapshot { OperatorId = request.OperatorId, Active = status == "ACTIVE" };
    }

    public override async Task<RouteSnapshot> GetRouteSnapshot(GetRouteSnapshotRequest request, ServerCallContext context)
    {
        RequireKey(context);

        if (!long.TryParse(request.RouteId, NumberStyles.None, CultureInfo.InvariantCulture, out var routeId) || routeId < 1)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid route id"));

        await using var command = db.CreateCommand("""
            SELECT r.id, r.origin_station_id, r.destination_station_id, origin.city, destination.city,
                   r.distance_km, r.duration_min, r.version
            FROM routes r
            JOIN stations origin ON origin.id = r.origin_station_id
            JOIN stations destination ON destination.id = r.destination_station_id
            WHERE r.id = @id AND r.is_active = true
            """);
        command.Parameters.AddWithValue("id", routeId);
        await using var reader = await command.ExecuteReaderAsync(context.CancellationToken);
        if (!await reader.ReadAsync(context.CancellationToken))
            throw new RpcException(new Status(StatusCode.NotFound, "Route not found"));

        return new RouteSnapshot
        {
            RouteId = reader.GetInt64(0).ToString(CultureInfo.InvariantCulture),
            OriginStationId = reader.GetInt64(1).ToString(CultureInfo.InvariantCulture),
            DestinationStationId = reader.GetInt64(2).ToString(CultureInfo.InvariantCulture),
            OriginCity = reader.GetString(3),
            DestinationCity = reader.GetString(4),
            DistanceKm = reader.GetDecimal(5).ToString(CultureInfo.InvariantCulture),
            DurationMinutes = reader.GetInt32(6),
            Version = reader.GetInt64(7)
        };
    }

    public override async Task<BusSnapshot> GetBusSnapshot(GetBusSnapshotRequest request, ServerCallContext context)
    {
        RequireKey(context);
        if (!long.TryParse(request.BusId, NumberStyles.None, CultureInfo.InvariantCulture, out var busId) || busId < 1)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid bus id"));

        await using var connection = await db.OpenConnectionAsync(context.CancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, context.CancellationToken);
        await using var busCommand = new NpgsqlCommand("""
            SELECT b.id, b.operator_id, b.plate_number, b.total_seats, b.version, o.status
            FROM buses b JOIN operators o ON o.id = b.operator_id WHERE b.id = @id
            """, connection, transaction);
        busCommand.Parameters.AddWithValue("id", busId);
        BusSnapshot snapshot;
        await using (var reader = await busCommand.ExecuteReaderAsync(context.CancellationToken))
        {
            if (!await reader.ReadAsync(context.CancellationToken))
                throw new RpcException(new Status(StatusCode.NotFound, "Bus not found"));
            snapshot = new BusSnapshot
            {
                BusId = reader.GetInt64(0).ToString(CultureInfo.InvariantCulture),
                OperatorId = reader.GetInt64(1).ToString(CultureInfo.InvariantCulture),
                PlateNumber = reader.GetString(2),
                TotalSeats = reader.GetInt32(3),
                Version = reader.GetInt64(4),
                OperatorActive = reader.GetString(5) == "ACTIVE"
            };
        }
        await using var seats = new NpgsqlCommand("""
            SELECT seat_code, floor, row_no, col_no FROM seat_templates
            WHERE bus_id = @id ORDER BY floor, row_no, col_no, seat_code
            """, connection, transaction);
        seats.Parameters.AddWithValue("id", busId);
        await using (var seatReader = await seats.ExecuteReaderAsync(context.CancellationToken))
        {
            while (await seatReader.ReadAsync(context.CancellationToken))
                snapshot.Seats.Add(new SeatLayout
                {
                    SeatCode = seatReader.GetString(0), Floor = seatReader.GetInt16(1),
                    RowNo = seatReader.GetInt16(2), ColNo = seatReader.GetInt16(3)
                });
        }
        await transaction.CommitAsync(context.CancellationToken);
        return snapshot;
    }

    private static void RequireKey(ServerCallContext context)
    {
        var suppliedKey = context.RequestHeaders.FirstOrDefault(header => header.Key == "x-api-key")?.Value;
        var expectedKey = Environment.GetEnvironmentVariable("INTERNAL_API_KEY");
        if (string.IsNullOrEmpty(expectedKey) || suppliedKey != expectedKey)
            throw new RpcException(new Status(StatusCode.Unauthenticated, "Service credential required"));
    }
}
