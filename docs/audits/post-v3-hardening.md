# Post-V3 hardening audit: Auth session circuit

Updated: 2026-12-13. This is a follow-up to the accepted Phase 15 demo, not a new numbered phase. All checks below use synthetic accounts and the mock environment.

## Changes

- Shared Auth session validation now opens a process-local circuit after five consecutive network errors, timeouts, HTTP 5xx responses or HTTP 429 responses. The circuit stays open for 10 seconds, rejects protected requests with 401 while open, permits one recovery probe, and closes when Auth responds. Normal 401/403 session responses do not count as infrastructure failures.
- The User service now calls the shared session validator instead of its separate implementation. Protected endpoints in the other services already use the shared validator.
- Each API host exposes circuit state and counters at `/internal/metrics/auth-session` behind the internal API key. Nginx denies this path publicly with 404.
- CI creates a synthetic User account, stops Auth, checks fail-closed and short-circuit behavior, restarts Auth, and checks recovery. The existing public-path security probe now includes the new metrics path.

## Evidence

- [x] Local .NET 10 Docker build of the changed User service passed. The other service images were built with the shared validator before the local fault test.
- [x] Local synthetic User test: Auth outage produced five upstream failures, then two short-circuited requests; all seven protected requests returned 401. After Auth restarted, the protected profile returned 200 and circuit state was `CLOSED` with zero consecutive failures.
- [x] Invalid internal API key returned 401; public Nginx request to `/internal/metrics/auth-session` returned 404. Node script syntax and Git whitespace checks passed.
- [x] Source commit `cf88c28` passed [CI run 49058375080](https://github.com/ngok0495-beep/CV/actions/runs/49058375080): .NET 10 validation/build/tests, Angular build/browser tests, dependency scans, Compose and all Phase 1–15 regression, the new Auth outage/recovery test, and MassTransit compatibility. The CI stack stopped without deleting volumes.

## Limits and next work

Circuit state is process-local and resets on service restart. The API-key protected counters are an internal diagnostic endpoint, not Prometheus instrumentation or an alert. Consumer retry and dead-letter telemetry, anonymous login and background-worker Audit coverage, and cross-gRPC/broker tracing remain open. A verified backup of real service data requires an operator-controlled procedure; this work did not access or export personal data. The Quick Tunnel is temporary, and this audit does not claim production release readiness.
