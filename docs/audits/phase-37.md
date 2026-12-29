# Phase 37 — Integrated verification and release readiness

Date: 2026-12-29. Scope: local demo integration, reporting projection, payment refund retry, CI fixtures and documentation.

## Delivered

- Added repeatable local integration checks for customer cancellation with full and partial refunds, employee cancellation review, Admin trip cancellation with bulk refunds, sale gating, and driver replacement.
- Fixed Reporting's payment event parameter binding so successful and refunded payments update the materialized payment view correctly. The partial refund check verifies that net trip revenue retains only the cancellation fee.
- Made duplicate refund requests with the same amount return success after an already completed refund. This lets a retried cancellation worker finish after a timeout without issuing a second refund.
- Kept the accepted assignment sale rule enabled in every normal environment. CI may explicitly enable legacy unassigned fixtures only when `DOTNET_ENVIRONMENT=CI` and `TRIP_CI_UNASSIGNED_FIXTURES=true`; the CI Compose workflow sets both values. Demo and production Compose defaults keep the sale rule enabled.

## Verification

- `dotnet build BusBooking.sln --no-restore -v:q`: passed, 0 warnings and 0 errors.
- `dotnet test BusBooking.sln --no-build -v:q`: 9 passed.
- `docker compose --env-file .env.demo -f compose.demo.yml config --quiet`: passed.
- `node scripts/integration-phase30.mjs`: full refund, ticket void and seat release passed.
- `node scripts/integration-phase30.mjs --partial`: 10% fee and 90% refund passed; Reporting showed the correct net revenue.
- `node scripts/integration-phase31.mjs`: employee request, Admin approval, refund and ticket void passed.
- `node scripts/integration-phase32.mjs`: two paid bookings refunded, tickets voided and dispatch assignment released after Admin trip cancellation.
- `node scripts/integration-phase33-gate.mjs`: accepted trip open and unassigned trip closed.
- `node scripts/integration-phase33-replace.mjs`: sale closed during replacement and reopened after the replacement driver accepted.
- Local demo gateway at `http://127.0.0.1:8080/` returned 200. No production deployment.

The local integration scripts use ignored synthetic demo credentials in `scripts/.role-demo-credentials.json` and do not access personal data.
