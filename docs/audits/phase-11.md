# Phase 11 audit (accepted)

Updated: 2026-12-10. Phase 10 was accepted by CI run 47508603083. The user resumed Phase 11 and specified fake GPS, a roughly three-second live update, Driver-only pause/resume and activity logs for all four roles.

## Scope, files, dependencies and migration

- Added `tracking/` service, schema and Dockerfile, included it in `BusBooking.sln`, Compose, PostgreSQL bootstrap, Gateway and Nginx. `tracking_db` is a separate logical database on the existing PostgreSQL server and volume. A guarded script creates its role/database for the existing demo volume; no old database or volume was deleted.
- Extended Trip gRPC snapshot with route ID and city names. Trip publishes departure/completion to RabbitMQ while preserving HTTP outbox delivery for existing consumers. Shared outbox migration adds `broker_delivered_at` and a one-time dual-transport cutover. Tracking uses MassTransit inbox, Trip gRPC recovery, Dispatch assignment scope, Ticket valid-ticket access, Auth live session and SignalR.
- Added Angular tracking views for Admin, User, Driver and Employee. Driver has the only pause/resume buttons; Admin sees a scoped action log. `@microsoft/signalr` was added to the lockfile. Google Routes is optional and unconfigured locally; fixed fake waypoints remain the default.
- Added `integration-phase11.mjs`, `latency-phase11.mjs` and `fault-phase11.mjs` to CI. Existing databases are left intact; local demo credentials and phase fixtures are in ignored files.

## Acceptance evidence

- [x] A departed Trip starts one session through Trip outbox → RabbitMQ → Tracking inbox. Replayed `trip.departed` five times after stop did not reopen it. Pre-departure start returned 409.
- [x] The worker advances ordered positions from the persisted checkpoint; pause held sequence stable for more than six seconds, resume advanced it and stop prevented resume. A separate restart test advanced from its saved checkpoint and `TripCompleted` stopped further ticks. Dispatch released its assignment after completion.
- [x] Admin, ticket-owning User, accepted Driver and same-operator Employee reached allowed API/hub routes. User without a ticket and Employee moved to another operator got 404. Unauthenticated access got 401. Only the assigned Driver could pause/resume; Admin and User got 403. Admin read log rows for ADMIN, DRIVER, EMPLOYEE and USER.
- [x] RabbitMQ outage test: Driver completed Trip while the broker was stopped. Trip kept the outbox event; after broker restart its HTTP and broker delivery timestamps were both set and Tracking contained one matching inbox row. The broker was restarted afterward.
- [x] Five consecutive SignalR updates through Gateway measured a maximum 32 ms delivery lag from committed `simulatedAt` and a maximum 3,040 ms tick gap. A separate first-ten-point PostgreSQL sample had nine intervals averaging 3.01 seconds, maximum 3.02 seconds. On 2026-12-10, five updates through Nginx and Gateway measured a maximum 24 ms delivery lag and a maximum 3,035 ms tick gap. These are local demo measurements, not a network-wide latency guarantee.
- [x] Local .NET 10 Docker solution build finished with zero warnings/errors; four architecture tests passed. Angular production build and Compose configuration passed. `integration-phase11.mjs` and `fault-phase11.mjs` passed on the local demo stack.
- [x] Cross-phase .NET verification on 2026-12-10: 21 C# projects target `net10.0`; 18 .NET Dockerfiles use SDK `10.0.405` and runtime `10.0.16`; `global.json` and CI use SDK `10.0.405`. The new `scripts/check-dotnet10.mjs` gate passes. The full solution, Gateway and four standalone test/probe projects built with zero warnings/errors; four architecture tests passed; `dotnet list BusBooking.sln package --vulnerable --include-transitive` reported no vulnerable packages. The Windows host only has SDK 9; these builds/tests ran in the pinned .NET 10 Docker image.
- [x] [GitHub Actions run 48572803431](https://github.com/ngok0495-beep/CV/actions/runs/48572803431) passed on Phase 11 source commit `4d48f4ea8e05533d8914dd74f456c3d277ef65c9` on 2026-12-10. It completed .NET 10 verification/build/tests, NuGet advisory checks, Angular build/browser tests, Compose smoke, Phase 0–10 regression, Phase 11 integration/latency/restart/broker outage, MassTransit compatibility and stack cleanup.
- [ ] Google Routes live call: no API key or billing project is configured. The default fixed-route calculation was tested.
- [ ] Browser automation with Playwright. API, WebSocket SignalR handshake/join and Angular production compilation were tested; an automated rendered-browser test was not run locally.

The local demo has a paused sample Trip that can be resumed by a dedicated Driver account. Its credentials live in ignored `scripts/.demo-credentials.json`; do not commit them. The demo's route is labeled **Simulation / Vị trí mô phỏng** and never requests browser geolocation.

## Nginx verification note (2026-12-10)

The first ingress latency attempt timed out because its fixture had already reached waypoint 60 and status `ENDED` before the Hub joined; the tracking action log confirmed `JOIN_HUB` occurred after `ended_at`. A fresh fixture was created and measured immediately through `http://nginx:8080` on the `cv_ingress` network. The WebSocket handshake, `JoinTrip` and five `LocationUpdated` events passed with the measurements above. No Nginx or SignalR code change was needed for that timeout.

The final review found that `TRACKING_UPDATE_INTERVAL_SECONDS`, `TRACKING_STEPS` and the optional Google Routes key had been placed on `employee-api` in Compose. They are now assigned to `tracking-api`; a CI configuration check guards the placement. The previous CI run 48569991106 passed Tracking latency and restart, then hit a transient HTTP 504 during a second idempotent demo checkout. The integration script now bounds that checkout request, retries temporary 502/503/504 responses, and CI collects Booking/Payment/PostgreSQL logs on failure. The full local integration passed afterward; [CI run 48572803431](https://github.com/ngok0495-beep/CV/actions/runs/48572803431) passed the complete Phase 0–11 regression on the final source commit.

## .NET 10 security servicing (2026-12-10)

The fresh NuGet audit found `Microsoft.Bcl.Cryptography` 10.0.2 (high severity) and `Microsoft.AspNetCore.Identity.EntityFrameworkCore` 10.0.15 (moderate severity). The project now pins the patched 10.0.16 packages and .NET runtime, plus SDK 10.0.405. The advisories are [GHSA-jhxf-6qff-p2jg](https://github.com/advisories/GHSA-jhxf-6qff-p2jg) and [GHSA-47j5-f64q-w7xc](https://github.com/advisories/GHSA-47j5-f64q-w7xc). The post-update NuGet audit reports no vulnerable package in the solution. Docker images for both ASP.NET Core and the plain .NET runtime were checked to contain runtime 10.0.16.

## Phase handoff

Phase 11 meets its acceptance criteria after the successful source CI run above. Optional checks remain explicit: a live Google Routes call requires a configured billing-enabled key, and rendered-browser automation specific to Tracking has not run. The fixed-route simulation and Angular browser test in CI passed. This audit is the Phase 11 handoff record; no Phase 12 work was started.
