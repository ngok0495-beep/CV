using System.Globalization;
using Bus.Api;
using MailKit;
using MailKit.Security;
using MimeKit;
using Npgsql;

public static class NotificationTicketSchema
{
    public static async Task ApplyAsync(NpgsqlDataSource db)
    {
        await using var command = db.CreateCommand("""
            CREATE TABLE IF NOT EXISTS delivery_jobs (
                id BIGINT GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
                event_id UUID NOT NULL UNIQUE, ticket_id BIGINT NOT NULL UNIQUE,
                user_id BIGINT NOT NULL, booking_id BIGINT NOT NULL,
                status VARCHAR(20) NOT NULL DEFAULT 'PENDING' CHECK (status IN ('PENDING','SENT','FAILED')),
                attempts INTEGER NOT NULL DEFAULT 0, next_attempt_at TIMESTAMPTZ NOT NULL DEFAULT now(),
                error_message TEXT, sent_at TIMESTAMPTZ, created_at TIMESTAMPTZ NOT NULL DEFAULT now()
            );
            CREATE INDEX IF NOT EXISTS delivery_jobs_pending_idx ON delivery_jobs(next_attempt_at) WHERE status='PENDING';
            """);
        await command.ExecuteNonQueryAsync();
    }
}

public sealed class NotificationTicketInbox : IOutboxBusinessHandler
{
    public async Task ApplyAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, OutboxEnvelope message)
    {
        if (message.Source != "ticket" || message.Type != "ticket.issued") return;
        var payload = message.Payload;
        var ticketId = long.Parse(payload.GetProperty("ticket_id").ToString(), CultureInfo.InvariantCulture);
        var userId = long.Parse(payload.GetProperty("user_id").ToString(), CultureInfo.InvariantCulture);
        var bookingId = long.Parse(payload.GetProperty("booking_id").ToString(), CultureInfo.InvariantCulture);
        if (ticketId != message.AggregateId || ticketId < 1 || userId < 1 || bookingId < 1)
            throw new InvalidOperationException("Invalid ticket event");
        await using var insert = new NpgsqlCommand("""
            INSERT INTO delivery_jobs(event_id,ticket_id,user_id,booking_id)
            VALUES (@event,@ticket,@user,@booking) ON CONFLICT DO NOTHING
            """, connection, transaction);
        insert.Parameters.AddWithValue("event", message.Id);
        insert.Parameters.AddWithValue("ticket", ticketId);
        insert.Parameters.AddWithValue("user", userId);
        insert.Parameters.AddWithValue("booking", bookingId);
        await insert.ExecuteNonQueryAsync();
    }
}

public sealed class NotificationDeliveryWorker(NpgsqlDataSource db, IHttpClientFactory clients,
    ILogger<NotificationDeliveryWorker> logger) : BackgroundService
{
    private sealed record Job(long Id, long TicketId, long UserId, long BookingId, int Attempts);
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var jobs = new List<Job>();
                await using (var command = db.CreateCommand("""
                    SELECT id,ticket_id,user_id,booking_id,attempts FROM delivery_jobs
                    WHERE status='PENDING' AND next_attempt_at<=now() ORDER BY id LIMIT 20
                    """))
                await using (var reader = await command.ExecuteReaderAsync(stoppingToken))
                    while (await reader.ReadAsync(stoppingToken))
                        jobs.Add(new Job(reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2),
                            reader.GetInt64(3), reader.GetInt32(4)));
                foreach (var job in jobs)
                {
                    try
                    {
                        await Send(job, stoppingToken);
                        await using var done = db.CreateCommand("UPDATE delivery_jobs SET status='SENT',sent_at=now(),error_message=NULL WHERE id=@id AND status='PENDING'");
                        done.Parameters.AddWithValue("id", job.Id);
                        await done.ExecuteNonQueryAsync(stoppingToken);
                    }
                    catch (Exception error) when (!stoppingToken.IsCancellationRequested)
                    {
                        logger.LogWarning(error, "Ticket notification job {JobId} failed", job.Id);
                        await using var retry = db.CreateCommand("""
                            UPDATE delivery_jobs SET attempts=attempts+1,
                                status=CASE WHEN attempts>=9 THEN 'FAILED' ELSE 'PENDING' END,
                                next_attempt_at=now()+@delay,error_message=@error WHERE id=@id
                            """);
                        retry.Parameters.AddWithValue("id", job.Id);
                        retry.Parameters.AddWithValue("delay", TimeSpan.FromSeconds(Math.Min(300, 1 << Math.Min(job.Attempts + 1, 8))));
                        retry.Parameters.AddWithValue("error", error.GetType().Name);
                        await retry.ExecuteNonQueryAsync(stoppingToken);
                    }
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) { logger.LogWarning(error, "Ticket notification batch failed"); }
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }

    private async Task Send(Job job, CancellationToken token)
    {
        using var client = clients.CreateClient("user-profile");
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/users/{job.UserId}");
        request.Headers.Add("x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY"));
        using var response = await client.SendAsync(request, token);
        response.EnsureSuccessStatusCode();
        using var profile = await System.Text.Json.JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(token), cancellationToken: token);
        var email = profile.RootElement.GetProperty("email").GetString();
        if (string.IsNullOrWhiteSpace(email)) throw new InvalidOperationException("Ticket owner has no email");
        var host = Environment.GetEnvironmentVariable("SMTP_HOST") ?? throw new InvalidOperationException("SMTP_HOST is required");
        var sender = Environment.GetEnvironmentVariable("SMTP_FROM") ?? throw new InvalidOperationException("SMTP_FROM is required");
        var port = int.TryParse(Environment.GetEnvironmentVariable("SMTP_PORT"), out var configured) ? configured : 1025;
        var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse(sender));
        message.To.Add(MailboxAddress.Parse(email));
        message.Subject = $"BusBooking demo ticket #{job.TicketId}";
        message.Body = new TextPart("plain") { Text = $"Your sandbox booking #{job.BookingId} has a ticket. Sign in to view /tickets/{job.TicketId} and its QR code. This is a demo, not a real travel ticket." };
        using var smtp = new MailKit.Net.Smtp.SmtpClient();
        await smtp.ConnectAsync(host, port, SecureSocketOptions.Auto, token);
        await smtp.SendAsync(message);
        await smtp.DisconnectAsync(true, token);
    }
}
