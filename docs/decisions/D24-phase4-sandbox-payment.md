# D24: Phase 4 sandbox payment and Booking compensation

Status: implementation under verification, 2026-12-04.

Payment owns payment attempts, signed provider events and refunds. The demo uses a **mock hosted checkout** and does not collect card details or claim integration with a real provider. `MOCK_PAYMENT_SECRET` is generated outside Git, must have at least 32 characters and signs webhook payloads as HMAC-SHA256 over `<unix timestamp>.<raw JSON body>`. Payment checks the signature, a five-minute timestamp window, transaction identity, amount and `VND` currency. The checkout token is a secret-derived opaque value; only its SHA-256 hash is stored. One checkout is permitted per booking.

Booking verifies the current User session and ownership before asking Payment for a checkout. The amount comes from Trip's hold snapshot in Booking. Payment records a successful sandbox event and its outbox event in one PostgreSQL transaction. Booking commits its inbox marker and a pending payment event in one transaction; its persisted worker uses the stable Trip hold identity to call `CommitHold`. After Trip confirms the hold, Booking commits `CONFIRMED` and its outbox event together. A retry of `CommitHold` after the hold's expiry is allowed when Trip already recorded `COMMITTED`; it cannot sell another seat.

If the payment is successful after the hold has expired or the booking is no longer payable, Booking moves to `REFUND_PENDING` and requests a refund with a stable operation ID. Payment records the refund once, updates the payment to `REFUNDED` and emits an event. Booking reaches `REFUNDED` when that event is processed. No Ticket is issued in Phase 4; Ticket issuance belongs to Phase 5.

D04 remains the messaging decision: MassTransit v8 and RabbitMQ are the selected asynchronous stack. This phase uses the existing PostgreSQL transactional HTTP outbox and inbox until a separately tested broker cutover. The same event stream is not published twice. A successful MassTransit compatibility probe is not evidence of a business-stream cutover.
