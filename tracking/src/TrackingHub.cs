using System.Collections.Concurrent;
using Microsoft.AspNetCore.SignalR;

public sealed class TrackingHub(TrackingAccess access, Npgsql.NpgsqlDataSource db) : Hub
{
    private static readonly ConcurrentDictionary<string, (long TripId, HttpRequest Request)> Connections = new();
    public static string Group(long tripId) => $"trip:{tripId}";

    public async Task JoinTrip(long tripId)
    {
        var request = Context.GetHttpContext()?.Request ?? throw new HubException("No request");
        if (await access.CheckAsync(tripId, request) is not null) throw new HubException("Trip access denied");
        if (Connections.TryGetValue(Context.ConnectionId, out var prior))
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, Group(prior.TripId));
        Connections[Context.ConnectionId] = (tripId, request);
        await Groups.AddToGroupAsync(Context.ConnectionId, Group(tripId));
        await TrackingAudit.LogAsync(db, request, tripId, "JOIN_HUB");
    }

    public override Task OnDisconnectedAsync(Exception? exception)
    {
        Connections.TryRemove(Context.ConnectionId, out _);
        return base.OnDisconnectedAsync(exception);
    }

    public static async Task RevokeChangedAsync(long tripId, TrackingAccess access, IHubContext<TrackingHub> hub)
    {
        foreach (var (connectionId, member) in Connections)
            if (member.TripId == tripId && await access.CheckAsync(tripId, member.Request) is not null)
            {
                Connections.TryRemove(connectionId, out _);
                await hub.Groups.RemoveFromGroupAsync(connectionId, Group(tripId));
            }
    }
}
