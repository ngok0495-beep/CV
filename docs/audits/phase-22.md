# Phase 22 audit: optional Stripe test checkout

Updated: 2026-12-24. Scope: local web checkout and payment service. No external deployment or personal-data migration.

## Changes

- Stripe Checkout test mode activates only when `STRIPE_TEST_SECRET_KEY`, `STRIPE_TEST_WEBHOOK_SECRET`, and `STRIPE_RETURN_BASE_URL` are set. Live keys are rejected. Without these values, the existing mock checkout remains available.
- Trip holds new seats for 40 minutes. A Stripe Checkout session expires five minutes before its hold, leaving time for webhook delivery. Stripe requires Checkout expiry to be at least 30 minutes after session creation.
- Payment creates one test Checkout session per booking with a provider idempotency key. It persists session ID and URL, verifies Stripe's signed raw webhook plus test mode, session identity, booking, VND amount, and currency, then emits the existing payment saga event. The browser return URL does not confirm payment.
- For a paid hold that cannot be committed, the existing Booking reconciliation path requests a Stripe test refund before Payment records `REFUNDED`. Refund requests use a stable idempotency key. Mock checkout endpoints reject Stripe payments.
- Nginx and Gateway expose only the Stripe webhook route; payment records and internal refund endpoints remain private.

## Verification

- [x] .NET 10 solution build passed with zero warnings/errors.
- [x] Five .NET tests passed, including Stripe webhook signature validation, changed body rejection, and live-key rejection.
- [x] Angular production build and eight browser tests passed using installed Microsoft Edge.
- [x] Compose configuration validated; Trip, Payment, Gateway, and Nginx rebuilt without deleting volumes. Nginx config validated and `http://127.0.0.1:8080/` returned HTTP 200.
- [x] Synthetic Phase 4 checkout, signed mock webhook, Booking `CONFIRMED`, Trip `BOOKED`, ownership, and replay integration passed on the rebuilt stack.
- [x] With Stripe variables absent, Stripe webhook returned 404 and mock checkout remained functional.
- [x] [CI run 51534381381](https://github.com/ngok0495-beep/CV/actions/runs/51534381381) passed the full .NET 10, Angular and Compose regression on source commit `a1d69cd`.
- [x] PR #9 merged the phase history through Phase 22 into repository default branch `main` (no `master` branch). No deployment workflow exists.
- [x] [CI run 51552392027](https://github.com/ngok0495-beep/CV/actions/runs/51552392027) passed the full regression on the `main` merge commit `c451049`.
- [x] After restarting the local demo stack, Redis returned `PONG`; an authenticated synthetic reporting query returned HTTP 200 and populated its Redis cache. RabbitMQ listed five integration queues, each with one consumer and no pending messages.
- [ ] Real Stripe test Checkout creation, signed delivery through Stripe CLI, and Stripe refund still require test credentials in the ignored local `.env.demo`. No live provider payment was claimed.

## Local Stripe test setup

Add `STRIPE_TEST_SECRET_KEY=sk_test_...`, `STRIPE_TEST_WEBHOOK_SECRET=whsec_...`, and `STRIPE_RETURN_BASE_URL=http://127.0.0.1:8080` to the ignored `.env.demo`. Obtain the `whsec_` value from Stripe CLI forwarding to `http://127.0.0.1:8080/payments/webhooks/stripe` or from a test webhook endpoint that can reach the local server. Recreate only `payment-api` with `docker compose --env-file .env.demo -f compose.demo.yml up -d --no-deps payment-api`, then open `http://127.0.0.1:8080/` and use a synthetic User booking. Never enter a live key or real card details in this demo.

The provider handshake remains unverified until those local keys and webhook forwarding are configured. The source changes and local mock regression are complete; this audit does not mark the external Stripe test as passed.
