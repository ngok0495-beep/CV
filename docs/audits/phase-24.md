# Phase 24 — User profile, Redis seat locking, Stripe test setup, .NET 10 audit

Date: 2026-12-25. Local web: `http://127.0.0.1:8080/`. No deployment.

## Delivered

- Header navigation now opens ticket history for a signed-in User and asks guests to sign in. Staff navigation goes to its dashboard. A signed-in User can also jump to the profile section.
- User profile supports changing the required display name and optional phone/address after sign-in. Blank optional values are stored as `NULL`. No national ID, document number, date of birth, or other sensitive identifier is requested.
- Email change requires the current password and a 30-minute, single-use code sent to the new email. Auth updates the login email and emits an outbox event; User profile is synchronized immediately when available and by the outbox if it is not. All sessions are revoked after confirmation. In the demo, the code arrives in Mailpit.
- Trip now obtains short Redis `SET NX` leases per seat, in sorted order, and releases each lease only when its random token still matches. PostgreSQL transaction row locks and `AVAILABLE` checks remain the booking authority if a lease expires. The local Compose Trip service is wired to Redis.
- Installed official Stripe CLI v1.57.0 locally after checksum verification and added `scripts/start-stripe-test.ps1`. The script reads a test key from ignored `.env.demo`, obtains a local webhook signing secret, configures and starts Payment, then forwards signed Checkout events. The existing Stripe provider only accepts `sk_test_` keys and rejects live sessions.

## Verification

- `node scripts/check-dotnet10.mjs`: 23 projects target `net10.0`, 20 .NET Dockerfiles use SDK `10.0.405` and runtime `10.0.16`, and CI matches `global.json`.
- `dotnet build BusBooking.sln --no-restore`: successful, 0 warnings and 0 errors.
- `dotnet test BusBooking.sln --no-restore`: 5 Architecture tests passed.
- Angular build successful; 10 browser tests passed.
- Rebuilt and ran Auth, User, Trip, Gateway and Nginx in local Docker Compose without replacing data volumes.
- `scripts/integration-phase24.mjs`: synthetic account updated profile, rejected oversized address and wrong email-change password, changed email with a Mailpit code, rejected the old login and accepted the new one.
- CI now runs `scripts/integration-phase24.mjs` after the Phase 1 Auth/User contract test.
- `scripts/integration-phase3.mjs`: 100 requests competing for one synthetic seat produced exactly one successful hold. Redis command stats recorded `SET` and conditional Lua releases.

## Local Stripe test checkout

1. Put your own **test** secret key in the ignored `.env.demo` as `STRIPE_TEST_SECRET_KEY=sk_test_...`. Do not place it in Git or chat. No test key was present during this phase.
2. Run `powershell -ExecutionPolicy Bypass -File scripts/start-stripe-test.ps1` from the repository root and leave that terminal open.
3. Open the local web, reserve a seat and use the returned Stripe Checkout page. Signed webhook events confirm or fail the payment and update booking/seat status.

The provider handshake and real Stripe-hosted test checkout remain unverified until a valid Stripe test key is available locally. The existing mock sandbox remains available without that key.
