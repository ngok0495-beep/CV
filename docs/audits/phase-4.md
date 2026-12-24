# Phase 4 audit (accepted)

Scope: sandbox checkout, signed webhook, duplicate and late provider events, Booking payment saga, Trip seat commit and compensating refund. Ticket issuance belongs to Phase 5.

Before migration, `pg_dump -Fc` archives for Payment and Booking were copied from the running PostgreSQL container to ignored `.repo-git/backups/phase4-payment-before.dump` and `phase4-booking-before.dump`. `pg_restore -l` read both archives. No database or volume was deleted.

## Checklist and evidence

- [x] Payment migration adds checkout metadata, provider event inbox and refund idempotency without removing existing rows. Booking migration adds payment inbox and refund states. Compose starts both services on the existing volume.
- [x] `.NET 10` solution build passed with zero warnings/errors; Architecture.Tests passed 4/4; Compose syntax and Docker image build passed locally.
- [x] Local sandbox flow: User-owned booking created at 200000 VND, repeated checkout returned the same payment URL, anonymous checkout returned 401, sandbox confirmation led to `CONFIRMED` and one `BOOKED` seat. Wrong webhook signature returned 401, duplicate transaction was accepted without a second effect, mismatched amount returned 409.
- [x] Local late payment: hold and booking for booking 708 were advanced past expiry in test data; both became `EXPIRED`, A4 became `AVAILABLE`. A correctly signed late webhook was accepted twice, Booking moved to `REFUND_PENDING`, then Payment and Booking reached `REFUNDED` with exactly one refund after a SQL conflict-target bug was fixed. The pending inbox event retried and recovered without deleting it.
- [x] Stopped Booking before a signed late webhook for booking 833/payment 8; Payment retained its outbox delivery while Booking was unavailable. After restart, Booking and Payment reached `REFUNDED`, and Payment had exactly one refund. Trip had already released the seat. No Ticket service is running in this phase.
- [x] Commit `61935c8` on `phase4/payment-saga` passed [GitHub Actions run 47381048059](https://github.com/ngok0495-beep/CV/actions/runs/47381048059). The successful job covered .NET restore/build/unit tests, Gateway/proto, NuGet advisories, Angular build/test/npm audit, Compose smoke, Phase 0–4 integration, Payment/Booking fault recovery, and MassTransit v8 with PostgreSQL/RabbitMQ.
- [x] Ingress probes returned 404 for `/internal/checkouts`, `/internal/refunds`, `/payments` and `/refunds`; `/payments/8` returned 401 without JWT; an invalid sandbox token returned 404. The webhook route was reachable and rejected an invalid signature with 401 in the integration script.

Phase 4 acceptance criteria are met on this branch. D24 records the mock provider and the current outbox transport. The runner reported a non-blocking Node.js 20 deprecation annotation for `actions/*@v4`. Phase 5 starts separately and must not infer Ticket issuance from a confirmed Booking until its own tests pass.
