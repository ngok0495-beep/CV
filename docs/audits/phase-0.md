# Phase 0 audit (accepted)

Date: 2026-12-04. Sources: `BusBooking_Technical_Specification.md` (v6.0), `BusBooking_Implementation_Plan.md` (v6.1), and the repository source. The table immediately below is historical baseline evidence; the final acceptance evidence is in the current recheck and CI sections below.

## Evidence

| Check | Result |
| --- | --- |
| `dotnet build BusBooking.sln --no-restore` | Passed: 8 projects, 0 warnings, 0 errors. Existing local NuGet cache used. |
| `docker compose config -q` | Configuration parsed. |
| Docker daemon (prior session) | The previous sandbox session received `permission denied` on the Docker named pipe. Superseded by the Admin session recheck below. |
| NuGet/npm connectivity (prior session) | Registry access failed in the previous sandbox session. Superseded by the registry and restore results below. |
| Tests/CI | No test project or CI workflow in the baseline. Phase 0 added four architecture tests; all passed locally. CI workflow was added but has not run. |
| Phase 0 source checks | Gateway/OpenAPI/Angular JSON parsed; PostgreSQL init script passed `bash -n`; both Compose files passed `config -q` with process-local random values. |
| Git | `docs/` was untracked at the start of Phase 0. |

## Service and ownership inventory

| Existing service | Current tables | Current public surface | Target ownership conflict |
| --- | --- | --- | --- |
| Auth | ASP.NET Identity tables; runtime `outbox_events`, `inbox_events`, `service_refs` | `/auth/register`, `/auth/login`, `/auth/me`, `/api/locations`, `/api/trips/search`; static login/home | Search aggregation should move out of Auth toward Trip/Gateway. |
| User | `user_profiles` plus runtime outbox/inbox/refs | `/users`, `/users/{id}` | Role values differ from Admin/User/Driver/Employee; customer profile only. |
| Catalog | `operators`, `stations`, `routes`, `buses`, `seat_templates` plus runtime outbox/inbox/refs | Generic GET/POST/PATCH resources | `buses` and `seat_templates` move to Fleet in V2. |
| Trip | `trips`, `trip_seats` plus runtime outbox/inbox/refs | Generic GET/POST/PATCH resources | Missing holds, snapshots, state transitions. |
| Booking | `bookings`, `booking_items` plus runtime outbox/inbox/refs | Generic GET/POST/PATCH resources | Missing Saga, idempotency, server pricing. |
| Payment | `payments`, `refunds` plus runtime outbox/inbox/refs | Generic GET/POST/PATCH resources | Missing sandbox adapter, signed webhook, reconciliation. |
| Notification | `notifications` plus runtime outbox/inbox/refs | `/notifications`, `/send`, generic GET | Delivery runs in the request; missing durable delivery jobs. |

Missing business services: Ticket (V1), Fleet/Driver/Employee/Dispatch (V2), Tracking/Reporting/Audit (V3). YARP Gateway is also missing. Existing solution has seven services and one shared library, not eight business services.

## Current dependency map

- Synchronous HTTP: Auth -> User (register/login); Auth -> Catalog and Trip (search).
- HTTP outbox/inbox: Auth -> User -> Booking; Catalog -> Trip -> Booking -> Payment; Payment -> Booking and Notification.
- All seven services own distinct logical databases, currently in seven PostgreSQL containers. No direct cross-service database query was found.
- One shared `INTERNAL_API_KEY` authorizes internal calls and writes. All API and database ports are published on the host by the current Compose file.

## Priority gaps

1. Network and secrets: Compose has development password/key fallbacks and publishes internal API/database ports. Keep the existing Compose usable for local migration rehearsals; add an isolated demo profile with required secrets and private ports before exposing a tunnel.
2. Data lifecycle: Auth uses `EnsureCreated`; other schemas run only at initial volume creation. There is no versioned migration or tested backup/restore. Do not move existing volumes without rehearsal and rollback.
3. Business integrity: generic writes accept fields such as booking amount, payment status, and seat status. No atomic hold, validated payment callback, or ticket issuance exists. Treat these endpoints as development-only until owner use cases replace them.
4. Messaging: current outbox is transactional for selected writes, but dispatches via HTTP; event envelope lacks schema/aggregate versions and correlation IDs; no broker confirms, DLQ, replay tooling, or PostgreSQL/RabbitMQ fault tests. Do not run a second publisher against the same outbox.
5. Authorization: existing role values are `CUSTOMER`, `ADMIN`, `OPERATOR`; four target roles and operator-scoped policies are absent. Access JWT expires in one hour, with no refresh rotation/revocation.
6. Search: Auth downloads four resource collections and filters in memory, with a 2,000-record cap. This is a temporary BFF, not the target Trip search contract. Performance has not been measured.
7. Frontend: current HTML/JavaScript works as a migration source, but Angular/TypeScript/Material is absent from the baseline.

