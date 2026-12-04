# Phase 3 audit (open)

Scope: Booking command, Trip seat hold, HTTP/RPC idempotency, 100-request race, expiry and recovery. No payment confirmation or ticket issuance in this phase.

Before migration, `pg_dump -Fc` archives for Trip (29,103 bytes) and Booking (24,651 bytes) were copied from the PostgreSQL container to ignored `.repo-git/backups/phase3-trip-before.dump` and `phase3-booking-before.dump`. `pg_restore -l` read both archives. Existing databases and volumes were retained.

## Checklist and evidence

- [x] Trip migration added `seat_holds`, `seat_hold_items`, `trip_seats.hold_id`; Booking migration added saga state and idempotency tables without removing old bookings. Both services started on the existing Compose volume.
- [x] Local `.NET 10` solution restore/build passed with 0 warnings/errors; Booking and Trip Docker images built and started.
- [x] `scripts/integration-phase3.mjs`: User owned booking, wrong User denied, server price 200000 VND, same key returned same booking, another payload with same key returned 409. Twenty concurrent HTTP requests with one key returned one booking. One hundred concurrent requests for one seat produced exactly one valid hold after Booking admission was bounded to 16 concurrent commands; initial unbounded run exhausted PostgreSQL connections (SQLSTATE 53300), which motivated the bound.
- [x] `tests/TripHold.Probe`: 20 concurrent gRPC retries with one operation ID returned the same hold; missing service key rejected; changed payload with same operation ID rejected; repeated release/commit were idempotent; commit after release rejected. Local Trip hold was forced past expiry in test data; worker marked it `EXPIRED`, seat became `AVAILABLE`, and gRPC status agreed.
- [x] Booking expiry: a test hold and booking expiry were advanced on the local test data; Trip released A1 and Booking changed booking 96 to `EXPIRED`.
- [x] Recovery: Trip stopped before `POST /bookings`; Booking returned `202 PENDING_HOLD`. Booking then stopped; Trip and Booking restarted. The worker retried with the persisted operation ID and booking 199 reached `AWAITING_PAYMENT` with A4 `HELD`.
- [x] After Docker Desktop resumed, the 13-container demo stack stayed healthy. Phase 0, Phase 1, Phase 2 and Phase 3 integration scripts all passed on the migrated local volume. The latest Phase 3 run used trip 16 and booking 334: 100 competing requests produced one A2 hold, 20 same-key HTTP requests produced one A5 booking, direct gRPC operation retries produced one A3 hold, expiry released A1/A4, and Booking marked booking 334 `EXPIRED`. A second Trip/Booking stop and restart recovered booking 458 from `PENDING_HOLD` to `AWAITING_PAYMENT`. A startup race in the recovery test initially returned 502; the verification now waits for readiness/retries transient 502/503/504 and passed.
- [ ] Run CI on `phase3/booking-hold` and record the successful run before accepting Phase 3.

After the latest Trip guard and documentation edits, local solution restore/build Release passed with 0 warnings/errors, all 4 Architecture tests passed, the standalone Trip gRPC probe project built, OpenAPI/Gateway JSON parsed, and the NuGet advisory check reported none. CI is pending, so Phase 3 is not yet accepted.
