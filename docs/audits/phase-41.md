# Phase 41 — Trip backfill startup and polling

Date: 2026-12-31. Scope: Trip service database migration and legacy trip backfill worker.

## Changes

- The legacy booked-seat ownership repair is marked as schema version 3 after it succeeds. Subsequent Trip service starts skip this one-time data update; the marker and update share the schema transaction.
- Added a partial index on trip IDs whose origin snapshot is missing. The background backfill worker can find legacy trips without scanning the full trip history every 15 seconds.

## Verification

- Saved a local Trip database backup before applying the migration.
- `dotnet build BusBooking.sln --no-restore -v:q`: passed, 0 warnings and 0 errors.
- `dotnet test BusBooking.sln --no-build -v:q`: 9 passed.
- Rebuilt Trip in local Docker. Schema versions 1, 2 and 3 were present and the service started successfully.
- PostgreSQL `EXPLAIN (ANALYZE, BUFFERS)` on 4,113 synthetic trips: the idle backfill lookup used 1 shared buffer with the new index versus 105 before. Local execution times were approximately 0.04 ms and 1.02 ms, respectively; these small demo measurements are illustrative.
- No production deployment.

The first CI run for this commit stopped at the Angular dependency audit because `@microsoft/signalr`'s locked `ws` version gained a high-severity advisory. Backend and Angular tests had passed. Phase 42 updates the lockfile to the patched `ws` version and reruns CI.
