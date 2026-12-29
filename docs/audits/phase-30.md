# Phase 30 — Customer cancellation and fee-aware refund

Date: 2026-12-29. Scope: customer web, Booking, Payment, Reporting. No production deployment or personal data changes.

## Delivered

- Customers can request a cancellation quote for their own paid, confirmed booking. Cancellation is free at least 24 hours before departure, costs 10% from 2 to 24 hours, and closes within 2 hours or after check-in. The server recalculates the quote on submission and rejects a changed fee.
- A confirmed booking moves atomically to `REFUND_PENDING` with one durable refund request. A worker retries the existing Payment refund endpoint with a stable operation ID. Payment supports a specified VND refund amount, including Stripe test mode. The existing `payment.refunded` reconciliation moves the booking to `REFUNDED`, voids its tickets, and releases booked seats.
- Reporting stores the actual refunded amount, so revenue and reconciliation retain the cancellation fee. Legacy full-refund events remain readable during replay.
- The customer booking history has a fee preview and explicit cancellation confirmation.

## Verification

- `dotnet build BusBooking.sln --no-restore -v:q`: passed, 0 warnings.
- `dotnet test tests/Architecture.Tests/Architecture.Tests.csproj --no-restore -v:q`: 9 passed, including the new 24-hour and 2-hour policy boundary test.
- `npm run build`: passed.
- Angular headless tests using Edge as Chrome binary: 14 passed.

## Next phase

Review and decide employee cancellation requests, then connect approvals to refund processing.
