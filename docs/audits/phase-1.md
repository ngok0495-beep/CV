# Phase 1 audit (accepted)

Date: 2026-12-04. Phase 0 acceptance: [GitHub Actions run 47323130785](https://github.com/ngok0495-beep/CV/actions/runs/47323130785), commit `c7e1acc`. The user explicitly approved moving to Phase 1 after Phase 0. Scope is Auth/User only; Phase 2 has not started.

## Scope and change inventory

| Area | Files / dependency / migration |
| --- | --- |
| Auth | `auth/src/Program.cs`, `AuthSessions.cs`, `AuthEmailTokens.cs`, `Phase1Schema.cs`, `models/ApplicationUser.cs`, controllers, existing static login pages; added the already approved MailKit 5.0.0 package to Auth. |
| User | `user/src/Program.cs`, `UserSchema.cs`, `models/UserProfileRequest.cs`, `db/user.schema.sql`. User calls Auth's private session validation route for bearer access to profiles. |
| Boundary and contract | `gateway/appsettings.json`, `deploy/nginx/default.conf`, `compose.demo.yml`, `docker-compose.yml`, `contracts/openapi/public-v1.json`, `.github/workflows/ci.yml`, `scripts/integration-phase1.mjs`. |
| Data migration | Auth adds `IsActive` and `MustChangePassword` to Identity users plus version, `refresh_sessions`, `email_tokens` and `auth_security_events` tables. Existing `CUSTOMER` becomes `USER`; pending `account.registered` outbox payloads are normalized to the same role. Legacy `OPERATOR` accounts are disabled for manual review instead of being granted Employee rights. User profile roles are mapped to the four current role names; old rows are retained. Existing database and Docker volumes were not deleted. |

## Acceptance criteria and current evidence

| Criterion | Local evidence / limit |
| --- | --- |
| Four roles and safe provisioning | Startup seeds `ADMIN`, `USER`, `DRIVER`, `EMPLOYEE` Identity roles. `--seed-admin` requires operator supplied environment variables and never promotes an existing non Admin account. Public registration with `role=ADMIN` created a `USER`. Admin created Driver and Employee with temporary passwords; non Admin creation returned 403. Both staff accounts had `MustChangePassword=true`, changed passwords successfully and their old sessions were revoked. Staff specific business actions are scheduled for Phase 7. |
| Refresh and revocation | Access JWT is 15 minutes, refresh session 30 days with SHA-256 token hash. Integration covered one rotation, replay of the used token, family revocation, logout, logout all, account disable and immediate rejection by Auth and User. Signed expired and wrong audience JWTs returned 401. |
| Email verification and reset | Mailpit on the private Docker network received verification/reset emails. Verification and reset tokens were accepted once; second use returned 400. Forgot password returned the same 202 for existing and missing accounts. Reset rejected the old password. PostgreSQL reported 15 email token rows and 31 refresh rows at inspection time, all hashes 64 characters; test data volume grows with test runs. |
| Ownership | User could GET/PATCH `/users/me`; reading a second account and listing all profiles returned 403. Admin list returned 200. Disabling a User made `/users/me` and `/auth/me` return 401 immediately. No Driver/Employee operator scoped data service exists until Phase 7, so cross operator access is not claimed here. |
| Existing messaging | Registration still records `account.registered` in Auth outbox and User consumes via inbox; the existing HTTP delivery path remains. With User API and RabbitMQ stopped, registration returned `202 pending_profile`; after both restarted, outbox retry created the User profile and login/ownership returned 200. This demonstrates recovery of the current HTTP path, not RabbitMQ delivery. MassTransit/RabbitMQ publisher cutover and business Saga remain scheduled for their agreed phases. No second publisher was started. |
| Local build and regression | .NET 10 solution built with 0 warnings/errors; 4/4 architecture tests passed. `scripts/integration-phase1.mjs` passed all Auth/User assertions with an internally seeded Admin. Phase 0 smoke passed 8/8, and private Phase 0 REST/gRPC integration passed again. `compose.demo.yml` and legacy Compose parsed; 13 demo containers running, PostgreSQL/RabbitMQ/Redis/Mailpit healthy. |
| Dependency advisories | NuGet scan of solution, Gateway, Contracts and Messaging compatibility project reported 0 advisories; `npm audit --omit=dev` reported 0 production vulnerabilities. These are point in time checks. |
| Data protection | Before first migration on the existing demo volume, `pg_dump -Fc` backups of Auth and User were saved under ignored `.repo-git/backups/`; `pg_restore -l` read both successfully. SHA-256: Auth `9A9DD51D03EB3178F2396D187D5D1B3B1EBAFEAFC83E710E8AB0CD6259E6D322`, User `BF9D4B0DB21F9768909A382F8B8C2450730F4A83121C513B790F2D86D433BDAA`. No restore into the original databases was attempted. |
| CI | [GitHub Actions run 47331825930](https://github.com/ngok0495-beep/CV/actions/runs/47331825930) on commit `7f69b3cd1f3125092ee43382b8fb75604fe16ab8` completed successfully at 12:13:51 UTC. The job passed build/unit, Gateway/proto, NuGet scan, Angular build/test and npm audit, Compose smoke, Phase 0 REST/gRPC, Phase 1 Auth/User, User/broker outage recovery, MassTransit compatibility and stack cleanup without `-v`. |

## Current checklist

- [x] Phase 0 completed with CI evidence before Phase 1 began.
- [x] Auth/User migration and backup prepared without deleting existing data or volumes.
- [x] Four roles, public User registration, internal Admin seed and Driver/Employee provisioning tested locally.
- [x] Refresh rotation/replay, logout, account status, email verification/reset and ownership tested locally; User/broker outage recovery passed.
- [x] Current Compose, REST/gRPC regression, build, unit tests and advisory scans passed locally.
- [x] Commit and push the user-approved `phase1/auth-user` branch (`7f69b3c`) and record [successful CI run 47331825930](https://github.com/ngok0495-beep/CV/actions/runs/47331825930).
- [x] Review all CI steps and accept Phase 1. The user authorized the next phase in a subsequent message; Phase 2 work starts separately.

## Known limits

- Local HTTP demo returns refresh tokens in JSON for API clients and the legacy static page keeps them in tab `sessionStorage`; HTTPS requests received by Auth use a `Secure`, `HttpOnly`, `SameSite=Strict` cookie. Tunnel and browser security testing remain in the later hardening/release phases.
- Mailpit is an internal test inbox without persistent volume; configure a real SMTP service outside the demo. Its messages include the one time token in email as expected; only token hashes are stored by Auth.
- Auth/User profile routes check revocation immediately. Other services that currently allow read only bearer access rely on the short JWT lifetime and will receive dedicated ownership/scope policies in their implementation phases.
- Existing legacy `OPERATOR` Auth accounts remain disabled pending manual role review. No automatic privilege mapping or data deletion occurred.
