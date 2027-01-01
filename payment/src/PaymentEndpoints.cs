using System.Globalization;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Bus.Api;
using BusBooking.Contracts.Booking.V1;
using Grpc.Core;
using Npgsql;
using Stripe;

public static class PaymentEndpoints
{
    public sealed record CheckoutRequest(
        [property: JsonPropertyName("booking_id")] long BookingId,
        [property: JsonPropertyName("actor_id")] long ActorId,
        [property: JsonPropertyName("amount_vnd")] decimal AmountVnd,
        [property: JsonPropertyName("hold_expires_at")] DateTime HoldExpiresAt);
    public sealed record ProviderEvent(
        [property: JsonPropertyName("id")] Guid Id,
        [property: JsonPropertyName("payment_id")] long PaymentId,
        [property: JsonPropertyName("transaction_ref")] string TransactionRef,
        [property: JsonPropertyName("amount_vnd")] decimal AmountVnd,
        [property: JsonPropertyName("currency")] string Currency,
        [property: JsonPropertyName("status")] string Status);
    public sealed record RefundRequest(
        [property: JsonPropertyName("payment_id")] long PaymentId,
        [property: JsonPropertyName("booking_id")] long BookingId,
        [property: JsonPropertyName("operation_id")] Guid OperationId,
        [property: JsonPropertyName("reason")] string Reason,
        [property: JsonPropertyName("amount_vnd")] decimal? AmountVnd = null);

    private static string Secret => Environment.GetEnvironmentVariable("MOCK_PAYMENT_SECRET")
        is { Length: >= 32 } value ? value : throw new InvalidOperationException("MOCK_PAYMENT_SECRET must have at least 32 characters");

    public static void Map(WebApplication app)
    {
        _ = Secret;
        app.MapPost("/internal/checkouts", CreateCheckout);
        app.MapPost("/internal/refunds", Refund);
        app.MapPost("/payments/webhooks/mock", Webhook);
        app.MapPost("/payments/webhooks/stripe", StripeWebhook);
        app.MapGet("/sandbox/checkout/{token}", CheckoutPage);
        app.MapPost("/sandbox/checkout/{token}/confirm", ConfirmSandbox);
        app.MapPost("/sandbox/checkout/{token}/pay", PaySandbox);
        app.MapGet("/payments/{id:long}", GetPayment);
    }

