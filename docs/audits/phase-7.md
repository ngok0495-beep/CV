# Phase 7 audit (accepted)

Scope: Driver and Employee services, Auth provisioning, license and shift rules, and operator scope. Phase 8 must wait for acceptance.

Phase 6 source commit `d7fc237` passed [CI run 47455555365](https://github.com/ngok0495-beep/CV/actions/runs/47455555365); acceptance audit commit `3ce0de4` is the Phase 7 branch base. Before modifying Auth provisioning, a PostgreSQL custom archive was copied to ignored `.repo-git/backups/phase7-auth-before.dump` (68,436 bytes), and `pg_restore -l` read it. No existing database or volume was removed.

## Acceptance checklist

- [x] Driver and Employee have separate databases and service identities; existing staff accounts are provisioned idempotently from Auth outbox without assigning an operator implicitly.
- [x] Admin can bind each staff profile to a valid operator; Driver license expiry and account disable prevent eligibility; Employee shifts enforce operator scope and reject overlap.
- [x] A Driver/Employee cannot access another account's profile or another operator's shift. A disabled account loses access even with an older JWT.
- [x] Restore/build, local unit/integration/smoke tests and Compose pass; existing Phase 0–6 tests remain green.
- [x] GitHub Actions passes Phase 0–7 regression, provisioning outage/replay, license/shift and tenant tests. Exact CI evidence is required before acceptance.

## Local evidence, 2026-12-05

- `dotnet build BusBooking.sln -c Release`: passed with 0 warnings and 0 errors after adding Driver/Employee.
- `dotnet test BusBooking.sln -c Release`: Architecture.Tests 4/4 passed, including service dependency and Gateway/OpenAPI checks.
- `docker compose --env-file .env.demo -f compose.demo.yml config -q`: passed. Added only new Driver/Employee databases and roles; existing PostgreSQL volume was kept.
- `docker compose ... up -d --build driver-api employee-api auth-api gateway nginx`: passed; all 17 Compose containers reported running, PostgreSQL/RabbitMQ/Redis/Mailpit healthy.
- `scripts/integration-phase7.mjs` on `cv_backend`: passed provisioning, explicit operator binding, expired/current license eligibility, shift overlap and operator mismatch, own-shift access, cross-role denial and disabled JWT denial.
- `scripts/provisioning-fault-phase7.mjs`: passed after Driver container stop, Auth account creation, Driver restart and outbox replay.
- JSON parse of Gateway config and public OpenAPI passed.

## CI evidence

Source commit `2356a96` passed [GitHub Actions run 47480609511](https://github.com/ngok0495-beep/CV/actions/runs/47480609511): .NET restore/build/test, Gateway and proto contracts, NuGet security check, Angular build/test/audit, Compose syntax and smoke, private gRPC, Phase 1–6 regression, Phase 7 provisioning/license/shift/tenant tests, Driver outage/outbox replay, and MassTransit compatibility. The first run `47457964709` failed because the replay test queried Gateway immediately after Driver started and got 502; commit `2356a96` waits for readiness and the rerun passed. No database or Docker volume was removed.

All Phase 7 acceptance criteria are met. Phase 8 Dispatch may start.
