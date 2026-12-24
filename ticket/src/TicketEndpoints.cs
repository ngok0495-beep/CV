using System.Security.Claims;
using Bus.Api;
using Npgsql;
using QRCoder;

public static class TicketEndpoints
{
    public static void Map(WebApplication app)
    {
        _ = TicketBookingInbox.Token(1);
        app.MapGet("/tickets/me", GetMine);
        app.MapGet("/tickets/{id:long}", GetOne);
        app.MapGet("/tickets/{id:long}/qr", GetQr);
    }

    private static async Task<IResult> GetMine(HttpRequest request, NpgsqlDataSource db, IHttpClientFactory clients)
    {
        var actor = await Actor(request, clients);
        if (actor is null) return Results.Challenge();
        await using var command = db.CreateCommand("""
            SELECT id,booking_id,booking_item_id,trip_id,seat_code,status,issued_at
            FROM tickets WHERE user_id=@user ORDER BY issued_at DESC,id DESC LIMIT 100
            """);
        command.Parameters.AddWithValue("user", actor.Value);
        return Results.Ok(await ApiHost.ReadRows(command));
    }

    private static async Task<IResult> GetOne(HttpRequest request, long id, NpgsqlDataSource db, IHttpClientFactory clients)
    {
        var actor = await Actor(request, clients);
        if (actor is null) return Results.Challenge();
        await using var command = db.CreateCommand("""
            SELECT id,booking_id,booking_item_id,trip_id,seat_code,status,issued_at
            FROM tickets WHERE id=@id AND user_id=@user
            """);
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("user", actor.Value);
        var rows = await ApiHost.ReadRows(command);
        return rows.Count == 0 ? Results.NotFound() : Results.Ok(rows[0]);
    }

    private static async Task<IResult> GetQr(HttpRequest request, long id, NpgsqlDataSource db, IHttpClientFactory clients)
    {
        var actor = await Actor(request, clients);
        if (actor is null) return Results.Challenge();
        await using var command = db.CreateCommand("SELECT qr_token_hash,status FROM tickets WHERE id=@id AND user_id=@user");
        command.Parameters.AddWithValue("id", id);
        command.Parameters.AddWithValue("user", actor.Value);
        await using var reader = await command.ExecuteReaderAsync();
        if (!await reader.ReadAsync()) return Results.NotFound();
        var hash = reader.GetString(0).Trim();
        var status = reader.GetString(1);
        if (status != "ISSUED") return Results.Conflict(new { error = "Ticket is not valid" });
        var token = TicketBookingInbox.Token(id);
        if (TicketBookingInbox.Hash(token) != hash) throw new InvalidOperationException("Ticket token hash mismatch");
        using var qrData = QRCodeGenerator.GenerateQrCode($"busbooking:v1:{id}:{token}", QRCodeGenerator.ECCLevel.Q);
        using var renderer = new SvgQRCode(qrData);
        var svg = renderer.GetGraphic();
        request.HttpContext.Response.Headers.CacheControl = "no-store";
        return Results.Content(svg, "image/svg+xml; charset=utf-8");
    }

    private static async Task<long?> Actor(HttpRequest request, IHttpClientFactory clients)
    {
        if (request.HttpContext.User.Identity?.IsAuthenticated != true
            || !request.HttpContext.User.IsInRole("USER")
            || !long.TryParse(request.HttpContext.User.FindFirstValue("sub"), out var actor) || actor < 1)
            return null;
        return await ServiceSessionValidation.IsActiveAsync(request, clients) ? actor : null;
    }
}
