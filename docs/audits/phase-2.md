# Phase 2 audit (accepted)

The user approved Phase 2 after Phase 1 CI succeeded. Phase 2 covers Catalog and Trip only: search, server-owned price, seat snapshot, migration and Trip-to-Catalog gRPC. Phase 3 Booking/seat holds has not started.

## Planned changes and acceptance

| Area | Files / dependency / migration | Acceptance evidence required |
| --- | --- | --- |
| Catalog | `catalog/db/catalog.schema.sql`, migration and gRPC service, Catalog admin endpoints; existing .NET 10/Npgsql/gRPC packages only. Add route/bus version and route active state without deleting existing rows. | Route/bus snapshots from real Catalog data, version changes after update, Admin write and User denial. |
| Trip | `trip/db/trip.schema.sql`, migration, Trip admin create/search/seat endpoints, existing gRPC client. Add nullable snapshot columns for historical rows, indexed search, and backfill without changing existing seat states. | Admin creates trip; arrival and seat prices are server-calculated; seat list is copied from Catalog; old trip data remains; search returns correct city/date/availability. |
| Boundary | `contracts/grpc/catalog/v1/route_query.proto`, Gateway/Nginx allowlists, OpenAPI, Compose, integration tests and CI. | Private gRPC only, public REST through Gateway, unauthorized write denied, build/unit/integration/smoke and CI green. |

Before changing either database, `pg_dump -Fc` backups were saved under ignored `.repo-git/backups/`: `phase2-catalog-before.dump` (33,737 bytes) and `phase2-trip-before.dump` (20,938 bytes). `pg_restore -l` read both. No existing database or volume was deleted.

## Current checklist

- [x] Phase 1 code CI passed: [run 47331825930](https://github.com/ngok0495-beep/CV/actions/runs/47331825930).
- [x] Catalog and Trip source/schema/contract inventoried; backups created before migration.
- [x] Catalog versioned snapshots and Admin writes: local `integration-phase2.mjs` created operator/stations/route; route version changed 1→2 on PATCH; User writes returned 403; private Trip→Catalog gRPC served the snapshot and Gateway rejected the internal RPC path (404).
- [x] Trip creation/search: local test created trips from real Catalog route/bus/2-seat template, including trip 7 after the repeatable-read bus snapshot fix. Arrival = departure + 150 minutes; both seat prices = server supplied 200000 VND; search by city/date returned the trip with 2 seats; 3-passenger search returned empty. After route duration changed to 180 minutes, existing trip retained duration 150 and route version 1. Same-bus overlapping create returned 409 via PostgreSQL exclusion constraint. Legacy internal Trip writes are disabled in demo Compose.
- [x] Existing-volume migration: Catalog/Trip rebuilt on the running 13-container Compose stack with volumes retained. `trips_bus_schedule_no_overlap` constraint exists. A historical-style row inserted without snapshot (trip 3) acquired origin/destination, route/bus version and `snapshot_at` through the Trip worker within 20 seconds. No pre-existing row or seat state was removed.
- [x] Local regression: `dotnet build BusBooking.sln --no-restore` succeeded with 0 warnings/errors; `dotnet test BusBooking.sln --no-restore` passed 4 Architecture tests; Phase 0, Phase 1 and Phase 2 container integration scripts passed; `compose.demo.yml config -q` passed; Catalog, Trip and Gateway were rebuilt and started. OpenAPI JSON parsed.
- [x] Commit `319dff3` on `phase2/catalog-trip` passed [GitHub Actions run 47336494725](https://github.com/ngok0495-beep/CV/actions/runs/47336494725) on 2026-12-04. The successful job covered .NET restore/build/unit tests, Gateway/proto build, NuGet advisory check, Angular build/test/npm audit, Compose validation and smoke, Phase 0/1/2 integrations, historical Trip snapshot backfill, and MassTransit v8 with PostgreSQL/RabbitMQ.

Phase 2 acceptance criteria are met on the branch above. The GitHub runner reported a non-blocking Node.js 20 deprecation annotation for `actions/checkout@v4`, `actions/setup-dotnet@v4` and `actions/setup-node@v4`; the job completed successfully. The local demo stack and its volumes remain in place. Do not move to Phase 3 without user confirmation.
