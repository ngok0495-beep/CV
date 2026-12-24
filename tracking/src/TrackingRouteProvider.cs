using System.Net.Http.Json;
using System.Text.Json;
using BusBooking.Contracts.Trip.V1;

public sealed record RoutePlan(IReadOnlyList<(double Latitude, double Longitude)> Points, int DistanceMeters, string Source);

public sealed class TrackingRouteProvider(HttpClient client, ILogger<TrackingRouteProvider> logger)
{
    public async Task<RoutePlan> ResolveAsync(AssignmentTripSnapshot trip)
    {
        var key = Environment.GetEnvironmentVariable("GOOGLE_MAPS_ROUTES_API_KEY");
        if (!string.IsNullOrWhiteSpace(key) && !string.IsNullOrWhiteSpace(trip.OriginCity)
            && !string.IsNullOrWhiteSpace(trip.DestinationCity))
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, "https://routes.googleapis.com/directions/v2:computeRoutes")
                {
                    Content = JsonContent.Create(new { origin = new { address = trip.OriginCity },
                        destination = new { address = trip.DestinationCity }, travelMode = "DRIVE" })
                };
                request.Headers.Add("X-Goog-Api-Key", key);
                request.Headers.Add("X-Goog-FieldMask", "routes.distanceMeters,routes.polyline.encodedPolyline");
                using var response = await client.SendAsync(request);
                response.EnsureSuccessStatusCode();
                using var json = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync());
                var route = json.RootElement.GetProperty("routes")[0];
                var distance = route.GetProperty("distanceMeters").GetInt32();
                var encoded = route.GetProperty("polyline").GetProperty("encodedPolyline").GetString()!;
                var points = Sample(DecodePolyline(encoded), 6);
                if (distance > 0 && points.Count == 6) return new RoutePlan(points, distance, "GOOGLE_ROUTES");
            }
            catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException or ArgumentOutOfRangeException or KeyNotFoundException or IndexOutOfRangeException)
            {
                logger.LogWarning("Google Routes calculation unavailable for trip {TripId}; using fixed demo route", trip.TripId);
            }
        }
        // Deterministic fallback for offline demos and routes without a configured API key.
        var baseLat = 10.75 + (trip.RouteId % 7) * 0.02;
        var baseLon = 106.65 + (trip.RouteId % 7) * 0.02;
        var fixedPoints = Enumerable.Range(1, 6).Select(n => (baseLat + n * 0.008, baseLon + n * 0.01)).ToArray();
        var meters = Enumerable.Range(1, fixedPoints.Length - 1)
            .Sum(i => Distance(fixedPoints[i - 1], fixedPoints[i]));
        return new RoutePlan(fixedPoints, (int)Math.Round(meters), "DEMO_FIXED");
    }

    private static List<(double Latitude, double Longitude)> DecodePolyline(string encoded)
    {
        var points = new List<(double, double)>();
        var index = 0; int latitude = 0, longitude = 0;
        while (index < encoded.Length && points.Count < 10000)
        {
            latitude += ReadDelta(encoded, ref index);
            longitude += ReadDelta(encoded, ref index);
            points.Add((latitude / 100000d, longitude / 100000d));
        }
        return points;
    }

    private static int ReadDelta(string encoded, ref int index)
    {
        var result = 0; var shift = 0; int value;
        do
        {
            if (index >= encoded.Length || shift > 30) throw new InvalidOperationException("Invalid route polyline");
            value = encoded[index++] - 63;
            result |= (value & 0x1f) << shift;
            shift += 5;
        } while (value >= 0x20);
        return (result & 1) != 0 ? ~(result >> 1) : result >> 1;
    }

    private static IReadOnlyList<(double Latitude, double Longitude)> Sample(
        IReadOnlyList<(double Latitude, double Longitude)> points, int count)
    {
        if (points.Count < 2) return [];
        var cumulative = new double[points.Count];
        for (var i = 1; i < points.Count; i++) cumulative[i] = cumulative[i - 1] + Distance(points[i - 1], points[i]);
        if (cumulative[^1] < 1) return [];
        var result = new List<(double, double)>();
        for (var targetIndex = 0; targetIndex < count; targetIndex++)
        {
            var target = cumulative[^1] * targetIndex / (count - 1);
            var segment = Array.FindIndex(cumulative, value => value >= target);
            if (segment <= 0) { result.Add(points[0]); continue; }
            var ratio = (target - cumulative[segment - 1]) / (cumulative[segment] - cumulative[segment - 1]);
            result.Add((points[segment - 1].Latitude + (points[segment].Latitude - points[segment - 1].Latitude) * ratio,
                points[segment - 1].Longitude + (points[segment].Longitude - points[segment - 1].Longitude) * ratio));
        }
        return result;
    }

    private static double Distance((double Latitude, double Longitude) a, (double Latitude, double Longitude) b)
    {
        const double radius = 6371000;
        var latitude = (b.Latitude - a.Latitude) * Math.PI / 180;
        var longitude = (b.Longitude - a.Longitude) * Math.PI / 180;
        var value = Math.Pow(Math.Sin(latitude / 2), 2) + Math.Cos(a.Latitude * Math.PI / 180)
            * Math.Cos(b.Latitude * Math.PI / 180) * Math.Pow(Math.Sin(longitude / 2), 2);
        return 2 * radius * Math.Asin(Math.Min(1, Math.Sqrt(value)));
    }
}
