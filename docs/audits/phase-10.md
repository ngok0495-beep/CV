# Phase 10 audit (accepted)

Phase 9 source commit `001de4f` passed [CI run 47486505744](https://github.com/ngok0495-beep/CV/actions/runs/47486505744); acceptance audit commit `17d9e85` is this branch base. Before Phase 10 changes, PostgreSQL custom archives of Employee, Booking, Ticket, Trip, Payment and Dispatch were copied to ignored `.repo-git/backups/phase10-*-before.dump` and validated with `pg_restore -l`. Existing databases and Docker volumes remain intact.

## Scope and acceptance checklist

- [x] Employee can view only current-operator trips and dispatch information, and cannot access another operator's trips or bookings. `integration-phase10.mjs` returns 404 for cross-operator trip, booking, checkout, boarding and report.
- [x] Employee clock-in and clock-out are ordered, idempotent, shift-bound and recorded with actor/time; overlapping shifts are rejected by the Phase 7 exclusion constraint. The Phase 10 integration repeats clock-in/out and checks one attendance row.
- [x] Counter booking records the Employee creator and customer owner, uses the existing Trip hold and server price, and follows the same sandbox Payment and Ticket issuance path. The integration checks two 100000 VND seats, one 200000 VND checkout, two issued tickets, same-key replay and User/Employee seat collision.
- [x] Employee opens and closes boarding only for own operator and active shift. The integration checks cross-operator denial and rejects a scan after closure; Phase 9 CI checks the durable closure before Driver departure.
- [x] Ticket check-in verifies the QR secret, confirmed Booking projection, trip/operator, open boarding and Employee scope under transaction locks. Local test passed 20 concurrent scans with one 200 and 19 conflicts, wrong QR, wrong trip, cross-operator, absent/unpaid ticket, same-key replay and voided fixture rejection. The voided state is a test-only SQL update because a public void workflow is not yet in scope.
- [x] Employee can inspect scoped bookings and shift activity without bypassing cancellation/refund policy; responsive Angular Employee dashboard builds. A confirmed counter booking records `PENDING_REVIEW` cancellation request without changing its payment state; after check-in the request is rejected. The shift report returned one sale, 200000 VND and one check-in before the recovery test added a second check-in.
- [x] Local restore/build/test/Compose and Phase 0–9 regression pass, including race and outage/replay checks. Local .NET build, four Architecture Tests, Angular production build, Compose with 18 running containers, Phase 10 E2E, Employee outage fail-closed and restart/replay passed. Local Angular Karma could not launch because Chrome is absent on Windows; CI ran the browser tests and full regression successfully.
- [x] [GitHub Actions run 47508603083](https://github.com/ngok0495-beep/CV/actions/runs/47508603083) passed full Phase 0–10 CI on source commit `316ad73`.

Phase 10 meets the acceptance criteria. Per the user's latest instruction, work stops here; Phase 11 has not started.

## Local test details

- PostgreSQL archives of six affected services were created and `pg_restore -l` validated before changes; no database or volume was removed.
- `dotnet build BusBooking.sln -c Release --no-restore`: zero warnings/errors. `dotnet test BusBooking.sln -c Release` in the Git clone: 4 passed, 0 failed. `npm run build` in `frontend`: passed. Compose configuration and stack startup passed. Angular Karma requires ChromeHeadless, unavailable locally; the CI runner supplies it.
- `scripts/integration-phase10.mjs` and `scripts/fault-phase10.mjs` passed locally on 2026-12-05. Stopping `employee-api` made check-in return 503 without a write; restarting it allowed one check-in and same-key replay, then a different key returned 409. A test-only `VOIDED` ticket returned 409. The fixture was removed from the ignored local directory after the run.
- Source commit `5f2aa70` passed [CI run 47508222196](https://github.com/ngok0495-beep/CV/actions/runs/47508222196). The final source commit `316ad73` added wrong-trip, Employee outage/restart, same-key replay, absent/unpaid and test-only voided-ticket coverage. [CI run 47508603083](https://github.com/ngok0495-beep/CV/actions/runs/47508603083) passed in 6m17s: .NET restore/build/test, Gateway/proto, NuGet security scan, Angular build/browser tests/npm audit, Compose smoke, Phase 0–9 regression, Phase 10 counter sale/attendance/check-in/fault tests, MassTransit v8 compatibility and stack cleanup without volume deletion.
