# Phase 13 audit (accepted)

Updated: 2026-12-11. Phase 12 was accepted by CI run 48582459037. Phase 13 adds central Audit, an Admin dashboard and Redis cache-aside for Reporting trip statistics.

## Scope and migration

- Added `audit/` as the fifteenth backend service with its own `audit_db`, .NET 10 project, Dockerfile, schema, Gateway route and Compose configuration. `deploy/postgres/init-databases.sh` provisions new volumes; `scripts/phase13-audit-db.sql` creates only the new role/database on an existing volume. The local demo volume and all prior databases were preserved.
- Gateway supplies a correlation UUID. Authenticated API requests queue metadata-only `audit.activity` events in the source service outbox. A dedicated HTTP publisher retries delivery to Audit independently of business outbox targets. Audit uses a unique inbox and append-only `audit_events`/`security_events` tables. The Admin API filters by UTC period, actor, target, role, service and correlation with keyset pagination. Query strings, bodies and personal contact data are not stored.
- Admin UI now displays revenue, trip statistics, Payment difference and a filterable Audit table. Reporting caches trip statistics in Redis using a projection-version key; Redis failure returns PostgreSQL results. Revenue and reconciliation remain uncached.

## Acceptance evidence

- [x] Local .NET 10 solution build: 0 warnings, 0 errors; 4/4 architecture tests. `scripts/check-dotnet10.mjs` verified 23 C# projects and 20 .NET Dockerfiles on SDK 10.0.405/runtime 10.0.16. Reporting's NuGet vulnerability check found no advisories. Angular production build and Compose validation passed.
- [x] Local integration observed ADMIN, USER, DRIVER and EMPLOYEE events; exact correlation, actor and target filters; pagination; Admin-only read; a 403 security event; no test email in returned rows. Reposting the same event ID did not create a second row. A direct SQL UPDATE was rejected with `Audit records are append-only`.
- [x] With Audit stopped, an Admin report still returned 200 and its audit event remained queued. After Audit restarted, the event appeared once. With Redis stopped, trip statistics still returned 200 from PostgreSQL. Both services were restarted afterward.
- [x] Phase 12 regression after the cache change rebuilt 1,031 reporting events and reconciled Payment with difference 0 VND on the existing local demo volume.
- [x] [GitHub Actions run 48696049033](https://github.com/ngok0495-beep/CV/actions/runs/48696049033) passed on final source commit `1271054967407634258a4966f9971bd49141e8d5`: .NET 10 build/tests, NuGet audit, Angular build/browser tests, Compose smoke, Phase 0–12 regression, Phase 13 role/correlation/outage/cache/append-only tests, MassTransit compatibility and stack cleanup.

## Operational notes and remaining scope

- For an existing demo volume, generate `AUDIT_DB_PASSWORD` in the ignored `.env.demo`, run `scripts/phase13-audit-db.sql` against the existing PostgreSQL container with psql variable `service_password`, then run `docker compose --env-file .env.demo -f compose.demo.yml up -d --build`. A fresh volume provisions Audit automatically. Do not delete the volume.
- Central Audit currently covers authenticated HTTP activity. Anonymous login failures and background worker actions remain outside the central event stream; Auth and Tracking still keep their source logs. Correlation is carried from Gateway to the destination HTTP service; cross-gRPC/broker tracing remains Phase 14 scope.
- Browser tests in CI passed for the Angular shell. A dedicated rendered-browser interaction test for the new Admin dashboard was not added; API integration, Nginx/Compose smoke and Angular production compilation passed.

## Phase handoff

Phase 13 meets its acceptance criteria on source commit `1271054` and the successful CI run above. This audit is the handoff record; Phase 14 work has not started.
