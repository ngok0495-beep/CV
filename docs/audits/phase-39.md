# Phase 39 — Batch seat creation for new trips

Date: 2026-12-29. Scope: Trip service.

## Change

- New trip creation inserts all seat rows with one parameterized PostgreSQL `INSERT ... SELECT FROM unnest(...)` statement. A 20-seat vehicle now needs one seat insert command instead of 20. Trip and seat rows remain in the same transaction, so a failed seat insert rolls back the trip.
- Existing checks for a complete seat layout and unique seat codes still run before the transaction. API response and seat prices are unchanged.

## Verification

- `dotnet build BusBooking.sln --no-restore -v:q`: passed, 0 warnings and 0 errors.
- `dotnet test BusBooking.sln --no-build -v:q`: 9 passed.
- `node scripts/check-dotnet10.mjs`: 23 projects and 20 Dockerfiles verified against .NET 10.
- Rebuilt `trip-api` in the local Docker demo. Created a synthetic trip with a 20-seat vehicle through the Admin API; PostgreSQL contained exactly 20 distinct seat codes, all at the expected price and `AVAILABLE` state.
- No production deployment.