    private static async Task<IResult> CreateCheckout(HttpRequest request, CheckoutRequest input, NpgsqlDataSource db,
        BookingQuery.BookingQueryClient booking, StripeTestProvider stripe, ILoggerFactory loggerFactory)
    {
        if (!ApiHost.Authorized(request)) return Results.Unauthorized();
        if (input.BookingId < 1 || input.ActorId < 1 || input.AmountVnd <= 0
            || input.AmountVnd != decimal.Truncate(input.AmountVnd) || input.HoldExpiresAt <= DateTime.UtcNow)
            return Results.BadRequest(new { error = "Invalid checkout request" });
        BookingSnapshotReply snapshot;
        try
        {
            snapshot = await booking.GetPayableBookingAsync(new GetPayableBookingRequest
            {
                BookingId = input.BookingId, ActorId = input.ActorId
            }, new Metadata { { "x-api-key", Environment.GetEnvironmentVariable("INTERNAL_API_KEY")! } },
                deadline: DateTime.UtcNow.AddSeconds(4), cancellationToken: request.HttpContext.RequestAborted);
        }
        catch (RpcException error) when (error.StatusCode is StatusCode.NotFound or StatusCode.PermissionDenied or StatusCode.FailedPrecondition)
        { return Results.Conflict(new { error = "Booking is not payable" }); }
        catch (RpcException error) when (error.StatusCode is StatusCode.Unavailable or StatusCode.DeadlineExceeded)
        { return Results.StatusCode(503); }
        if (snapshot.AmountVnd != decimal.ToInt64(input.AmountVnd)
            || !DateTime.TryParse(snapshot.HoldExpiresAtUtc, CultureInfo.InvariantCulture,
                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var verifiedExpiry)
            || verifiedExpiry != input.HoldExpiresAt.ToUniversalTime())
            return Results.Conflict(new { error = "Checkout amount or hold expiry changed" });
        var token = Token(input.BookingId);
        var method = stripe.Enabled ? "STRIPE_TEST" : "MOCK_HOSTED";
        await using var connection = await db.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var command = new NpgsqlCommand("""
            INSERT INTO payments(booking_id,actor_id,amount,method,status,currency,checkout_expires_at,checkout_token_hash)
            VALUES (@booking,@actor,@amount,@method,'PENDING','VND',@expires,@hash)
            ON CONFLICT (booking_id) DO UPDATE SET booking_id=EXCLUDED.booking_id
            RETURNING id,actor_id,amount,status,checkout_expires_at,method,stripe_checkout_url
            """, connection, transaction);
        command.Parameters.AddWithValue("booking", input.BookingId);
        command.Parameters.AddWithValue("actor", input.ActorId);
        command.Parameters.AddWithValue("amount", input.AmountVnd);
        command.Parameters.AddWithValue("expires", input.HoldExpiresAt);
        command.Parameters.AddWithValue("hash", Sha(token));
        command.Parameters.AddWithValue("method", method);
        await using var reader = await command.ExecuteReaderAsync();
        await reader.ReadAsync();
        var id = reader.GetInt64(0);
        var actor = reader.GetInt64(1);
        var amount = reader.GetDecimal(2);
        var status = reader.GetString(3);
        var expires = reader.GetDateTime(4);
        var storedMethod = reader.GetString(5);
        var stripeUrl = reader.IsDBNull(6) ? null : reader.GetString(6);
        await reader.DisposeAsync();
        if (actor != input.ActorId || amount != input.AmountVnd || expires != input.HoldExpiresAt || storedMethod != method)
            return Results.Conflict(new { error = "Checkout identity or amount changed" });
        await transaction.CommitAsync();
        if (stripe.Enabled)
        {
            if (stripeUrl is null)
            {
                if (expires.AddMinutes(-5) <= DateTime.UtcNow.AddMinutes(30))
                    return Results.Conflict(new { error = "Seat hold is too close to Stripe checkout expiry" });
                Stripe.Checkout.Session session;
                try { session = await stripe.CreateSessionAsync(id, input.BookingId, amount, expires, request.HttpContext.RequestAborted); }
                catch (StripeException error)
                {
                    loggerFactory.CreateLogger("StripeCheckout").LogWarning(
                        "Stripe test checkout failed: HTTP {Status}, code {Code}, parameter {Parameter}",
                        error.HttpStatusCode, error.StripeError?.Code, error.StripeError?.Param);
                    return Results.StatusCode(503);
                }
                catch (InvalidOperationException error)
                {
                    loggerFactory.CreateLogger("StripeCheckout").LogWarning(
                        "Stripe test checkout response rejected: {Reason}", error.Message);
                    return Results.StatusCode(503);
                }
                catch (HttpRequestException error)
                {
                    loggerFactory.CreateLogger("StripeCheckout").LogWarning(
                        "Stripe test checkout transport failed: {Reason}", error.HttpRequestError);
                    return Results.StatusCode(503);
                }
                await using var save = db.CreateCommand("""
                    UPDATE payments SET stripe_session_id=@session,stripe_checkout_url=@url
                    WHERE id=@id AND stripe_session_id IS NULL RETURNING stripe_checkout_url
                    """);
                save.Parameters.AddWithValue("id", id);
                save.Parameters.AddWithValue("session", session.Id);
                save.Parameters.AddWithValue("url", session.Url!);
                stripeUrl = await save.ExecuteScalarAsync() as string;
                if (stripeUrl is null)
                {
                    await using var existing = db.CreateCommand("SELECT stripe_checkout_url FROM payments WHERE id=@id");
                    existing.Parameters.AddWithValue("id", id);
                    stripeUrl = await existing.ExecuteScalarAsync() as string;
                }
                if (stripeUrl is null) return Results.StatusCode(503);
            }
            return Results.Ok(new { payment_id = id.ToString(CultureInfo.InvariantCulture), status,
                checkout_url = stripeUrl, amount_vnd = amount, currency = "VND", expires_at = expires });
        }
        return Results.Ok(new { payment_id = id.ToString(CultureInfo.InvariantCulture), status,
            checkout_url = $"/sandbox/checkout/{token}", amount_vnd = amount, currency = "VND", expires_at = expires });
    }

