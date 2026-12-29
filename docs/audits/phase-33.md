# Phase 33 — Sale readiness and driver reassignment

Date: 2026-12-29. Scope: Trip, Dispatch, Gateway, Admin web and synthetic demo seed.

## Delivered

- Trip search, available locations, seat display, seat hold and hold commit require an accepted assignment matching the trip's vehicle and operator. A newly created trip stays unavailable for sale until a driver accepts.
- Admin can replace the driver on an active assignment before departure. Dispatch validates the replacement driver's eligibility and operator, cancels the previous assignment, frees its reservations, creates a new assignment and reservation atomically, and records the transition. Sales close while the new assignment is pending, then reopen when the new driver accepts.
- Admin trip cancellation now cancels dispatch assignment and frees driver/vehicle reservations. The cancellation event is also delivered to Tracking through RabbitMQ.
- The synthetic role seed now finds trips through Admin listing, assigns and accepts a varied, non-overlapping sample of future trips so customer demo search remains populated under the new rule.

## Verification

- `dotnet build BusBooking.sln --no-restore -v:q`: passed, 0 warnings.
- `npm run build`: passed.
- `node --check scripts/seed-demo-role-accounts.mjs`: passed.
- No production deployment.

## Next phase

Admin management UI for operators, routes, vehicles and trips.
