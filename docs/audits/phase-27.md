# Phase 27 — Refunded booking reconciliation

Date: 2026-12-28. Scope: local web demo. No production deployment or data-volume changes.

## Delivered

- A `payment.refunded` event now moves a `CONFIRMED` booking to `REFUNDED` and emits `booking.refunded`. An unpaid hold that is refunded is released immediately when possible.
- Ticket consumes the refund event, records a booking tombstone, and voids tickets. Both confirmed and refunded event handlers take the same per-booking database advisory lock, so a delayed `booking.confirmed` event cannot recreate a ticket after the refund tombstone.
- Trip now records `booking_id` on a committed seat and backfills existing committed holds. The refund event only releases a `BOOKED` seat owned by the refunded booking while the trip is still scheduled and upcoming. A delayed or duplicate event cannot release another customer's seat.
- The demo outbox sends `booking.refunded` to Trip over the existing internal event endpoint and to Ticket through RabbitMQ, with HTTP dual delivery and inbox deduplication.
- CI now includes an idempotent mock refund of a confirmed synthetic booking and waits for Booking `REFUNDED`, Ticket `VOIDED`, and the original Trip seat `AVAILABLE` with no booking owner.

## Verification

- `dotnet build BusBooking.sln --no-restore`: 0 warnings, 0 errors.
- `dotnet test BusBooking.sln --no-restore`: 7 passed.
- `docker compose --env-file .env.demo -f compose.demo.yml config --quiet`: passed.
- `git diff --check`: passed.

## Runtime limit

Docker Desktop was unavailable, so the additive Trip schema migration and end-to-end refund event delivery could not be exercised on the demo stack. Do not treat this as verified payment behavior until a sandbox payment and refund have been run locally.

[CI run 52249096326](https://github.com/ngok0495-beep/CV/actions/runs/52249096326) subsequently verified the schema migration on a disposable PostgreSQL volume and a synthetic confirmed mock payment refund. The idempotent refund converged to Booking `REFUNDED`, Ticket `VOIDED`, and the original Trip seat `AVAILABLE` without a booking owner. Stripe-hosted test refund remains unverified without a test key.

## Next work

Customer-initiated cancellation with fee policy, employee approval/rejection, admin trip cancellation and mass refund, and full customer/Admin web workflows remain separate work.
