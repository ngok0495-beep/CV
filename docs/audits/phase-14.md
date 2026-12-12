# Phase 14 audit (accepted for demo hardening)

Updated: 2026-12-12. Phase 13 was accepted by CI run 48696049033. Phase 14 covers the public boundary, security checks, broker recovery, isolated backup/restore, gRPC failure and contract behavior, and measured local load.

## Changes

- Nginx returns 404 for internal API, metrics, gRPC and infrastructure console paths. Compose validation requires an internal backend network and exactly one host port, Nginx on `127.0.0.1:8080`. The Auth 60/minute per-IP, per-route limit remains; the Gateway aggregate ceiling was raised from 1,200 to 1,800/minute after load revealed it was too close to 20 requests/second.
- The Booking gRPC probe covers valid snapshot, payable guard, invalid API key, expired deadline and `Unavailable`/`DeadlineExceeded` during an intentional Booking outage. The existing Phase 3 test still exercises 100 requests for one seat and same-key idempotency.
- The MassTransit probe sends a synthetic poison event through finite retries into `ticket-integration-v1_error`, then republishes a corrected source payload with the same event ID. The Ticket inbox accepts it once. CI records the event ID and outcome. No public replay route was added.
- `scripts/backup-restore-phase14.sh` creates only two guarded temporary databases, dumps three synthetic rows with PostgreSQL custom format, restores them into the second database, compares checksums and removes both. The [runbook](../runbooks/backup-restore.md) describes private service backups and isolated verification. Existing service databases and the demo volume were not dumped, replaced or deleted.

## Acceptance evidence

- [x] Source commit `a8750f64899cc3e99cbe33bca45215d00ec6ce36` passed [CI run 48956364311](https://github.com/ngok0495-beep/CV/actions/runs/48956364311): .NET 10 build/tests for 23 projects, frontend build/browser tests, NuGet/npm security checks, Compose and Phase 0–13 regression, Phase 14 security, gRPC fault, DLQ/replay, synthetic restore, 30-second k6 smoke and 20-seat hold, then MassTransit compatibility. The 20 distinct-seat CI holds passed with p95 251.18 ms and 0 errors.
- [x] Local public `127.0.0.1:8080` probe passed blocked-path 404, anonymous Admin 401, User Admin 403, cross-origin refresh rejection with no permissive CORS header, and Auth rate limit 429 after 60 requests. `docker ps` showed only `cv-nginx-1` publishing `127.0.0.1:8080`; Compose checker passed. A tracked-file scan found no common private-key, GitHub token, payment key or AWS access-key patterns, and `.env.demo` is ignored.
- [x] Local gRPC deadline, invalid key and outage probes passed; Booking restarted. Synthetic restore matched three rows and checksum, and the two temporary databases were absent afterward. No personal data was used in either test.
- [x] Local Phase 3 regression on a new synthetic trip passed 100 simultaneous requests for one seat with exactly one successful hold. The separate k6 hold burst accepted 20/20 distinct seats and confirmed all 20 as held; p95 was 459.08 ms while the first read load was running.
- [x] **Final isolated 15-minute local k6 run:** 20 VU, 8,980 iterations, 17,960 HTTP requests, 19.91 requests/second. Search p95 6.72 ms; seat read p95 5.78 ms; 0 failed requests and 0 failed checks. Both p95 values are below 500 ms, and the error rate is below 1%. Workload was public search plus seat reads with two-second think time; holds were measured separately. Docker Desktop allocated 16 CPUs and 15.22 GiB RAM. A during-load `docker stats` snapshot showed 21 demo containers using about 1.61 GiB in total; Trip API 112 MiB, Gateway 73 MiB, PostgreSQL 149 MiB. Sample CPU was 2.48%, 2.57% and 4.28% respectively. These are samples, not maxima.

## Investigation and limits

The first 15-minute run at the old Gateway ceiling served 17,960 requests with 0.52% HTTP failures while security and hold probes also ran on the same stack. Nginx recorded 429 responses. The 1,200/minute ceiling left almost no room above the measured 19.91 requests/second baseline. After raising it to 1,800/minute and running k6 alone, the second full run had zero failures. The CI source run passed after this change.

The security probe checks local HTTP and static cookie/CORS behavior; full HTTPS browser behavior and four-role tunnel E2E remain Phase 15. The load represents synthetic public read traffic on one host, not a four-role production mix. The backup rehearsal uses only synthetic data, not existing service data. The tracked-file secret pattern scan does not cover every possible credential format. Central Audit still excludes anonymous login failures and worker activity; correlation does not cross every gRPC/broker hop, and circuit/consumer retry telemetry is not exported. These are recorded follow-ups before a production release, not claims of completed coverage.

## Phase handoff

The Phase 14 demo hardening checklist and acceptance load gates passed on source commit `a8750f6` and CI run 48956364311. This file is the handoff record. Phase 15 has not started.
