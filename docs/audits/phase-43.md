# Phase 43 — Trip discovery UI, PostgreSQL and Redis

Date: 2026-12-31. Scope: local web demo and Trip service. No production deployment.

## Delivered

- Added a short 15-second Redis cache for public `/trips/locations` route suggestions. A cache miss reads PostgreSQL; Redis errors fall back to PostgreSQL. Search results and seat availability continue to read PostgreSQL live, so the cache cannot sell a stale seat.
- Added a partial covering index for scheduled trips with city snapshots, ordered by departure. It supports the route discovery filter as the dataset grows. Both fresh database bootstrap and existing database startup schema paths include the index.
- The search page now shows accessible loading placeholders while the request is pending, and respects reduced-motion settings. The existing latest-request-wins behavior remains intact.

## Verification

- `dotnet build BusBooking.sln --no-restore -v:q`: 0 warnings, 0 errors.
- `dotnet test BusBooking.sln --no-build -v:q`: 9 passed.
- Angular production build passed; 18 Angular headless tests passed in Edge, including the loading state and out-of-order search response behavior.
- Rebuilt the local Trip and Nginx containers. `http://127.0.0.1:8080/` returned HTTP 200; route discovery returned 26 routes and a sample live search returned one trip. Two route responses matched, and Redis showed `trip:locations:v1` with a 15-second TTL.
- On the 4,113-trip demo database, PostgreSQL chose a sequential scan for route discovery and completed the sample query in about 2.9 ms. The new index is retained for larger datasets; no speedup is claimed at the current size.

PostgreSQL remains the authoritative database for service data. Redis is used for short-lived route discovery cache and seat reservation locks; RabbitMQ carries service events.
