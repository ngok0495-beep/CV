# Phase 5 audit (accepted)

Scope: Ticket service, QR issuance, Notification consumer, replay safety and E2E V1. Accepted on 2026-12-05 after CI passed.

Before migration, Booking and Notification `pg_dump -Fc` archives were copied to ignored `.repo-git/backups/phase5-booking-before.dump` (180403 bytes) and `phase5-notification-before.dump` (8369 bytes); `pg_restore -l` read both. A new Ticket database and service role were created with a separate randomly generated secret. Existing databases and volumes were retained.

## Checklist and evidence

- [x] Ticket service is the eighth demo service and uses its own database. The existing 14-container Compose stack starts; PostgreSQL, RabbitMQ, Redis and Mailpit report healthy.
- [x] `.NET 10` solution build passed with zero warnings/errors; Architecture.Tests 4/4, Compose syntax and Node script syntax passed. QRCoder 1.9.0 restored; the solution NuGet advisory scan reported no findings.
- [x] Booking 838 became `CONFIRMED`, Ticket inserted one ticket (ID 6) with a 64-character token hash, and the owner received an SVG QR. Anonymous access returned 401 and another User received 404. Five replay events with new IDs left one ticket.
- [x] Notification was stopped before confirmation. After restart, its delivery job reached `SENT`; Mailpit held exactly one ticket message for the test User. Existing confirmed bookings were backfilled into Ticket without changing them. Refunded bookings 708 and 833 had zero tickets.
- [x] Local MassTransit 8.5.12 cutover: Payment `payment.*`, Booking `booking.confirmed` and Ticket `ticket.issued` use RabbitMQ; the HTTP publisher excludes those event types. Booking 839 traversed Payment → Booking → Ticket → Notification, and the Booking broker outbox row was delivered. RabbitMQ was stopped after checkout for booking 840: Payment recorded `SUCCEEDED` with one pending outbox event while Booking remained `AWAITING_PAYMENT`; after restart Booking became `CONFIRMED`, Ticket issued one ticket and Notification sent. Ticket was killed before confirmation of booking 841: Booking became `CONFIRMED` while Ticket had zero tickets; after Ticket restarted one ticket and one notification appeared. Five distinct `booking.confirmed` events published through RabbitMQ for booking 839 added five inbox markers but left one ticket.
- [x] CI restore/build/test, Compose, Phase 0–5 integration, Notification outage recovery, QR ownership and NuGet advisories passed on `phase5/ticket-notification` at commit `49e7728` in [run 47451609153](https://github.com/ngok0495-beep/CV/actions/runs/47451609153).
- [x] The same CI run repeated the RabbitMQ business-stream broker outage, Ticket crash and five-event replay tests.

Phase 5 is accepted. D25 records the ticket identity and notification delivery choices. Phase 6 may start.

## Booking gRPC and CI rerun

- [x] Booking gRPC V1 serves `GetPayableBooking` and `GetBookingSnapshot` on private HTTP/2 port 50053. Payment checks owner, amount, status and hold expiry before checkout; Ticket retries snapshot verification and stores `booking_verified_at`. The local .NET 10 solution build passed with zero warnings/errors, three Compose images rebuilt, and `BookingGrpc.Probe` passed snapshot, non-payable and invalid-key checks for confirmed booking 839. Ticket 12 has a non-null verification timestamp.
- [x] CI run 47451609153 proved a positive checkout through Payment's gRPC client and Ticket snapshot verification.

CI run 47449788412 failed in the Phase 5 fault script after QR, replay, Mailpit and RabbitMQ replay checks passed. The `pay-only` Node container lacked `INTERNAL_API_KEY`, so the script's required-env assertion stopped the test before the broker outage was assessed. Both `pay-only` invocations now pass the key. A new CI run is required for acceptance.

CI run 47450810872 passed the Booking gRPC probe, positive checkout, Ticket verification, Notification recovery, RabbitMQ outage and broker replay. Its consumer-crash test restarted Ticket and immediately queried through Gateway; Gateway returned a transient 502 while Ticket started, causing the test helper to fail before polling. The Ticket poll now treats 502/503 as temporary unavailability and retries. That run failed and was superseded by the successful run below.

The corrected [CI run 47451609153](https://github.com/ngok0495-beep/CV/actions/runs/47451609153) completed successfully. All Phase 5 acceptance criteria above now have CI and local evidence.
