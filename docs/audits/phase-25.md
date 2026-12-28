# Phase 25 — Proxy identity and session security

Date: 2026-12-28. Scope: local web demo. No production deployment or data-volume changes.

## Delivered

- Nginx overwrites `X-Client-IP` with the connected client's address on every proxied route. Auth and Gateway partition their fixed-window rate limits by that address, with a validated IP fallback to the connection address. Browser-supplied `X-Client-IP` cannot pass through Nginx. The legacy Compose database and API host ports now bind to `127.0.0.1`.
- Staff endpoints reject a JWT with `pwd_change=true` before operational work. This includes the shared StaffAccess gate, TrackingAccess, and direct Admin gates in Catalog, Fleet, Trip, and User. Auth already rejects temporary-password Admin actions.
- Session validation distinguishes a revoked or invalid session (401) from an unavailable Auth service or open circuit (503). The Angular reload path keeps the saved session on 503/network failure and clears it on 401/403.
- Common PostgreSQL constraint responses no longer return database `Detail` or `MessageText` to clients.
- Gateway's Dockerfile now copies the new shared `Bus.Api` project before restore and publish. The first pushed CI run exposed the missing copy even though the local solution build passed.

## Verification

- `dotnet build BusBooking.sln --no-restore`: 0 warnings, 0 errors.
- `dotnet test BusBooking.sln --no-restore`: 6 passed, including an Auth outage versus revoked-session regression test.
- `npm run build`: passed.
- Angular Karma tests using local Edge as `CHROME_BIN` and `ChromeHeadless`: 11 passed, including saved-session behavior on HTTP 503.
- `docker compose --env-file .env.demo config --quiet`: passed for the legacy Compose file.
- `git diff --check`: passed.
- The existing CI circuit test now expects 503 during an Auth outage and 200 after recovery, matching the corrected response contract.
- A new CI ingress test uses two simultaneous Docker clients. It exhausts one client's login quota, verifies that forging `X-Client-IP` does not bypass Nginx, and confirms the second client can still log in.

## Local runtime limit

Docker Desktop's Linux engine pipe was unavailable during this phase. Nginx/Gateway/Auth containers could not be rebuilt or exercised with the proposed 61-request demo test. The rate-limit and port changes need a runtime check after Docker Desktop starts.

## Subsequent CI verification

[CI run 52249096326](https://github.com/ngok0495-beep/CV/actions/runs/52249096326) passed the full disposable Compose stack. Its Phase 25 test exhausted one client's login quota, proved a forged `X-Client-IP` did not reset that quota, and confirmed a second client could still log in. The Auth outage/recovery test also passed with HTTP 503 during the outage.

## Boundary

The demo Nginx uses the connected peer address. If a trusted CDN or tunnel is introduced later, configure its verified proxy address ranges before accepting any visitor-IP header; never trust arbitrary `CF-Connecting-IP` or `X-Forwarded-For` values from the public request.
