# Phase 32 — Admin trip cancellation and bulk refunds

Date: 2026-12-29. Scope: Trip, Booking, Gateway and Admin web.

## Delivered

- Admin can cancel a future scheduled or boarding trip with a reason. Trip changes to `CANCELLED`, releases active seat holds and clears its seat inventory in one transaction, then emits `trip.cancelled`.
- Booking consumes that event. Confirmed bookings move to `REFUND_PENDING` with one full refund request each; unpaid bookings are cancelled. The existing refund worker retries each paid refund, and reconciliation voids tickets when complete.
- Seat commit now locks and checks the trip before confirming a hold, preventing a payment reconciliation race from confirming a booking after trip cancellation.
- Admin dashboard exposes trip cancellation and its reason field.

## Verification

- `dotnet build BusBooking.sln --no-restore -v:q`: passed, 0 warnings.
- `npm run build`: passed.
- No production deployment.

## Next phase

Require a valid accepted driver assignment before opening sales, and support driver reassignment.
