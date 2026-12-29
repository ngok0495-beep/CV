# Phase 40 — Booking hold throughput and retry polling

Date: 2026-12-30. Scope: Trip seat holds, Booking items and Booking reconciliation.

## Changes

- Seat hold creation inserts all requested hold items in one parameterized PostgreSQL statement. Booking confirmation likewise inserts all passenger and seat items in one statement. A four-seat booking now uses one item insert per service instead of four; both inserts remain inside their existing transactions.
- The five-second hold reconciler now reads pending holds through a partial index on `(next_retry_at, booking_id)` and processes due retries in that order.
- Added a partial index for bookings awaiting payment. The same reconciler can find expiring holds without scanning all historical bookings.

## Verification

- PostgreSQL `EXPLAIN (ANALYZE, BUFFERS)` on local synthetic data: the pending retry query used 1 shared buffer versus 78 before the index; the awaiting-payment query used 4 versus 38. Local execution times were approximately 0.05 ms versus 0.35 ms and 0.13 ms versus 0.29 ms, respectively. These small demo measurements are illustrative.
- Rebuilt Trip and Booking in local Docker. `node scripts/integration-phase40.mjs` passed a four-seat hold, sandbox payment, confirmation, refund and seat release. The databases contained exactly four distinct hold items and four distinct booking items with the expected total.
- `dotnet build BusBooking.sln --no-restore -v:q`: passed, 0 warnings and 0 errors.
- `dotnet test BusBooking.sln --no-build -v:q`: 9 passed.
- `node scripts/check-dotnet10.mjs`: 23 projects and 20 Dockerfiles verified against .NET 10.
- No production deployment.

The local integration script uses ignored synthetic credentials in `scripts/.role-demo-credentials.json`.

## CI date-fixture correction

The first CI run after this phase exposed a time-dependent Phase 2 test failure: its trip-search request used the UTC calendar date of a departure, while the API correctly searches by Vietnam calendar date. Updated the fixture to derive the Vietnam date and added a UTC 17:30 boundary assertion. The seat-insert and Booking changes had already passed local integration; CI is rerun with the corrected fixture.