    private static async Task<IResult> CheckoutPage(string token, NpgsqlDataSource db)
    {
        var payment = await LookupToken(db, token);
        if (payment is null || payment.Value.Method != "MOCK_HOSTED") return Results.NotFound();
        if (payment.Value.Expires <= DateTime.UtcNow || payment.Value.Status != "PENDING")
            return Results.Conflict(new { error = "Checkout is no longer available" });
        var html = $$"""
            <!doctype html><html lang="vi"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
            <title>Thanh toán thử nghiệm | BusBooking</title><style>
            *{box-sizing:border-box}body{margin:0;min-height:100vh;display:grid;place-items:center;padding:24px;background:#f7f3ee;color:#30241d;font:16px Arial,sans-serif}
            main{width:min(100%,480px);padding:32px;border:1px solid #eadbd0;border-radius:20px;background:#fff;box-shadow:0 16px 44px #7c260b18}
            .brand{color:#d94e1f;font-weight:800}h1{font-size:28px;margin:16px 0 8px}p{line-height:1.5;color:#695c53}
            .amount{padding:18px;margin:24px 0;border-radius:12px;background:#fff4eb;display:flex;justify-content:space-between;gap:12px}
            .amount strong{color:#ba411c}button{width:100%;border:0;border-radius:10px;padding:15px;background:#df5828;color:white;font-size:16px;font-weight:700;cursor:pointer}
            a{display:block;text-align:center;margin-top:20px;color:#955031}small{display:block;margin-top:18px;color:#7d7068}
            </style></head><body><main><div class="brand">BusBooking</div><h1>Thanh toán thử nghiệm</h1>
            <p>Ghế của đơn #{{payment.Value.BookingId}} đang được giữ. Xác nhận trước khi hết hạn để nhận vé.</p>
            <div class="amount"><span>Tổng thanh toán</span><strong>{{payment.Value.Amount.ToString("N0", CultureInfo.InvariantCulture)}} ₫</strong></div>
            <form method="post" action="/sandbox/checkout/{{token}}/pay"><button type="submit">Xác nhận thanh toán thử</button></form>
            <a href="/?booking_id={{payment.Value.BookingId}}&amp;payment=cancel">Quay lại đơn hàng</a>
            <small>Chỉ mô phỏng thanh toán; không nhập thông tin thẻ hoặc sử dụng tiền thật.</small>
            </main></body></html>
            """;
        return Results.Content(html, "text/html; charset=utf-8");
    }

    private static async Task<IResult> PaySandbox(string token, NpgsqlDataSource db)
    {
        var payment = await LookupToken(db, token);
        if (payment is null || payment.Value.Method != "MOCK_HOSTED") return Results.NotFound();
        var result = await ConfirmSandbox(token, db);
        return result is IStatusCodeHttpResult { StatusCode: 200 }
            ? Results.Redirect($"/?booking_id={payment.Value.BookingId}&payment=return")
            : result;
    }

