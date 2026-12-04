using System.Globalization;
using BusBooking.Contracts.Catalog.V1;
using Grpc.Core;
using Npgsql;

public sealed class RouteQueryGrpcService(NpgsqlDataSource db) : RouteQuery.RouteQueryBase
{
    public override async Task<RouteSnapshot> GetRouteSnapshot(GetRouteSnapshotRequest request, ServerCallContext context)
    {
        var suppliedKey = context.RequestHeaders.FirstOrDefault(header => header.Key == "x-api-key")?.Value;
        var expectedKey = Environment.GetEnvironmentVariable("INTERNAL_API_KEY");
        if (string.IsNullOrEmpty(expectedKey) || suppliedKey != expectedKey)
            throw new RpcException(new Status(StatusCode.Unauthenticated, "Service credential required"));

        if (!long.TryParse(request.RouteId, NumberStyles.None, CultureInfo.InvariantCulture, out var routeId) || routeId < 1)
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Invalid route id"));

        await using var command = db.CreateCommand("""
            SELECT r.id, r.origin_station_id, r.destination_station_id, origin.city, destination.city,
                   r.distance_km, r.duration_min
            FROM routes r
            JOIN stations origin ON origin.id = r.origin_station_id
            JOIN stations destination ON destination.id = r.destination_station_id
            WHERE r.id = @id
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
            Version = 0 // Legacy routes have no version column yet; zero means unspecified.
        };
    }
}
