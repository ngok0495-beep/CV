# BusBooking

BusBooking is a web based bus booking demo with 15 ASP.NET Core 10 services, an Angular frontend, YARP Gateway, Nginx, PostgreSQL, RabbitMQ, and Redis. It uses synthetic accounts, simulated GPS, and test payments. The local demo has one public entry point: `http://127.0.0.1:8080/`. No production deployment is included.

![BusBooking desktop search](docs/audits/images/phase-19-desktop-home.png)

## Run locally

1. Install .NET SDK 10 (see `global.json`), Node.js, and Docker Desktop.
2. Copy `.env.demo.example` to `.env.demo` and set distinct random values for every required secret. Keep `.env.demo` out of Git.
3. Start Docker Desktop. From this directory run:

```powershell
docker compose --env-file .env.demo -f compose.demo.yml config --quiet
docker compose --env-file .env.demo -f compose.demo.yml up -d --build
docker compose --env-file .env.demo -f compose.demo.yml ps
```

Open `http://127.0.0.1:8080/`. The Compose demo binds only Nginx to the host loopback interface. Do not run `docker compose down -v` against existing data. See [demo accounts and city picker](docs/audits/demo-roles-and-city-picker.md) for test roles. Stripe Checkout requires your own **test** key and the [local Stripe setup](docs/audits/phase-24.md); the mock sandbox works without one.

## Architecture

```mermaid
flowchart LR
    Browser[Angular web] --> Nginx[Nginx :8080]
    Nginx --> Gateway[YARP Gateway]
    Gateway --> Services[15 .NET 10 services]
    Services --> Databases[(PostgreSQL service databases)]
    Services <--> RabbitMQ[(RabbitMQ events)]
    Services --> Redis[(Redis seat locks and report cache)]
    Trip[Trip] --> Tracking[Tracking simulation]
    Tracking --> Gateway
```

| Area | Services | Main responsibility |
| --- | --- | --- |
| Identity and people | Auth, User, Driver, Employee | Accounts, profiles, roles, sessions and shifts |
| Supply and operations | Catalog, Fleet, Dispatch, Trip | Routes, vehicles, assignments, trips and seats |
| Purchase | Booking, Payment, Ticket, Notification | Holds, test checkout, tickets and messages |
| Live and oversight | Tracking, Reporting, Audit | Simulated locations, reports and activity logs |

Service data is kept in separate PostgreSQL databases. Synchronous reads use HTTP or gRPC. Business events use a transactional outbox and inbox; RabbitMQ handles the integrated consumers. Redis supplies short seat leases and report caching. PostgreSQL remains the booking and payment authority. The [technical specification](docs/BusBooking_Technical_Specification.md) and [implementation plan](docs/BusBooking_Implementation_Plan.md) describe the intended full workflows.

## Current web flows

- Customer: search by Vietnam calendar date, choose seats, hold and pay through the mock or Stripe test checkout, view booking and ticket history, update basic profile details, and follow a simulated trip.
- Driver: accept an assignment, report incidents, depart or complete a trip, and pause or resume the GPS simulation.
- Employee: work a shift, sell seats through sandbox checkout, request cancellation review, manage boarding and scan ticket QR codes.
- Admin: view reports and audit events, create core resources and assignments, and control the tracking simulation.

Access tokens expire after one hour. Temporary-password staff tokens are blocked from operational endpoints until the password is changed. Auth and Gateway rate limits are partitioned by the client address supplied by the local Nginx ingress. A temporary Auth outage returns 503 from dependent services and does not clear the browser session.

## Build and test

```powershell
dotnet restore BusBooking.sln
dotnet test BusBooking.sln --no-restore
cd frontend
npm ci
npm run build
```

On this Windows setup, Angular headless tests can use Edge: set `CHROME_BIN` to `C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe`, then run `npm test -- --watch=false --browsers=ChromeHeadless`. `node scripts/check-dotnet10.mjs` audits project targets, Docker images and CI SDK versions. Integration scripts in `scripts/` require the local Compose stack.

## Status and remaining work

The latest changes are recorded in [Phase 25](docs/audits/phase-25.md), [Phase 26](docs/audits/phase-26.md), [Phase 27](docs/audits/phase-27.md) and [Phase 28](docs/audits/phase-28.md). They cover proxy identity, session failure handling, Vietnam date search, booking hold limits, refund event reconciliation and customer booking history. [CI run 52249096326](https://github.com/ngok0495-beep/CV/actions/runs/52249096326) passed the disposable Compose stack, including the separate-client rate-limit, hold-quota and confirmed-refund checks. The new booking-history API still needs an explicit owner-scope integration test.

Remaining scope from the product audit includes customer cancellation and fee policy, employee cancellation approval, admin trip cancellation and bulk refund, sale gating on accepted assignments, assignment replacement, operational notifications and expanded Admin web screens. The current hold is 40 minutes; a 10-minute hold needs a redesigned Stripe Checkout expiry flow. These items are not claimed as complete.

The chronological implementation evidence is in [`docs/audits/`](docs/audits/). Earlier decisions are in [`docs/decisions/`](docs/decisions/). No real GPS, national ID or production payment data is needed for the demo.