    private static async Task<IResult> ConfirmSandbox(string token, NpgsqlDataSource db)
    {
        var payment = await LookupToken(db, token);
        if (payment is null || payment.Value.Method != "MOCK_HOSTED") return Results.NotFound();
        if (payment.Value.Expires <= DateTime.UtcNow && payment.Value.Status == "PENDING")
            return Results.Conflict(new { error = "Checkout expired" });
        if (payment.Value.Status is "SUCCEEDED" or "REFUND_PENDING" or "REFUNDED")
            return Results.Ok(new { status = payment.Value.Status, payment_id = payment.Value.Id.ToString(CultureInfo.InvariantCulture) });
        if (payment.Value.Status != "PENDING") return Results.Conflict(new { error = "Payment is closed" });
        var evt = new ProviderEvent(Guid.NewGuid(), payment.Value.Id, $"mock-{payment.Value.Id}",
            payment.Value.Amount, "VND", "SUCCEEDED");
        return await ApplyEvent(db, evt, "MOCK_HOSTED");
    }

    private static async Task<IResult> Webhook(HttpRequest request, NpgsqlDataSource db)
    {
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        if (!long.TryParse(request.Headers["x-mock-timestamp"], out var stamp)
            || stamp < now - 300 || stamp > now + 300)
            return Results.Unauthorized();
        using var memory = new MemoryStream();
        await request.Body.CopyToAsync(memory);
        if (memory.Length is < 2 or > 8192) return Results.BadRequest();
        var body = memory.ToArray();
        var signed = Encoding.UTF8.GetBytes(stamp.ToString(CultureInfo.InvariantCulture) + ".")
            .Concat(body).ToArray();
        var expected = HMACSHA256.HashData(Encoding.UTF8.GetBytes(Secret), signed);
        byte[] supplied;
        try { supplied = Convert.FromHexString(request.Headers["x-mock-signature"].ToString()); }
        catch (FormatException) { return Results.Unauthorized(); }
        if (!CryptographicOperations.FixedTimeEquals(expected, supplied)) return Results.Unauthorized();
        ProviderEvent? evt;
        try { evt = JsonSerializer.Deserialize<ProviderEvent>(body); }
        catch (JsonException) { return Results.BadRequest(); }
        return evt is null ? Results.BadRequest() : await ApplyEvent(db, evt, "MOCK_HOSTED");
    }

