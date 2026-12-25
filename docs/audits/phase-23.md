# Phase 23 audit: local RabbitMQ and Redis activation

Updated: 2026-12-25. Scope: local Docker demo. No production deployment, volume deletion, or personal-data change.

## Existing integration

- RabbitMQ/MassTransit already publishes business events through a PostgreSQL outbox and consumes them through inbox handlers. Booking, Ticket, Notification, Tracking, and Reporting have dedicated integration queues.
- Redis already backs the versioned Admin trip-report cache. PostgreSQL remains the reporting source, and the report endpoint falls back to it when Redis is unavailable. Seat holds and payments remain in their owning PostgreSQL databases.

## Local verification

- [x] Pulled the Compose images `rabbitmq:4.1-management-alpine` and `redis:7-alpine`.
- [x] Recreated only the RabbitMQ container from the pulled image after finding that its old container still referenced an earlier image. The named broker volume remained attached; all five consumers reconnected and the broker became healthy.
- [x] Started the existing Compose stack without removing volumes. The demo web returned HTTP 200 at `http://127.0.0.1:8080/`.
- [x] Redis returned `PONG`. Its key count increased from 0 to 1 after an authenticated synthetic Admin trip-report request returned HTTP 200.
- [x] RabbitMQ listed `booking-integration-v1`, `ticket-integration-v1`, `notification-integration-v1`, `tracking-integration-v1`, and `reporting-integration-v1`, each with one consumer and zero queued messages.
- [x] The synthetic Phase 4 payment integration passed before and after the RabbitMQ container refresh: signed sandbox webhook, Booking confirmation, and Trip seat commit.

## Run again

From the repository root, run `docker compose --env-file .env.demo -f compose.demo.yml up -d`. The local web is `http://127.0.0.1:8080/`. Check Redis with `docker exec cv-redis-1 redis-cli PING` and RabbitMQ consumers with `docker exec cv-rabbitmq-1 rabbitmqctl list_queues name consumers messages --formatter=table`.
