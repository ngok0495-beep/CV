# Phase 18 audit (selected REST, gRPC and broker trace continuity)

Updated: 2026-12-16. Phase 18 follows the accepted Phase 17 Audit coverage. Acceptance traffic uses synthetic `example.test` accounts, a synthetic trip and mock payment infrastructure. No personal records or production environment were changed.

## Scope and changes

- The shared API host establishes one correlation ID for each incoming REST or gRPC request, accepts a valid nonempty `x-correlation-id`, generates one otherwise, and returns it in the response. Gateway now sets the final response header once after proxying.
- Auth uses the same correlation middleware in its independent host. Its anonymous login-failure Audit event retains the incoming ID.
- Booking forwards that ID to Trip's `HoldSeats` gRPC call and checks that Trip echoes the same ID before accepting the hold result.
- The shared outbox stores a nullable `correlation_id` next to each event. HTTP and RabbitMQ publishers forward it; inbox consumers restore it while applying a business event. Worker Audit uses the initiating correlation when present and keeps the broker event ID as the fallback for older messages.
- Booking's hold saga and payment event inbox also store the correlation so retry workers can preserve it when they later create outbox events. Event IDs and inbox uniqueness remain unchanged for idempotency.
- Added `scripts/integration-phase18.mjs` and a CI step that creates a synthetic trip and booking, then queries Admin Audit for the matching Booking REST and Reporting broker-worker records.

## Migration and compatibility

- Startup migrations add nullable `outbox_events.correlation_id` in the shared outbox, plus nullable `booking_saga_states.correlation_id` and `booking_payment_events.correlation_id` in Booking. Existing rows and volumes are retained. Old events without a correlation ID still work; Phase 17 worker Audit continues to use the source broker event ID for them.
- The broker message and HTTP outbox envelope have an optional correlation field. Existing producers and the replay probe can still construct messages without it.

## Acceptance evidence

- [x] Local .NET 10 Release solution build passed with 0 warnings and 0 errors; all 4 architecture tests passed. `node --check scripts/integration-phase18.mjs` and demo Compose validation passed.
- [x] Rebuilt the local Docker demo stack. The synthetic Phase 18 flow created booking #1168 in `AWAITING_PAYMENT`; Booking accepted Trip's echoed gRPC correlation, and the public REST response returned one matching `x-correlation-id` header.
- [x] Admin Audit returned both the Booking `POST /bookings` event and the Reporting `CONSUME /broker/bookings.upserted` worker event under that same correlation ID. The integration test passed. Local ingress at `http://127.0.0.1:8080/` returned HTTP 200.
- [x] The first remote CI run exposed an Auth regression in Phase 17: the Auth host had not installed the new correlation middleware. After adding it, the local Phase 17 anonymous-login Audit test passed without storing credentials or email.
- [x] Source commit `ad7a637` passed [CI run 49768049260](https://github.com/ngok0495-beep/CV/actions/runs/49768049260): .NET 10 build/tests, Angular build/browser tests, Compose, Phase 1–17 regression, the new Phase 18 REST/gRPC/broker trace gate and MassTransit compatibility. CI stopped its demo stack without deleting volumes.

## Limits and handoff

This phase verifies selected Booking → Trip gRPC → Booking outbox → RabbitMQ → Reporting → Audit continuity. It does not claim distributed tracing for every service path, a trace collector, or production release readiness. Previously stored outbox rows cannot be retroactively linked to their initiating request. An operator-controlled backup of real service data remains outside this synthetic demo acceptance.

Phase 18 acceptance is complete for the selected path locally and in CI. Phase 19 desktop web work was subsequently added at the user's request.
