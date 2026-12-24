# Phase 12 audit (accepted)

Updated: 2026-12-10. Phase 11 was accepted by CI run 48572803431. Phase 12 adds the Reporting service required by the implementation plan.

## Scope and migration

- Added `reporting/` with a separate `reporting_db`, .NET 10 project and Dockerfile. Compose, PostgreSQL bootstrap, Gateway routes, solution and architecture inventory include Reporting. The existing demo volume was preserved; `scripts/phase12-reporting-db.sql` created only the new role and database. New volumes are provisioned by `deploy/postgres/init-databases.sh`.
- Reporting projects Booking, Payment, Ticket and Employee events into booking, payment, ticket and shift facts. RabbitMQ/MassTransit uses the shared transactional inbox. A private source outbox feed and persisted per-source cursor replay old events. The normalized ledger omits names, contact details, QR values and tokens; duplicate IDs and stale updates cannot add revenue twice.
- Payment backfills completed/refunded rows that predate their integration events, then exposes a private period/currency aggregate for independent reconciliation. Booking and Ticket retain HTTP outbox delivery for existing consumers while also publishing the Reporting event types through RabbitMQ. Employee publishes shift clock-in/out events.
- Public routes: Admin `/admin/reports/revenue`, `/trips`, `/reconciliation`, `POST /rebuild`; Employee `/employee/reports/shifts/{id}`; Driver `/drivers/me/statistics`. Employee and Driver queries enforce current operator scope and live Auth session. The Employee view now opens the Reporting shift route. The prior Phase 10 shift route remains for compatibility.

## Acceptance evidence

- [x] Local .NET 10 solution build: 0 warnings, 0 errors; architecture tests: 4/4. `scripts/check-dotnet10.mjs` verified 22 C# projects and 19 .NET Dockerfiles with SDK 10.0.405 and runtime 10.0.16. Compose configuration and Angular production build passed.
- [x] On the existing demo volume, Reporting replayed Booking, Payment, Ticket and Employee history. The local integration rebuilt 1,030 normalized events without changing revenue; Payment reconciliation difference was 0 VND. The test used generated `example.test` accounts and did not touch personal data.
- [x] Unauthenticated reports returned 401; a User could not read Admin, Employee or Driver reports or rebuild. An Employee could read their own shift and the Driver statistics route rejected an Employee. A Driver with a current operator read their own statistics. The code checks current operator scope before returning historical shift or assignment data.
- [x] With Payment stopped locally, projected revenue still returned 200 and live reconciliation returned 503. Payment was started afterward. This confirms the report read path does not depend on Payment availability.
- [x] [GitHub Actions run 48582459037](https://github.com/ngok0495-beep/CV/actions/runs/48582459037) passed on final source commit `1acf1e42d140afb59a3fd5c82b904b0081ccf681`: .NET 10 verification/build/tests, NuGet advisory gate, Angular build/browser tests, Compose smoke, Phase 0–11 regression, Phase 12 integration, MassTransit compatibility and stack cleanup.

## Operational notes and remaining scope

- For an existing demo volume, generate `REPORTING_DB_PASSWORD` in the ignored `.env.demo`, run `scripts/phase12-reporting-db.sql` against the current PostgreSQL container with that password as the `service_password` psql variable, then run `docker compose --env-file .env.demo -f compose.demo.yml up -d --build`. Do not delete the PostgreSQL volume. A fresh volume creates Reporting automatically.
- Reporting is eventually consistent; `unmatched_payment_count` reveals payments awaiting Booking facts. Reconciliation is global by UTC period and currency. The current Payment model only supports full refunds.
- Redis cache-aside, the Admin dashboard and central Audit service remain Phase 13 scope. Reports currently read their PostgreSQL projection directly, so cache state cannot corrupt amounts. Browser automation specific to the rendered Reporting screens was not added; Angular browser tests and the API E2E gate passed in CI.

## Phase handoff

Phase 12 meets its acceptance criteria on source commit `1acf1e4` and the successful CI run above. This audit is the handoff record; Phase 13 work has not started.
