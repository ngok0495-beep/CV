using Stripe;
using Stripe.Checkout;

public sealed class StripeTestProvider
{
    private readonly StripeClient? client;
    private readonly string webhookSecret;
    private readonly string returnBase = "";

    public bool Enabled { get; }

    public StripeTestProvider()
    {
        var key = Environment.GetEnvironmentVariable("STRIPE_TEST_SECRET_KEY")?.Trim() ?? "";
        webhookSecret = Environment.GetEnvironmentVariable("STRIPE_TEST_WEBHOOK_SECRET")?.Trim() ?? "";
        var suppliedBase = Environment.GetEnvironmentVariable("STRIPE_RETURN_BASE_URL")?.Trim() ?? "";
        if (key.Length == 0 && webhookSecret.Length == 0) return;
        if (!key.StartsWith("sk_test_", StringComparison.Ordinal) || !webhookSecret.StartsWith("whsec_", StringComparison.Ordinal)
            || !Uri.TryCreate(suppliedBase, UriKind.Absolute, out var uri)
            || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.AbsolutePath != "/"
            || (uri.Scheme != Uri.UriSchemeHttps && !(uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
            throw new InvalidOperationException("Stripe test mode requires sk_test_, whsec_ and an HTTPS or local return base URL");
        client = new StripeClient(key);
        returnBase = uri.GetLeftPart(UriPartial.Authority);
        Enabled = true;
    }

    public async Task<Session> CreateSessionAsync(long paymentId, long bookingId, decimal amountVnd, DateTime holdExpiresAt,
        CancellationToken cancellationToken)
    {
        if (!Enabled || client is null) throw new InvalidOperationException("Stripe test mode is not configured");
        var checkoutExpires = holdExpiresAt.AddMinutes(-5);
        if (checkoutExpires <= DateTime.UtcNow.AddMinutes(30))
            throw new InvalidOperationException("Seat hold is too close to expiry for Stripe Checkout");
        var options = new SessionCreateOptions
        {
            Mode = "payment",
            ClientReferenceId = bookingId.ToString(System.Globalization.CultureInfo.InvariantCulture),
            Metadata = new Dictionary<string, string>
            {
                ["payment_id"] = paymentId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["booking_id"] = bookingId.ToString(System.Globalization.CultureInfo.InvariantCulture)
            },
            SuccessUrl = $"{returnBase}/?booking_id={bookingId}&payment=return",
            CancelUrl = $"{returnBase}/?booking_id={bookingId}&payment=cancel",
            ExpiresAt = checkoutExpires,
            LineItems = [new SessionLineItemOptions
            {
                Quantity = 1,
                PriceData = new SessionLineItemPriceDataOptions
                {
                    Currency = "vnd",
                    UnitAmount = decimal.ToInt64(amountVnd),
                    ProductData = new SessionLineItemPriceDataProductDataOptions { Name = $"BusBooking demo booking #{bookingId}" }
                }
            }]
        };
        var session = await new SessionService(client).CreateAsync(options,
            new RequestOptions { IdempotencyKey = $"busbooking-test-checkout-{bookingId}" }, cancellationToken);
        if (session.Livemode || session.AmountTotal != decimal.ToInt64(amountVnd)
            || !string.Equals(session.Currency, "vnd", StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(session.Id) || string.IsNullOrWhiteSpace(session.Url)
            || !Uri.TryCreate(session.Url, UriKind.Absolute, out var checkoutUrl)
            || checkoutUrl.Scheme != Uri.UriSchemeHttps || checkoutUrl.Host != "checkout.stripe.com")
            throw new InvalidOperationException("Stripe Checkout returned an invalid test session");
        return session;
    }

    public bool VerifyWebhook(string rawBody, string signature)
    {
        if (!Enabled) return false;
        try { EventUtility.ValidateSignature(rawBody, signature, webhookSecret); return true; }
        catch (StripeException) { return false; }
    }

    public async Task<bool> RefundAsync(string sessionId, Guid operationId, long amountVnd, CancellationToken cancellationToken)
    {
        if (!Enabled || client is null) throw new InvalidOperationException("Stripe test mode is not configured");
        var session = await new SessionService(client).GetAsync(sessionId, cancellationToken: cancellationToken);
        if (session.Livemode || string.IsNullOrWhiteSpace(session.PaymentIntentId))
            throw new InvalidOperationException("Stripe test payment intent is unavailable");
        var refund = await new RefundService(client).CreateAsync(
            new RefundCreateOptions { PaymentIntent = session.PaymentIntentId, Amount = amountVnd },
            new RequestOptions { IdempotencyKey = $"busbooking-test-refund-{operationId:D}" }, cancellationToken);
        if (refund.Status == "succeeded") return true;
        if (refund.Status != "pending") return false;
        var latest = await new RefundService(client).GetAsync(refund.Id, cancellationToken: cancellationToken);
        return latest.Status == "succeeded";
    }
}
