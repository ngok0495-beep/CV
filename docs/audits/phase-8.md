# Phase 8 audit (accepted)

Phase 7 source commit `2356a96` passed [CI run 47480609511](https://github.com/ngok0495-beep/CV/actions/runs/47480609511); audit acceptance commit `f7ecde1` is the Phase 8 branch base. Before Phase 8 changes, custom PostgreSQL archives of Trip, Fleet and Driver were copied to ignored `.repo-git/backups/phase8-{trip,fleet,driver}-before.dump` (32,087, 15,723 and 14,981 bytes). `pg_restore -l` read each archive inside PostgreSQL. No existing database or volume was removed.

## Scope and acceptance checklist

- [x] Dispatch owns a separate database, assignment state, history and active vehicle/driver reservations. Existing Trip and Fleet data remain intact.
- [x] Private gRPC contracts verify Trip, Fleet and Driver ownership, status and schedule before assignment; missing or unavailable dependencies fail closed.
- [x] Admin assignment requires a stable idempotency key; same request replays, changed payload conflicts. Different operators, expired licenses, disabled drivers and unavailable vehicles cannot be assigned.
- [x] PostgreSQL constraints prevent overlapping vehicle or driver reservations; 20 concurrent conflicting requests commit at most one valid assignment.
- [x] Driver sees only own assignments; Gateway exposes only approved authenticated routes and no private gRPC/eligibility endpoint.
- [x] Local restore/build/tests, Compose smoke, gRPC contract tests and Phase 0–7 regression pass.
- [x] GitHub Actions passes the full Phase 0–8 workflow, including concurrency and fault tests. Exact CI link is recorded before acceptance.

Phase 8 remains open. Phase 9 must wait for these criteria.

## Local evidence, 2026-12-05

- `.NET 10` solution build passed with 0 warnings/errors after adding Dispatch and two private gRPC contracts.
- Compose config passed. Dispatch DB and role were created with a random password in ignored `.env.demo`; all 18 containers were running. Existing volumes and databases remained intact.
- The first 20 request test exposed PostgreSQL connection exhaustion with default per-service pools. Compose now caps each pool at eight. A later run exposed a double-dispose/long-lived reader in Driver gRPC; the reader is now disposed once before the live Auth call.
- `scripts/integration-phase8.mjs` passed twice after the fixes: each run returned one 201 and nineteen 409 responses for 20 concurrent assignments. It also passed idempotent replay, changed-payload conflict, driver schedule overlap, expired license, other operator, disabled account, Fleet maintenance, Driver unavailability and current-operator visibility.
- `scripts/verify-dispatch-reservations.sql` passed locally: database exclusion rejected overlapping VEHICLE and DRIVER reservations. The test transaction rolled back; its fixture left zero rows.
- Initial [CI run 47482720419](https://github.com/ngok0495-beep/CV/actions/runs/47482720419) passed build, Compose smoke and Phase 0–2 regression, then Phase 3 same-key Booking replay failed with pool exhaustion. Local reproduction found a Booking replay path that held its DB connection while opening another to render the saved response. The replay now reads the prior key on the existing connection and renders only after releasing it. Local `integration-phase3.mjs` then passed the 20 same-key requests and 100-request seat race with the eight-connection pool. This failed run is not acceptance evidence.
- `scripts/fault-phase8.mjs` passed locally after the final Driver changes: Driver gRPC outage produced 503 with no assignment; after restart the same key created one assignment and replay returned 200.
- Final local `dotnet test BusBooking.sln -c Release` passed Architecture.Tests 4/4; OpenAPI/Gateway JSON parse and Compose config passed. Compose reported 18 running containers.

## CI acceptance

Source commit `2d3dbcb` passed [GitHub Actions run 47483373707](https://github.com/ngok0495-beep/CV/actions/runs/47483373707): .NET restore/build/test, NuGet security scan, Angular build/test/audit, Compose smoke, Phase 0–7 regression, Phase 8 SQL exclusion and gRPC/20-way contention/fault recovery, and MassTransit compatibility. The prior failed run `47482720419` was superseded by the Booking connection fix; it is not acceptance evidence. Phase 8 criteria are satisfied. Phase 9 may start.
