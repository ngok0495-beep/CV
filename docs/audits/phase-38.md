# Phase 38 — Trip search query and web response ordering

Date: 2026-12-29. Scope: Trip search API and customer web search.

## Changes

- Search counts available seats once per eligible trip through a lateral aggregate. The assignment snapshot is joined before the seat aggregate, so trips without an accepted assignment can be eliminated before their seats are counted. The search response and passenger capacity filter still use the same seat count.
- Customer web cancels an older search request when another search starts and ignores its response if it arrives later. Search results retain the route, date and passenger count that produced them while the form is edited for the next search.

## Verification

- PostgreSQL `EXPLAIN (ANALYZE, BUFFERS)` on a local synthetic route with 38 candidate trips showed the old query performing 38 seat counts for filtering and one more for output. The revised join plan counted seats once for the one assigned trip. Warm execution times in this small demo sample were about 0.62 ms and 0.26 ms, respectively; they are illustrative, not a production benchmark.
- Rebuilt the local Docker demo and called `/trips/search` through Nginx. The returned available-seat count matched `/trips/{id}/seats`.
- `dotnet build BusBooking.sln --no-restore -v:q`: passed, 0 warnings.
- `dotnet test BusBooking.sln --no-build -v:q`: 9 passed.
- `node scripts/check-dotnet10.mjs`: 23 projects and 20 Dockerfiles verified against .NET 10.
- Angular production build passed. Angular headless tests: 16 passed, including out-of-order search responses.
- No production deployment.
