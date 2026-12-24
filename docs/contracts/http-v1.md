# HTTP contract baseline and migration map

Source: repository routes on 2026-12-04. `contracts/openapi/public-v1.json` documents the current Gateway allowlist. It is a Phase 0 baseline, not the final 15-service API contract.

| Owner | Existing routes | Gateway Phase 0 | Target phase |
| --- | --- | --- | --- |
| Auth | `POST /auth/register`, `POST /auth/login`, `GET /auth/me` | Allowlisted | Refresh, logout/revoke, reset, role provisioning in Phase 1 |
| User | `GET /users`, `GET /users/{id}`, `POST /internal/users` | Authenticated reads only; internal route blocked | `/users/me`, owner update in Phase 1 |
| Catalog | Generic GET/POST/PATCH for operators, stations, routes, buses, seat_templates | Authenticated GET only | Admin write policy in Phase 2; buses/layout to Fleet in Phase 6 |
| Trip | Generic GET/POST/PATCH for trips, trip_seats | Authenticated GET only | Owner search, seats, state, hold in Phases 2–3 |
| Booking | Generic GET/POST/PATCH for bookings, booking_items | Not public: unsafe for user workflow | Command API and Saga in Phases 3–4 |
| Payment | Generic GET/POST/PATCH for payments, refunds | Not public: unsafe for user workflow | Sandbox checkout/webhook in Phase 4 |
| Notification | `POST /notifications`, `POST /send`, generic GET | Not public | Durable worker and user reads in Phase 5 |
| Auth BFF | `GET /api/locations`, `GET /api/trips/search` | Authenticated read | Move search ownership toward Trip/Gateway after Phase 2 migration |

All seven APIs also expose `GET /health`; the current shared library exposes `POST /internal/events` and `GET /internal/refs/{source}/{resource}/{id}` on most services. These routes are not in the Gateway allowlist. Existing generic writes require a shared internal API key, which is not a substitute for user/operator authorization.

Current DTOs use snake_case JSON fields and BIGINT identifiers serialized as strings in generic reads. Do not silently switch public IDs to UUID: first define mapping and expand/contract migration with client tests. Monetary fields use PostgreSQL `NUMERIC(12,2)`; the target should use exact integer minor units or decimal values, never floating point.

## Phase 0 contract decisions

- Browser requests use relative URLs through Nginx and YARP; no internal API key is sent to the browser.
- YARP authenticates bearer-protected routes, and each owner service checks authorization again.
- Only currently safe read routes and Auth registration/login are allowlisted. Booking, Payment, and Notification writes stay internal until their owner workflows are tested.
- `GetRouteSnapshot` proto v1 is the first internal RPC contract. Catalog owns its query and database; Trip is the caller. A missing route maps to gRPC `NotFound`; malformed ID maps to `InvalidArgument`; a caller deadline/cancellation must be propagated.
- `AccountProvisioned`, `RouteChanged`, and `TripChanged` are candidate integration events for later versioned contracts. The current `account.registered` and `*.upserted` payloads are baseline only; no broker migration occurs in Phase 0 without fault tests.
