# Phase 10 audit (open)

Phase 9 source commit `001de4f` passed [CI run 47486505744](https://github.com/ngok0495-beep/CV/actions/runs/47486505744); acceptance audit commit `17d9e85` is this branch base. Before Phase 10 changes, PostgreSQL custom archives of Employee, Booking, Ticket, Trip, Payment and Dispatch were copied to ignored `.repo-git/backups/phase10-*-before.dump` and validated with `pg_restore -l`. Existing databases and Docker volumes remain intact.

## Scope and acceptance checklist

- [ ] Employee can view only current-operator trips and dispatch information, and cannot access another operator's passengers or bookings.
- [ ] Employee clock-in and clock-out are ordered, idempotent, shift-bound and recorded with actor/time; invalid or overlapping attendance is rejected.
- [ ] Counter booking records the Employee creator and customer owner, uses the existing Trip hold and server price, and follows the same sandbox Payment and Ticket issuance path. User and Employee cannot sell the same seat twice.
- [ ] Employee opens and closes boarding only for own operator and an allowed trip/shift. Closed boarding blocks new check-ins before Driver departure.
- [ ] Ticket check-in verifies the QR secret, confirmed booking, trip/operator, open boarding and Employee scope in one transaction. Twenty concurrent scans of one ticket have exactly one effect; wrong trip, voided or unpaid tickets fail.
- [ ] Employee can inspect scoped bookings and shift activity without bypassing cancellation/refund policy; a responsive Employee dashboard exposes schedule, counter sale, check-in and attendance.
- [ ] Local restore/build/test/Compose and Phase 0–9 regression pass, including race and outage/replay checks.
- [ ] GitHub Actions passes full Phase 0–10 CI; exact run and source commit are recorded before acceptance.

Phase 10 remains open. Phase 11 waits for acceptance evidence.
