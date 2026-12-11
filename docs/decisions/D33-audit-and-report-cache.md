# D33 — Central Audit, correlation and Reporting cache

Date: 2026-12-11. Status: accepted for Phase 13.

## Decision

Audit is the fifteenth business service and owns `audit_db`. The Gateway accepts a valid UUID `x-correlation-id` or generates one, forwards it to the destination and returns it in the response. Authenticated HTTP activity is recorded by a shared service middleware after the response is known. Each source stores an `audit.activity` event in its own PostgreSQL outbox; a separate audit publisher sends it to Audit's private HTTP inbox. The business outbox publisher excludes audit events, so an Audit outage cannot hold up Booking, Payment or other event delivery.

The event contains actor ID, one of the four roles, HTTP method, route template, numeric target ID when present, response status, source, time and correlation UUID. It does not contain request/response bodies, query strings, email, phone, QR, token, payment credentials or the actual URL path. Audit inserts one row per event ID and a linked `security_events` row for authenticated error responses. Database triggers reject updates and deletes on both tables. Only a live Admin session can read the time-bounded, paginated event list with actor, target, role, source and correlation filters.

The Admin view combines Reporting revenue/trip/reconciliation data with the central Audit list. Reporting's trip-statistics endpoint uses Redis cache-aside. Its key includes a PostgreSQL projection version bumped in the same transaction as each accepted event and rebuild. A 30-second TTL removes unused versions. Redis errors fall back to the PostgreSQL projection; revenue and Payment reconciliation always read their authoritative stores.

## Consequences and limits

- A stopped Audit service leaves durable source outbox rows; delivery resumes and the inbox prevents duplicate audit rows. Report reads do not depend on Audit.
- A stopped or emptied Redis cache changes only trip-report latency. The versioned key prevents serving an older projection after a committed event or rebuild.
- Anonymous login failures and background worker actions are not yet in central Audit. Existing Auth security events and Tracking action logs remain in their source databases. The correlation UUID follows a Gateway HTTP request into its destination service; tracing through gRPC and asynchronous business events remains a Phase 14 hardening task.
- The Redis implementation uses the .NET 10.0.16 [distributed cache package](https://www.nuget.org/packages/Microsoft.Extensions.Caching.StackExchangeRedis/10.0.16) and [StackExchange.Redis 3.5.0](https://www.nuget.org/packages/StackExchange.Redis/3.5.0).
