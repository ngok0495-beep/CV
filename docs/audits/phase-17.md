# Phase 17 audit (anonymous and worker Audit accepted)

Updated: 2026-12-13. Phase 17 follows the accepted Phase 16 messaging diagnostics. All acceptance traffic uses synthetic accounts and events.

## Changes

- Auth queues an `audit.activity` event for a failed anonymous `POST /auth/login` that returns 401. The event records actor ID `0`, role `ANONYMOUS`, route, status and correlation ID. It does not record email, password, request body or IP address.
- The shared MassTransit inbox queues a `SYSTEM` Audit event for a successfully committed business event in the same transaction as the inbox effect. It records the broker event ID as correlation and the business aggregate ID as target. Duplicate delivery does not queue another worker Audit event.
- Audit accepts actor ID `0` only for the defined anonymous login failure or broker-worker event shapes. Admin Audit filters now support `ANONYMOUS`, `SYSTEM` and actor ID `0`; the append-only schema and Admin-only query gate remain in place.
- CI checks failed login delivery, absence of credentials in the Audit result, worker delivery and one-effect replay of the same broker event ID.

## Acceptance evidence

- [x] Local .NET 10 Docker builds of Auth, Audit and Ticket passed. A synthetic unknown `example.test` login returned 401 and appeared once in central Audit without email or password.
- [x] Source commit `cc0775e` passed [CI run 49063458186](https://github.com/ngok0495-beep/CV/actions/runs/49063458186): .NET 10 build/tests, Angular build/browser tests, dependency scans, Compose, Phase 1–16 regression and MassTransit compatibility. The new test observed one anonymous failure Audit event and one worker Audit event; publishing the same broker event ID again still produced one worker Audit event. CI stopped its stack without deleting volumes.

## Limits and handoff

Worker correlation currently identifies the source broker event. It does not yet carry the initiating HTTP correlation through every gRPC/broker hop. The worker Audit event covers successful business event commits; rejected poison attempts are counted by Phase 16 diagnostics and the RabbitMQ error queue. A real-data backup remains an operator-controlled task and was not attempted. Phase 18 will address selected cross-channel trace continuity. This phase does not declare a production release.

Phase 17 acceptance is complete. Phase 18 may start after this audit.
