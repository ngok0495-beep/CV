# Phase 15 audit (V3 demo release accepted)

Updated: 2026-12-12. Phase 14 demo hardening was accepted on CI run 48956364311. Phase 15 completes the temporary HTTPS demo, four-role E2E, simulated realtime recovery, banner and release instructions.

## Release changes

- The Angular page now displays a visible Demo Environment banner stating that data, GPS and payment are synthetic. The local Nginx build rendered the banner and login page correctly in Edge headless at 1280×800.
- Nginx preserves the visitor HTTPS scheme from Cloudflare through a dedicated header that it overwrites at the loopback ingress. Auth returns a `Secure`, `HttpOnly`, `SameSite=Strict` refresh cookie for HTTPS and omits the refresh token from JSON. Local HTTP retains the JSON refresh token for development. The cookie refresh path rotates successfully.
- Nginx access logs now record path without query strings. SignalR's query-string access token did not appear in logs after live WebSocket connections. Only Nginx publishes a host port; internal API, RabbitMQ console and other infrastructure remain private.
- Added the [demo release runbook](../runbooks/demo-release.md) covering startup, temporary URL, synthetic test data, security checks, shutdown without volume deletion, CI and backup. No tunnel hostname, password or token is committed. GitHub Actions builds/tests but does not deploy to this host.

## Acceptance evidence

- [x] Source commit `95433a86ba3af37f6826d5d6577cba552d94dfe5` passed [CI run 48959665667](https://github.com/ngok0495-beep/CV/actions/runs/48959665667): .NET 10 validation/build/tests, Angular build/browser tests, NuGet/npm scans, Compose smoke, all Phase 0–14 regression and Phase 15 banner, HTTP/HTTPS refresh-cookie rotation and Nginx token-log guard. The CI stack was stopped without deleting volumes.
- [x] Cloudflare `cloudflared` 2026.12.0 portable executable created a Quick Tunnel to `127.0.0.1:8080`. HTTPS returned the Angular page and banner. The first provisioning attempt returned Cloudflare HTTP 429; a later retry succeeded. The random URL was not written to the repository.
- [x] Through the HTTPS tunnel, the four-role integration created only `example.test` test accounts and verified Admin, User, Driver and Employee access, role denial, Audit correlation and safe fields. Booking through the tunnel reached CONFIRMED, issued an owner-only QR ticket, rejected anonymous QR access, accepted a signed mock webhook once, rejected an invalid signature and rejected a mismatched amount. All payment actions used the sandbox mock.
- [x] A paused synthetic tracking trip was resumed by its Driver for realtime tests and returned to PAUSED afterward. The HTTPS WebSocket reconnect test advanced sequence 22 → 23, recovered latest state and measured a maximum event lag of 84 ms, below the requested 3–4 seconds. A separate 20-connection broadcast reached 20/20 WebSockets with maximum lag 188 ms. The 20 connections used the same authorized Admin token; this is a connection test, not a 20-user tunnel load claim.
- [x] HTTPS login returned a refresh cookie with `Secure`, `HttpOnly` and `SameSite=Strict`, and no JSON refresh token. HTTP local login retained the JSON response. Live Nginx access logs contained `/hubs/tracking` paths but no `access_token=` after the reconnect and 20-connection tests. The temporary test fixture token file was removed.

## Limits and handoff

The Quick Tunnel is a temporary development link with no uptime guarantee; it is not production hosting. Cloudflare documents a 200 in-flight request limit and no SSE support. The frontend uses WebSocket with Long Polling fallback; SSE is not used. The Phase 14 20 VU/15-minute load test ran locally, and the tunnel was not stress tested. All test accounts, trip positions and payments were synthetic. Existing service volumes and personal data were not replaced or exported. Open production-hardening items from Phase 14 remain: anonymous/background Audit, cross-gRPC/broker tracing, circuit/consumer telemetry and a verified backup of real service data under operator control.

The V3 demo release criteria passed on source commit `95433a8` and CI run 48959665667. The temporary tunnel is currently maintained by a foreground process for preview; its URL changes when restarted. This audit is the Phase 15 handoff record.
