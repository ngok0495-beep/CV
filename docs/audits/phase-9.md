# Phase 9 audit (accepted)

Phase 8 source commit `2d3dbcb` passed [CI run 47483373707](https://github.com/ngok0495-beep/CV/actions/runs/47483373707); acceptance audit commit `d426481` is this branch base. Before changes, PostgreSQL custom archives of Trip, Dispatch and Ticket were copied to ignored `.repo-git/backups/phase9-{trip,dispatch,ticket}-before.dump` (38,232, 17,381 and 19,286 bytes), and `pg_restore -l` validated each. Existing databases and volumes remain intact.

## Scope and acceptance checklist

- [x] Driver can list and filter only current-operator assignments, view trip details and a minimal passenger manifest without payment or QR secrets; another driver is denied.
- [x] Driver can accept or decline own assignment idempotently. Decline releases both Dispatch reservations, records history and permits a replacement; the former driver loses access.
- [x] Trip status transitions are authorized by accepted assignment, ordered, versioned and idempotent. Depart requires a durable closed-boarding barrier; duplicate or wrong-order actions have one or zero effects. Completion releases Dispatch reservations via durable event/inbox.
- [x] Driver can report incidents for own assigned trip, with actor/time and no cross-operator access; Admin can inspect reports.
- [x] A responsive Driver dashboard exposes schedule, trip details, acceptance, manifest, status and incident actions without handling real GPS.
- [x] Local build/restore/test/Compose and Phase 0–8 regression pass, including replacement, duplicate actions, tenant isolation and fault/replay.
- [x] GitHub Actions passes Phase 0–9 end-to-end and fault tests; exact CI link is recorded before acceptance.

Phase 9 passed [CI run 47486505744](https://github.com/ngok0495-beep/CV/actions/runs/47486505744) on source commit `001de4f`. Phase 10 may start.

## Local evidence, 2026-12-05

- Phase 8 accepted at source `2d3dbcb` and [CI run 47483373707](https://github.com/ngok0495-beep/CV/actions/runs/47483373707); Phase 9 branch starts at audit commit `d426481`.
- Trip, Dispatch and Ticket database archives were made before schema work and validated with `pg_restore -l`; no database or Docker volume was deleted.
- `.NET 10` solution build passed with zero warnings/errors; Angular `npm run build` passed; Architecture.Tests passed 4/4. Compose syntax passed; 18 containers were running after rebuilding Phase 9 services. Gateway returned HTTP 200.
- `scripts/integration-phase9.mjs` passed locally with an actual sandbox-paid Booking/Ticket. It verified passenger-name projection and the exact three manifest fields; other Driver and changed-operator denial; decline/replacement; accept/decline replay and wrong order; incident idempotency; 20 concurrent boarding-open and 20 concurrent boarding-close requests with one durable state; departure gate; departure/completion replay; and a new overlapping driver assignment after completion released Dispatch reservations.
- `scripts/fault-phase9.mjs` passed locally: Trip was stopped while Dispatch accepted another assignment; after Trip restarted its inbox converged to the accepted assignment and Driver details recovered. The test fixture credentials stayed in an ignored temporary file.
- Earlier runs `47486051671` and `47486351911`/`47486434853` exposed fixture file ownership and OpenAPI/Gateway route mismatches. The fixes were tested locally; those runs are not acceptance evidence.

## CI acceptance

Source commit `001de4f` passed [GitHub Actions run 47486505744](https://github.com/ngok0495-beep/CV/actions/runs/47486505744). The run passed .NET restore/build/test, NuGet security check, Angular build/test/audit, Compose startup and ingress smoke, Phase 0–8 regression, Phase 9 paid-ticket manifest/tenant/replacement/20-way boarding/transition tests, Trip outage and outbox/inbox recovery, and MassTransit compatibility. All Phase 9 acceptance criteria are satisfied. Phase 10 may start.