## Historical baseline checklist

- [x] Source, route, schema, dependency, and package inventory recorded.
- [x] Existing .NET solution build passed.
- [x] Demo Compose syntax validated with process-local random variables; no secret was printed or committed.
- [x] Four ingress/contract/service-boundary architecture tests passed locally.
- [x] ADR drafts, route inventory, public OpenAPI baseline, proto v1, separate demo topology, YARP/Angular/Nginx scaffolds, and CI workflow added.
- [ ] Package/license selection and dependency restore verified in CI.
- [ ] Gateway and proto projects restored/built; Angular dependencies installed and shell built with a lockfile.
- [ ] Private Compose stack, Nginx ingress, and sample gRPC call validated in containers.
- [ ] Container smoke, DB restore rehearsal, and CI pass with recorded evidence.

## Recheck in the Admin Agent session (2026-12-04)

| Check | Result / evidence |
| --- | --- |
| Docker Engine | `whoami` = `desktop-3bkv5fj\\admin`; `docker version`, `docker info`, `docker ps` exit 0. No Windows security setting changed. |
| Registry and dependencies | `curl.exe -I https://api.nuget.org/v3/index.json` = HTTP 200; `npm ping` = PONG. `dotnet restore BusBooking.sln`, Gateway, and Contracts passed; `npm install` created `frontend/package-lock.json`; Docker frontend build used `npm ci`. |
| Build and unit tests | `dotnet build BusBooking.sln -c Release`, Gateway and Contracts builds: 0 warnings/errors. `dotnet test BusBooking.sln --no-build -c Release`: 4/4 architecture tests passed. `npm run build` passed; Angular Karma tests 2/2 passed using installed Edge as `CHROME_BIN`. |
| Environment and Compose | `.env.demo` contains 11 distinct generated 64-character secret values and 3 nonsecret settings; it is Git ignored. `docker compose --env-file .env.demo -f compose.demo.yml config -q` and the legacy Compose syntax check passed. Only Nginx publishes a port, bound to `127.0.0.1:8080`; `cv_backend` reports `Internal=true`. No existing volume was deleted or repointed. |
| First container start | Failed: PostgreSQL's Unix-socket temporary init server satisfied the old `pg_isready` check before final TCP startup. Seven APIs exited on connection refused and ingress smoke returned 502. Changed PostgreSQL health checks to probe `127.0.0.1`; the next `up -d --build` passed without deleting volumes. |
| Running containers | 12/12 demo containers running after retry. PostgreSQL, RabbitMQ, and Redis report Docker `healthy`; all 7 APIs return `/health` 200 with `database=ok`; Gateway `/health` returns 200; Nginx serves `/` 200. Application containers do not yet define Docker `HEALTHCHECK`; their HTTP endpoints were checked from a container on the private network. |
| Infrastructure | `redis-cli ping` = PONG; `rabbitmq-diagnostics -q ping` succeeded; PostgreSQL lists 7 logical service databases. Broker/cache are infrastructure only: no MassTransit publisher or Redis cache behavior is claimed. |
| HTTP and gRPC | `scripts/smoke-phase0.ps1`: 8/8 ingress status checks passed. `scripts/integration-phase0.mjs` from `cv_backend`: register 201, login/me/locations/own profile 200, customer user-list 403, 7 API DB health checks 200, Trip -> Catalog `GetRouteSnapshot` over HTTP/2 returned and verified a real Catalog row; missing key rejected 401; Gateway `/internal/grpc/routes/{id}` returned 404. Catalog listens on private port 50051, which is not published; host TCP probes to ports 50051 and 5432 failed as expected. |
| Restore rehearsal | `pg_dump -Fc catalog_db`, `pg_restore` into new `phase0_catalog_restore`: both exit 0. At snapshot time source and restored DB each had 2 stations, 1 route, 8 public tables, and 24 public constraints. This exercises a fresh demo database; it is not proof that historical data from the legacy stack has been migrated. The rehearsal database is retained; no volume was deleted. |
| Package/license and support | Installed direct NuGet packages: MIT, Apache-2.0, BSD-3-Clause, or PostgreSQL licenses from local `.nuspec` metadata. Direct npm packages: MIT, Apache-2.0, or 0BSD from installed `package.json`. MassTransit is not installed; its v9 [publisher documentation](https://masstransit.massient.com/configuration/license) requires a license. The current target is .NET 9, which [Microsoft lists as out of support since 2026-11-10](https://dotnet.microsoft.com/en-us/platform/support/policy/dotnet-core). No stack/version change was made in this phase. |
| CI | Workflow now uses `npm ci`, builds proto, runs Angular tests, container smoke, and private integration. It has not run on GitHub: this working copy has no Git remote and all repository files are currently untracked. Local command success is not a CI pass. |

## Checklist after first Admin recheck (historical)

- [x] Source, routes, schemas, dependencies, ADRs, OpenAPI, and proto v1 inventoried.
- [x] NuGet/npm registry access and local dependency restore verified; lockfile created.
- [x] Seven services, Gateway, proto contracts, and Angular shell built locally; unit tests passed.
- [x] Demo Compose, PostgreSQL, Redis, RabbitMQ, private network, Nginx ingress, REST, and sample container-to-container gRPC verified locally.
- [x] Container smoke and fresh-demo-database backup/restore rehearsal passed.
- [ ] CI build/test/smoke pass on a connected repository, with recorded run evidence.
- [ ] Resolve the unsupported .NET 9 target through the agreed version/ADR process before claiming a supported runtime. Final MassTransit package choice remains under D04's license and fault-test gate.

At this first recheck, Phase 0 remained open because CI and runtime/package decisions were pending. The .NET 10 and MassTransit v8 follow-up below supersedes those pending items. The 20-user performance target belongs to Phase 14.

## .NET 10 and MassTransit v8 follow-up (2026-12-04)

| Check | Result / evidence |
| --- | --- |
| Runtime selection | Microsoft lists .NET 10 as LTS; `global.json` locks SDK 10.0.404. Installed SDK separately under the Admin profile; no Windows security setting changed. All 11 existing `.csproj` files target `net10.0`; 8 service/Gateway Dockerfiles use SDK 10.0.404 and ASP.NET runtime 10.0.15; CI setup-dotnet uses 10.0.404. |
| Package alignment | ASP.NET Core/EF Core 10.0.15, Npgsql/Npgsql EF provider 10.0.4, gRPC packages 2.85.0, Google.Protobuf 3.36.2. YARP 2.3.0 and MailKit 5.0.0 remain current direct versions. SignalR comes from ASP.NET Core 10 shared framework; no SignalR Hub exists yet, so there is no application SignalR runtime test in Phase 0. |
| Local restore/build/unit | SDK 10.0.404: solution, Gateway, Contracts and Messaging compatibility project restore/build passed with 0 warnings/errors. `dotnet test BusBooking.sln --no-build -c Release`: 4/4 architecture tests passed. After upgrade, `npm ci`, `npm run build`, and Angular Karma tests 2/2 with Edge also passed. |
| MassTransit license/dependencies | Exact NuGet `.nuspec` for `MassTransit`, `MassTransit.RabbitMQ`, `MassTransit.EntityFrameworkCore` 8.5.12 reports Apache-2.0 and `net10.0` groups. EF package requires EF Core Relational >= 10.0.0; RabbitMQ transport requires RabbitMQ.Client >= 7.2.2. Resolved versions in the compatibility project: EF Core 10.0.15, Npgsql 10.0.4, RabbitMQ.Client 7.2.2. No MassTransit v9 package installed. Publisher says v8 support ends 2026-12-31; see D04 for the maintenance risk. |
| Security advisory check | `scripts/check-nuget-vulnerabilities.mjs` scanned the solution, Gateway, Contracts, and Messaging compatibility project including transitive NuGet dependencies; 0 advisories reported. `npm audit --omit=dev` reported 0 production advisories. Both checks are in the CI workflow; this is an advisory snapshot, not a future guarantee. |
| Messaging compatibility integration | Separate .NET 10 Docker test image connected to PostgreSQL 16 via EF Core/Npgsql and to RabbitMQ 4.1 via MassTransit 8.5.12, published and consumed one probe message on a dedicated queue, and compiled PostgreSQL EF bus outbox registration: 1/1 test passed. No business publisher started, no service migration or schema change. Saga/outbox/inbox crash/idempotency behavior is not claimed from this probe. |
| Compose after upgrade | `docker compose --env-file .env.demo -f compose.demo.yml up -d --build` passed without `down -v`; 12/12 containers running, PostgreSQL/RabbitMQ/Redis healthy. Auth container reports ASP.NET/.NET runtime 10.0.15. Ingress smoke 8/8 passed; private integration verified 7 DB health endpoints, Gateway REST register/login/me/locations/own profile, user-list 403, and Trip -> Catalog gRPC snapshot. Catalog route count rose from 5 to 6 after the test, confirming the existing demo volume retained its data. The earlier restore rehearsal database still has its snapshot row. |
| Git comparison | Local `main` is unborn (`No commits yet`), with no remote; all local files are untracked. Official GitHub `main` was `ce6a8e7` with 4 commits. A clone under ignored `.repo-git/remote-audit` found 70 remote tracked files: 21 byte-identical, 49 changed locally, none missing; 55 local files were new. After user approval, branch `phase0/dotnet10` was committed as `5797839` and pushed from the clone without rewriting remote history. `.env.demo`, demo credentials, `node_modules`, build output and the clone are ignored. Staged content matched none of the generated demo secret values. |

## Current Phase 0 checklist

- [x] .NET 10 LTS target, aligned packages, Docker images and local restore/build/unit checks verified.
- [x] MassTransit 8.5.12 Apache-2.0 version/license/dependency/advisory review and PostgreSQL/RabbitMQ compatibility test passed in isolation.
- [x] Existing volumes retained; .NET 10 Compose, REST, gRPC, infrastructure health and smoke tests passed locally.
- [x] Git local/remote history and secret ignore rules inspected; safe integration path prepared for review.
- [x] CI build/test/Compose pass on GitHub, with [run 47299084957](https://github.com/ngok0495-beep/CV/actions/runs/47299084957) recorded below.

**Phase 0 acceptance criteria passed.** No Phase 1 work has started; Phase 1 requires separate user confirmation. The 20-user target remains a Phase 14 test, not a Phase 0 claim.

## Safe Git handoff proposal

The local repository has an unborn `main` and remains untouched. The separate clone at `.repo-git/remote-audit` holds branch `phase0/dotnet10`, based on official `main` commit `ce6a8e7`. The user approved commit/push; commit `5797839` was pushed to that branch without force push, reset or history deletion. A pull request into `main` is the safe next Git integration step; no merge or Phase 1 work is implied by Phase 0 acceptance.

## GitHub Actions acceptance evidence (2026-12-04)

- [Run 47299084957](https://github.com/ngok0495-beep/CV/actions/runs/47299084957), branch `phase0/dotnet10`, commit `5797839dd9d10be8f8b11e688098f58fc57526eb`: `success`, completed 08:39:10 UTC; job `build-and-contracts` passed every step.
- CI restored and built the solution, Gateway, proto contracts and Messaging compatibility project with 0 build errors; 4/4 architecture tests passed. NuGet advisory scan passed, Angular build and tests passed, and production npm audit reported 0 vulnerabilities.
- CI generated temporary secrets, validated Compose syntax, started the demo stack, passed ingress smoke and private REST/gRPC integration, and passed the MassTransit v8 PostgreSQL/RabbitMQ compatibility test (1/1). The final `docker compose down` step passed without `-v`, preserving volumes.
- The run included a nonblocking GitHub annotation that `actions/checkout@v4`, `actions/setup-dotnet@v4` and `actions/setup-node@v4` target deprecated Node.js 20 on the runner. It did not affect test results; update those action majors in a separately reviewed maintenance change.
