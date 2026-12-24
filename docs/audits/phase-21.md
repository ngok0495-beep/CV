# Phase 21 audit: booking checkout handoff

Updated: 2026-12-24. Scope: local desktop booking web and existing mock payment sandbox. No external deployment or personal-data migration.

## Changes and acceptance

- Renamed the seat action to **Đặt ghế**. It creates an idempotent Booking hold and opens checkout in the same tab. The checkout URL is restricted to the local sandbox or Stripe's hosted checkout domain before navigation.
- The local sandbox checkout has a clear confirmation action and redirects back to the booking page. The existing JSON confirmation endpoint remains available for integration clients.
- On return, Angular checks the owned Booking record; it displays confirmed seats and amount only when the backend reports `CONFIRMED`. While the hold remains payable it can reopen checkout. If Payment reports success before Booking finishes committing the hold, the page says confirmation is still in progress.
- Nginx redacts the checkout capability token in access logs.
- The existing Trip/Booking/Payment saga remains the source of truth: Trip marks seats `HELD`, then `BOOKED` only after payment succeeds and Booking commits the hold; an unpaid hold expires after 10 minutes.

## Verification

- [x] `.NET 10` solution build passed with zero warnings and errors; architecture tests passed 4/4.
- [x] Angular production build passed; 8 browser tests passed, including redirect handoff, confirmed return display and unpaid hold retry.
- [x] Local Compose rebuilt Payment, Gateway and Nginx without deleting volumes. `http://127.0.0.1:8080/` returned HTTP 200 and Nginx configuration validated.
- [x] Synthetic Phase 4 flow passed twice locally, including the updated assertion that Trip persisted the paid seat as `BOOKED`. Booking `CONFIRMED` and Payment `SUCCEEDED` were observed; a second unpaid synthetic seat remained `HELD`.
- [x] Local Nginx access log replaced a checkout token with `/sandbox/checkout/[redacted]`.
- [x] [CI run 51513201226](https://github.com/ngok0495-beep/CV/actions/runs/51513201226) passed the full .NET 10, Angular and Compose integration regression on source commit `15cca6a`, including the updated Phase 4 seat-state and redirect assertions.

## Limit

This checkout is the project's mock hosted sandbox and does not collect card details or real money. Stripe and VNPay are not configured in `.env.demo`; their test APIs require provider credentials and a reachable webhook receiver. The 10-minute seat hold is finite, so a payment arriving after expiration follows the existing refund path instead of confirming an unavailable seat.
