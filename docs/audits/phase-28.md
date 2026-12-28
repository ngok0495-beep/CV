# Phase 28 — Customer booking history

Date: 2026-12-28. Scope: local web demo. No production deployment or data-volume changes.

## Delivered

- Added owner-scoped `GET /bookings/me` with the same active-session validation as `GET /bookings/{id}`. It returns the customer's 100 newest bookings, including pending, confirmed, cancelled and refunded states.
- Added a Gateway route and a booking-history section in the customer web dashboard. Ticket history remains below it, so a refunded or expired booking is still visible even when it has no valid ticket.
- Replaced the old phase-by-phase README with a current architecture diagram, 15-service map, demo screenshot, local run instructions and an explicit remaining-work list. The chronological phase record stays in `docs/audits/` and Git history.

## Verification

- `dotnet test BusBooking.sln --no-restore`: 8 passed after adding the proxy client-address regression test.
- Angular headless tests using Edge: 13 passed, including a history rendering test.
- `npm run build`: passed.

## Runtime limit

Docker Desktop remained unavailable. The endpoint needs an authenticated demo request after the stack starts.

[CI run 52249096326](https://github.com/ngok0495-beep/CV/actions/runs/52249096326) later passed the full Compose build and existing booking contracts. The new `GET /bookings/me` remains covered by compilation and the Angular history test; an explicit owner-scope integration test is still pending.
