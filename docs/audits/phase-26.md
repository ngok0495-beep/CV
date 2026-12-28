# Phase 26 — Trip search and booking admission

Date: 2026-12-28. Scope: local web demo. No production deployment or data-volume changes.

## Delivered

- Trip search now interprets the selected calendar day in Vietnam time (UTC+7). The featured-route picker and minimum date use the same day boundary, including departures that fall on the previous UTC date.
- Public trip search, featured routes, and seat-map access exclude departures within the 40-minute hold window. The legacy Auth search applies the same cutoff. This aligns search results with the current Trip hold rule, including employee bookings.
- Booking serializes creates per customer with a PostgreSQL transaction advisory lock and allows at most three active `PENDING_HOLD` or unexpired `AWAITING_PAYMENT` bookings. Idempotency replay remains before the quota check, so repeating the same request returns its original booking.
- The Phase 14 20-seat load fixture now creates 20 synthetic customers instead of placing 20 active holds under one customer. The first CI run after the quota change correctly rejected 17 of the old fixture's 20 requests.
- The revised CI fixture reserves three extra seats and checks that a single customer can create two more holds after their first hold, while a fourth active booking is rejected with 409.
- The 40-minute duration remains because the current Stripe Checkout integration requires a longer session. Moving to a 10-minute hold requires a separate checkout/expiry design.

## Verification

- `dotnet test BusBooking.sln --no-restore`: 7 passed, including a UTC-to-Vietnam day boundary regression test.
- Angular headless tests using Edge: 12 passed, including a featured-route date regression test.
- `npm run build`: passed in Phase 25. `git diff --check`: passed.

## Local runtime limit

Docker Desktop was unavailable, so database-backed quota concurrency and live search could not be run against the demo stack. These changes are compiled and covered at the date boundary, but still need an end-to-end check when Docker starts.

[CI run 52249096326](https://github.com/ngok0495-beep/CV/actions/runs/52249096326) subsequently passed the disposable Compose trip/search tests, 20 distinct customer holds under load, and the direct quota check: three active bookings accepted for one customer, fourth rejected.

## Next work

The cancellation/refund flow, ticket void and sold-seat release, assignment-gated sale, reassignment, customer history and notifications, and remaining Admin UI from the earlier audit are not covered in this phase.
