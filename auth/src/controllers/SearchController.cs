using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Auth.Controllers;

[ApiController]
[Authorize]
[Route("api")]
public sealed class SearchController(IHttpClientFactory clients) : ControllerBase
{
    private const int MaxRecords = 2000;
    private static readonly TimeSpan LocalOffset = TimeSpan.FromHours(7);

    [HttpGet("locations")]
    public async Task<IActionResult> Locations(CancellationToken cancellationToken)
    {
        try
        {
            var stations = await FetchAllAsync(clients.CreateClient("catalog"), "/stations", cancellationToken);
            var cities = stations.Select(station => Text(station, "city"))
                .Where(city => !string.IsNullOrWhiteSpace(city))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(city => city, StringComparer.CurrentCultureIgnoreCase);
            return Ok(cities);
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            return StatusCode(503, new { error = "Catalog service is unavailable" });
        }
    }

    [HttpGet("trips/search")]
    public async Task<IActionResult> Search([FromQuery] string? from, [FromQuery] string? to,
        [FromQuery] string? date, [FromQuery] string? returnDate, [FromQuery] int passengers = 1,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(from) || string.IsNullOrWhiteSpace(to) || from.Length > 120 || to.Length > 120 ||
            string.Equals(from.Trim(), to.Trim(), StringComparison.OrdinalIgnoreCase) || passengers is < 1 or > 4 ||
            !DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var departureDate) ||
            (returnDate is not null && !DateOnly.TryParseExact(returnDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _)))
            return BadRequest(new { error = "Invalid search criteria" });
        DateOnly? returnDay = returnDate is null ? null : DateOnly.ParseExact(returnDate, "yyyy-MM-dd", CultureInfo.InvariantCulture);
        if (returnDay < departureDate) return BadRequest(new { error = "Return date must be after departure date" });

        try
        {
            var catalog = clients.CreateClient("catalog");
            var trip = clients.CreateClient("trip");
            var stationsTask = FetchAllAsync(catalog, "/stations", cancellationToken);
            var routesTask = FetchAllAsync(catalog, "/routes", cancellationToken);
            var tripsTask = FetchAllAsync(trip, "/trips", cancellationToken);
            var seatsTask = FetchAllAsync(trip, "/trip_seats", cancellationToken);
            await Task.WhenAll(stationsTask, routesTask, tripsTask, seatsTask);

            var stations = stationsTask.Result.ToDictionary(station => Text(station, "id"));
            var routes = routesTask.Result.ToDictionary(route => Text(route, "id"));
            var availableSeats = seatsTask.Result.Where(seat => Text(seat, "status") == "AVAILABLE")
                .GroupBy(seat => Text(seat, "trip_id"))
                .ToDictionary(group => group.Key, group => group.Count());

            object[] FindTrips(string origin, string destination, DateOnly day) => tripsTask.Result
                .Where(item => Text(item, "status") == "SCHEDULED")
                .Select(item =>
                {
                    if (!routes.TryGetValue(Text(item, "route_id"), out var route) ||
                        !stations.TryGetValue(Text(route, "origin_station_id"), out var start) ||
                        !stations.TryGetValue(Text(route, "destination_station_id"), out var end) ||
                        !DateTimeOffset.TryParse(Text(item, "departure_time"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var departure) ||
                        !DateTimeOffset.TryParse(Text(item, "arrival_time"), CultureInfo.InvariantCulture, DateTimeStyles.None, out var arrival) ||
                        !decimal.TryParse(Text(item, "base_price"), NumberStyles.Number, CultureInfo.InvariantCulture, out var price))
                        return null;
                    var seats = availableSeats.GetValueOrDefault(Text(item, "id"));
                    if (seats < passengers || departure <= DateTimeOffset.UtcNow.AddMinutes(40) ||
                        DateOnly.FromDateTime(departure.ToOffset(LocalOffset).DateTime) != day ||
                        !Matches(start, origin) || !Matches(end, destination)) return null;
                    return new
                    {
                        id = Text(item, "id"),
                        from = Text(start, "city"), to = Text(end, "city"),
                        departure_time = departure, arrival_time = arrival,
                        price, available_seats = seats
                    };
                })
                .Where(item => item is not null)
                .OrderBy(item => item!.departure_time)
                .Cast<object>().ToArray();

            return Ok(new { outbound = FindTrips(from.Trim(), to.Trim(), departureDate),
                inbound = returnDay is null ? null : FindTrips(to.Trim(), from.Trim(), returnDay.Value) });
        }
        catch (Exception error) when (error is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            return StatusCode(503, new { error = "Search services are unavailable" });
        }
    }

    private static bool Matches(JsonElement station, string place) =>
        string.Equals(Text(station, "city"), place, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(Text(station, "name"), place, StringComparison.OrdinalIgnoreCase);

    private static string Text(JsonElement value, string name) => value.TryGetProperty(name, out var field) ? field.ToString() : "";

    private static async Task<List<JsonElement>> FetchAllAsync(HttpClient client, string path, CancellationToken cancellationToken)
    {
        var all = new List<JsonElement>();
        for (var offset = 0; offset <= MaxRecords; offset += 100)
        {
            using var response = await client.GetAsync($"{path}?limit=100&offset={offset}", cancellationToken);
            response.EnsureSuccessStatusCode();
            var page = await response.Content.ReadFromJsonAsync<List<JsonElement>>(cancellationToken);
            if (page is null) throw new JsonException("Expected an array");
            if (offset == MaxRecords && page.Count != 0) throw new InvalidOperationException("Search dataset exceeds supported size");
            all.AddRange(page);
            if (page.Count < 100) return all;
        }
        return all;
    }
}
