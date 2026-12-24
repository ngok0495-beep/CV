# D34 — Phase 14 boundary, recovery and load verification

Date: 2026-12-12. Status: accepted for the Phase 14 demo scope.

## Decision

The demo keeps one public entry point: Nginx on loopback port 8080. The backend Docker network remains internal, and every service other than Nginx has no published host port. Nginx explicitly returns 404 for internal API, metrics, gRPC and common infrastructure console paths. Runtime tests use the ingress network; Compose validation checks the network and port structure before startup.

JWT bearer authorization is checked at the Gateway and in service handlers. Auth limits each sensitive route to 60 requests per minute per source IP and route. The Gateway ceiling is 1,800 requests per minute, leaving headroom above the observed 20 requests per second load while keeping an aggregate limit. Cross-origin JavaScript receives no permissive CORS header. HTTPS refresh cookies use `Secure`, `HttpOnly` and `SameSite=Strict`; local HTTP clients send refresh tokens in JSON. The Phase 14 security probe checks a cross-origin refresh request without a session, role isolation and rate limiting.

MassTransit keeps five retries spaced two seconds apart. A poison integration event reaches the consumer's `_error` queue after retries; replay is an explicit action using a corrected source payload and the original event ID. The consumer inbox makes another delivery of that ID harmless. Invalid messages are not automatically replayed. The CI probe exercises the error queue and corrected delivery on an isolated CI stack.

PostgreSQL backup uses custom-format `pg_dump`; verification restores into a separate database and compares content. The automated test uses only synthetic rows and refuses to touch pre-existing fixture database names. The operational procedure is in `docs/runbooks/backup-restore.md`.

Performance is measured with k6 at 20 VU for 15 minutes for public trip search and seat reads, plus a separate 20 VU burst where each VU holds a distinct synthetic seat. The existing 100-request same-seat race checks contention correctness independently. The acceptance report records measured p95, error rate, throughput and Docker resource snapshots. CI runs shorter smoke checks; the full duration is a local Phase 14 gate.

## Limits

- The configured rate limits are demo ceilings; revisit them if the measured workload changes.
- The tracked-file secret pattern scan is a guard for common key formats. It does not replace credential rotation or review of external secret stores.
- The backup fixture proves the procedure but does not constitute a backup of existing demo service data. Operational backups remain the operator's responsibility.
- The Phase 14 load represents one local host and synthetic data. It does not predict Quick Tunnel latency or production capacity.
- Central Audit still excludes anonymous login failures and background worker actions. Correlation does not yet cross every gRPC and broker hop. Circuit state and consumer retry metrics are not exported. These remain explicit follow-up work before a production release.
