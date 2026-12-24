# Phase 16 audit (messaging observability accepted)

Updated: 2026-12-13. Phase 16 extends the post-V3 hardening backlog after Phase 15 and the Auth circuit follow-up. It uses synthetic events only.

## Changes

- Added API-key-protected `/internal/metrics/messaging` to each API host. It reports outstanding HTTP and broker outbox counts, retry counts, maximum attempts, age of the oldest outstanding event, process-local consumer failure/processed/duplicate counters, and RabbitMQ error-queue depth when management is available. It returns aggregate counts, never event payloads.
- Aligned the outstanding-event query with the actual HTTP and broker publisher claim rules. Historical events already delivered through another channel are not counted as blocked work.
- Instrumented the shared MassTransit inbox consumer. Failed attempts increment before finite retry; successful or duplicate commits increment only after the transaction commits.
- Extended the poison/DLQ CI probe to require six failed consumer attempts, one message in the error queue, 401 for a bad internal key, and the existing corrected replay. Public Nginx denies the metrics path with 404.

## Acceptance evidence

- [x] Local Ticket image built with .NET SDK 10.0.405 and runtime 10.0.16. Internal metrics returned HTTP 200 and zero pending work on the preserved demo stack; public path returned 404. Node syntax and Git whitespace checks passed.
- [x] Source commit `b66da13` passed [CI run 49062073369](https://github.com/ngok0495-beep/CV/actions/runs/49062073369): .NET 10 build/tests, Angular build/browser tests, dependency scans, Compose, Phase 1–15 regression, Auth outage/recovery, and MassTransit compatibility. The synthetic poison event produced **6 failed consumer attempts and 1 error-queue message**; corrected replay passed. CI stopped its stack without deleting volumes.

## Limits and handoff

Consumer counters reset when the process restarts. Error-queue depth is `null` when RabbitMQ management cannot be queried and `0` when the queue does not exist. This endpoint is an internal diagnostic view; no alerting or Prometheus exporter has been configured. Anonymous Auth failure and background-worker Audit coverage, cross-gRPC/broker correlation, and an operator-controlled backup of real service data remain open. This phase does not access or export personal data and does not declare a production release.

Phase 16 acceptance is complete. Phase 17 may start from source commit `b66da13` plus this audit.
