# D32 — Reporting projections and reconciliation

Date: 2026-12-10. Status: accepted for Phase 12.

## Decision

Reporting owns `reporting_db` and consumes Booking, Payment, Ticket and Employee events through RabbitMQ/MassTransit with a transactional inbox. A private, API-key protected source outbox feed provides historical replay and recovery after Reporting or the broker is unavailable. Reporting stores a normalized event ledger containing only IDs, amounts, currency, status and timestamps; it does not copy customer names, phone numbers, QR values, tokens or payment credentials.

The worker advances a per-source cursor in the same transaction as the inbox and ledger write. Event ID uniqueness prevents duplicate application. Booking and Payment facts use event time and event ID to reject older updates. Ticket issuance/check-in and shift clock-in/out can arrive in either order. An Admin rebuild replays the normalized ledger into projection tables under a database lock, so it does not charge revenue twice.

Revenue uses the latest Payment state: gross completed payments minus full refunds. A private Payment aggregate endpoint supplies the independent source total by UTC period and currency; Reporting reports the difference without reading Payment's database. A guarded Payment startup backfill emits the missing current-state event for legacy completed/refunded rows. Existing HTTP outbox consumers keep receiving `bookings.upserted` and `ticket.checked_in` through dual delivery while Reporting receives them through RabbitMQ.

Admin can query revenue, trip statistics, reconciliation and rebuild. Employee can read only a shift they own at their current operator. Driver statistics use Dispatch's private assignment summary and the driver's current operator scope, joined with projected ticket counts. All public routes validate role and live Auth session. The Employee UI uses the new shift projection; the Admin dashboard remains in Phase 13.

## Consequences

- Booking and Payment do not depend on Reporting availability. Revenue reads survive a Payment outage; a live reconciliation request returns 503 until Payment recovers.
- Projection data is eventually consistent. The API exposes an unmatched-payment count so a missing Booking fact is visible.
- Payment's current table is the source for reconciliation. Refunds are full refunds in the current Payment model; partial refunds are not represented.
- Redis cache-aside and cache-loss verification remain in the Phase 12–13 pattern backlog. Phase 12 report reads use PostgreSQL directly, so cache loss cannot change amounts.
