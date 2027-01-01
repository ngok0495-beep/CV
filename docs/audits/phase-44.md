# Phase 44 — Real Stripe sandbox Checkout and refund

Date: 2027-01-01. Scope: local demo only. No production deployment or live charges.

## Delivered

- Configured the ignored `.env.demo` with the user's `sk_test_` key, a matching Stripe CLI webhook signing secret, and the local return URL. No key or webhook secret is committed.
- Added an outbound Docker network only to `payment-api`. The existing `backend` network remains internal, and Payment publishes no host port. This fixes `NameResolutionError` when the service calls `api.stripe.com`.
- Logged safe Stripe checkout failure details (HTTP status, Stripe error code/parameter, or response rejection reason) to make provider failures diagnosable without printing API keys.
- Redacted the webhook secret from the terminal output of `scripts/start-stripe-test.ps1`. This script obtains the signing secret using the same test key as Payment, refreshes the local Payment container, and keeps the Stripe CLI webhook forwarder running.

## Verification

- Stripe API authenticated the configured test key. The test key belonged to a different Stripe account than the CLI's prior OAuth selection, so the CLI listener was started with `STRIPE_API_KEY` from `.env.demo`; its webhook secret was refreshed for that account.
- `docker compose --env-file .env.demo -f compose.demo.yml config -q` passed. The Payment container joined `backend` and `payment_egress`; the web at `http://127.0.0.1:8080/` returned HTTP 200.
- A webhook without a Stripe signature returned HTTP 401.
- Booking `1568`: Payment created a genuine `checkout.stripe.com` test Checkout. A synthetic test card completed payment in a headless browser; Stripe CLI forwarded `checkout.session.completed`, and the webhook returned HTTP 200. Booking became `CONFIRMED`, Payment became `STRIPE_TEST/SUCCEEDED`, the seat became `BOOKED`, and an `ISSUED` ticket's owner-scoped QR returned SVG.
- Booking `1569`: a second genuine test Checkout completed; customer cancellation requested a full refund. Stripe API reported a `succeeded` test refund of 180,000 VND. Payment and Booking reached `REFUNDED`, Ticket became `VOIDED`, and the seat returned to `AVAILABLE` without a booking owner.
- `.NET 10` solution build passed with 0 warnings/errors; 9 architecture tests passed. `git diff --check` passed.

## Local operation

With Docker Desktop running and `.env.demo` configured, start the stack with `docker compose --env-file .env.demo -f compose.demo.yml up -d`. Run `./scripts/start-stripe-test.ps1` in a separate PowerShell terminal and leave it open while testing payments; it forwards Stripe webhooks to local Nginx. Then browse `http://127.0.0.1:8080/`. All transactions in this phase used Stripe test mode and synthetic customer/card data.

The Stripe Checkout page still displays the account name `Hotel`. Renaming the Stripe account is a Dashboard setting and was not changed by the CLI or the project code.