    private static async Task<IResult> StripeWebhook(HttpRequest request, NpgsqlDataSource db, StripeTestProvider stripe)
    {
        if (!stripe.Enabled) return Results.NotFound();
        if (request.ContentLength is > 65536) return Results.StatusCode(413);
        using var memory = new MemoryStream();
        await request.Body.CopyToAsync(memory, request.HttpContext.RequestAborted);
        if (memory.Length is < 2 or > 65536) return Results.BadRequest();
        var raw = Encoding.UTF8.GetString(memory.ToArray());
        if (!stripe.VerifyWebhook(raw, request.Headers["Stripe-Signature"].ToString())) return Results.Unauthorized();

        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            if (!root.TryGetProperty("livemode", out var live) || live.ValueKind != JsonValueKind.False
                || !root.TryGetProperty("id", out var eventId) || eventId.GetString() is not { Length: > 3 } providerId
                || !root.TryGetProperty("type", out var type)) return Results.BadRequest();
            var eventType = type.GetString();
            var status = eventType switch
            {
                "checkout.session.completed" or "checkout.session.async_payment_succeeded" => "SUCCEEDED",
                "checkout.session.async_payment_failed" or "checkout.session.expired" => "FAILED",
                _ => null
            };
            if (status is null) return Results.Ok(new { ignored = true });
            var session = root.GetProperty("data").GetProperty("object");
            var sessionId = session.GetProperty("id").GetString();
            if (sessionId is null || !sessionId.StartsWith("cs_test_", StringComparison.Ordinal)) return Results.BadRequest();
            if (eventType == "checkout.session.completed"
                && session.GetProperty("payment_status").GetString() != "paid")
                return Results.Ok(new { pending = true });
            var currency = session.GetProperty("currency").GetString();
            var amount = session.GetProperty("amount_total").GetInt64();
            var bookingRef = session.GetProperty("client_reference_id").GetString();
            var metadata = session.GetProperty("metadata");
            if (!long.TryParse(metadata.GetProperty("payment_id").GetString(), out var paymentId)
                || !long.TryParse(metadata.GetProperty("booking_id").GetString(), out var bookingId)
                || bookingId.ToString(CultureInfo.InvariantCulture) != bookingRef
                || !string.Equals(currency, "vnd", StringComparison.OrdinalIgnoreCase)) return Results.BadRequest();
            await using var command = db.CreateCommand("SELECT booking_id,amount FROM payments WHERE id=@id AND stripe_session_id=@session AND method='STRIPE_TEST'");
            command.Parameters.AddWithValue("id", paymentId);
            command.Parameters.AddWithValue("session", sessionId);
            await using var reader = await command.ExecuteReaderAsync();
            if (!await reader.ReadAsync()) return Results.StatusCode(503); // Session write may still be in flight; Stripe retries.
            var storedBooking = reader.GetInt64(0);
            var storedAmount = reader.GetDecimal(1);
            if (storedBooking != bookingId || storedAmount != amount) return Results.Conflict();
            var eventGuid = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(providerId)).AsSpan(0, 16));
            return await ApplyEvent(db, new ProviderEvent(eventGuid, paymentId, sessionId, amount, "VND", status), "STRIPE_TEST");
        }
        catch (JsonException) { return Results.BadRequest(); }
        catch (KeyNotFoundException) { return Results.BadRequest(); }
        catch (InvalidOperationException) { return Results.BadRequest(); }
        catch (FormatException) { return Results.BadRequest(); }
    }

    private static async Task<IResult> ApplyEvent(NpgsqlDataSource db, ProviderEvent evt, string expectedMethod)
    {
        if (evt.Id == Guid.Empty || evt.PaymentId < 1 || string.IsNullOrWhiteSpace(evt.TransactionRef)
            || evt.TransactionRef.Length > 200 || evt.Status is not ("SUCCEEDED" or "FAILED")
            || evt.Currency != "VND" || evt.AmountVnd <= 0) return Results.BadRequest();
        await using var connection = await db.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var select = new NpgsqlCommand("SELECT booking_id,amount,status,transaction_ref,method FROM payments WHERE id=@id FOR UPDATE", connection, transaction);
        select.Parameters.AddWithValue("id", evt.PaymentId);
        await using var reader = await select.ExecuteReaderAsync();
        if (!await reader.ReadAsync()) return Results.NotFound();
        var bookingId = reader.GetInt64(0);
        var amount = reader.GetDecimal(1);
        var current = reader.GetString(2);
        var currentRef = reader.IsDBNull(3) ? null : reader.GetString(3);
        var method = reader.GetString(4);
        await reader.DisposeAsync();
        if (method != expectedMethod || amount != evt.AmountVnd || currentRef is not null && currentRef != evt.TransactionRef)
            return Results.Conflict(new { error = "Payment amount or transaction mismatch" });
        await using var eventInsert = new NpgsqlCommand("""
            INSERT INTO provider_events(id,payment_id,transaction_ref,status,amount,currency)
            VALUES (@id,@payment,@reference,@status,@amount,@currency)
            ON CONFLICT DO NOTHING RETURNING id
            """, connection, transaction);
        eventInsert.Parameters.AddWithValue("id", evt.Id);
        eventInsert.Parameters.AddWithValue("payment", evt.PaymentId);
        eventInsert.Parameters.AddWithValue("reference", evt.TransactionRef);
        eventInsert.Parameters.AddWithValue("status", evt.Status);
        eventInsert.Parameters.AddWithValue("amount", evt.AmountVnd);
        eventInsert.Parameters.AddWithValue("currency", evt.Currency);
        var inserted = await eventInsert.ExecuteScalarAsync();
        if (inserted is null)
        {
            await using var prior = new NpgsqlCommand("""
                SELECT payment_id,transaction_ref,status,amount,currency FROM provider_events
                WHERE id=@id OR (transaction_ref=@reference AND status=@status)
                ORDER BY CASE WHEN id=@id THEN 0 ELSE 1 END LIMIT 1
                """, connection, transaction);
            prior.Parameters.AddWithValue("id", evt.Id);
            prior.Parameters.AddWithValue("reference", evt.TransactionRef);
            prior.Parameters.AddWithValue("status", evt.Status);
            await using var previous = await prior.ExecuteReaderAsync();
            if (!await previous.ReadAsync() || previous.GetInt64(0) != evt.PaymentId
                || previous.GetString(1) != evt.TransactionRef || previous.GetString(2) != evt.Status
                || previous.GetDecimal(3) != evt.AmountVnd || previous.GetString(4) != evt.Currency)
                return Results.Conflict(new { error = "Provider event identity reused with different data" });
            await previous.DisposeAsync();
            await transaction.CommitAsync();
            return Results.Ok(new { accepted = true, duplicate = true });
        }
        if (current == "PENDING" || current == "FAILED" && evt.Status == "SUCCEEDED")
        {
            await using var update = new NpgsqlCommand("""
                UPDATE payments SET status=@status,transaction_ref=@reference,paid_at=CASE WHEN @status='SUCCEEDED' THEN now() ELSE NULL END
                WHERE id=@id RETURNING id,booking_id,actor_id,amount,currency,status,transaction_ref,paid_at
                """, connection, transaction);
            update.Parameters.AddWithValue("id", evt.PaymentId);
            update.Parameters.AddWithValue("status", evt.Status);
            update.Parameters.AddWithValue("reference", evt.TransactionRef);
            var rows = await ApiHost.ReadRows(update);
            await OutboxInfrastructure.EnqueueAsync(connection, transaction, "payment",
                evt.Status == "SUCCEEDED" ? "payment.succeeded" : "payment.failed", evt.PaymentId, rows[0]);
        }
        await transaction.CommitAsync();
        return Results.Ok(new { accepted = true, booking_id = bookingId.ToString(CultureInfo.InvariantCulture) });
    }

    private static async Task<IResult> Refund(HttpRequest request, RefundRequest input, NpgsqlDataSource db, StripeTestProvider stripe)
    {
        if (!ApiHost.Authorized(request)) return Results.Unauthorized();
        if (input.PaymentId < 1 || input.BookingId < 1 || input.OperationId == Guid.Empty
            || string.IsNullOrWhiteSpace(input.Reason) || input.Reason.Length > 200) return Results.BadRequest();
        await using var connection = await db.OpenConnectionAsync();
        await using var transaction = await connection.BeginTransactionAsync();
        await using var select = new NpgsqlCommand("SELECT booking_id,amount,status,method,stripe_session_id FROM payments WHERE id=@id FOR UPDATE", connection, transaction);
        select.Parameters.AddWithValue("id", input.PaymentId);
        await using var reader = await select.ExecuteReaderAsync();
        if (!await reader.ReadAsync()) return Results.NotFound();
        var bookingId = reader.GetInt64(0);
        var amount = reader.GetDecimal(1);
        var status = reader.GetString(2);
        var method = reader.GetString(3);
        var stripeSession = reader.IsDBNull(4) ? null : reader.GetString(4);
        await reader.DisposeAsync();
        if (bookingId != input.BookingId) return Results.Conflict();
        if (status is not ("SUCCEEDED" or "REFUND_PENDING" or "REFUNDED")) return Results.Conflict();
        var refundAmount = input.AmountVnd ?? amount;
        if (refundAmount <= 0 || refundAmount > amount || refundAmount != decimal.Truncate(refundAmount)) return Results.BadRequest();
        if (status == "REFUNDED")
        {
            await using var previous = new NpgsqlCommand("SELECT amount FROM refunds WHERE payment_id=@payment AND status='SUCCEEDED' ORDER BY id DESC LIMIT 1", connection, transaction);
            previous.Parameters.AddWithValue("payment", input.PaymentId);
            await using var prior = await previous.ExecuteReaderAsync();
            return await prior.ReadAsync() && prior.GetDecimal(0) == refundAmount
                ? Results.Ok(new { status = "REFUNDED", refunded_amount_vnd = refundAmount }) : Results.Conflict();
        }
        if (method == "STRIPE_TEST")
        {
            if (stripeSession is null || !stripe.Enabled) return Results.StatusCode(503);
            try
            {
                if (!await stripe.RefundAsync(stripeSession, input.OperationId, (long)refundAmount, request.HttpContext.RequestAborted))
                    return Results.StatusCode(503);
            }
            catch (StripeException) { return Results.StatusCode(503); }
            catch (InvalidOperationException) { return Results.StatusCode(503); }
            catch (HttpRequestException) { return Results.StatusCode(503); }
        }
        await using var insert = new NpgsqlCommand("""
            INSERT INTO refunds(payment_id,amount,reason,status,operation_id)
            VALUES (@payment,@amount,@reason,'SUCCEEDED',@operation)
            ON CONFLICT DO NOTHING
            """, connection, transaction);
        insert.Parameters.AddWithValue("payment", input.PaymentId);
        insert.Parameters.AddWithValue("amount", refundAmount);
        insert.Parameters.AddWithValue("reason", input.Reason);
        insert.Parameters.AddWithValue("operation", input.OperationId);
        if (await insert.ExecuteNonQueryAsync() > 0)
        {
            await using var update = new NpgsqlCommand("UPDATE payments SET status='REFUNDED' WHERE id=@id RETURNING id,booking_id,actor_id,amount,currency,status,transaction_ref,paid_at", connection, transaction);
            update.Parameters.AddWithValue("id", input.PaymentId);
            var rows = await ApiHost.ReadRows(update);
            rows[0]["refunded_amount"] = refundAmount;
            await OutboxInfrastructure.EnqueueAsync(connection, transaction, "payment", "payment.refunded", input.PaymentId, rows[0]);
        }
        await transaction.CommitAsync();
        return Results.Ok(new { status = "REFUNDED", refunded_amount_vnd = refundAmount });
    }

    private static async Task<IResult> GetPayment(HttpRequest request, long id, NpgsqlDataSource db, IHttpClientFactory clients)
    {
        if (!long.TryParse(request.HttpContext.User.FindFirstValue("sub"), out var actor)) return Results.Challenge();
        if (!await ServiceSessionValidation.IsActiveAsync(request, clients)) return Results.Challenge();
        await using var command = db.CreateCommand("SELECT id,booking_id,actor_id,amount,currency,status,paid_at FROM payments WHERE id=@id");
        command.Parameters.AddWithValue("id", id);
        var rows = await ApiHost.ReadRows(command);
        if (rows.Count == 0) return Results.NotFound();
        if (!long.TryParse(rows[0]["actor_id"]?.ToString(), out var owner) || owner != actor) return Results.Forbid();
        rows[0].Remove("actor_id");
        return Results.Ok(rows[0]);
    }

    private static async Task<(long Id, long BookingId, decimal Amount, DateTime Expires, string Status, string Method)?> LookupToken(NpgsqlDataSource db, string token)
    {
        if (token.Length != 64 || !token.All(Uri.IsHexDigit)) return null;
        await using var command = db.CreateCommand("SELECT id,booking_id,amount,checkout_expires_at,status,method FROM payments WHERE checkout_token_hash=@hash");
        command.Parameters.AddWithValue("hash", Sha(token));
        await using var reader = await command.ExecuteReaderAsync();
        return await reader.ReadAsync() ? (reader.GetInt64(0), reader.GetInt64(1), reader.GetDecimal(2), reader.GetDateTime(3), reader.GetString(4), reader.GetString(5)) : null;
    }

    private static string Token(long bookingId) => Convert.ToHexString(HMACSHA256.HashData(
        Encoding.UTF8.GetBytes(Secret), Encoding.UTF8.GetBytes($"checkout:{bookingId}"))).ToLowerInvariant();
    private static string Sha(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}
