# Synthetic demo data and header update

Updated: 2026-12-13. This is a follow-up to the booking UI milestone; it does not change the Phase 18 trace continuity scope.

## Changes

- Moved the demo disclosure from the yellow strip above the header to a quiet page footer. The page continues to identify synthetic data, simulated GPS and sandbox payment. The Phase 15 disclosure check remains in place.
- Expanded `scripts/seed-demo-routes.mjs` to 34 route pairs across 23 cities. For each pair it targets three daily departure hours on four future dates. Each departure slot has a dedicated synthetic vehicle with 20 seats so long trips do not overlap on one bus.
- Added `scripts/seed-demo-routes.ps1` to run the seed on the private Compose network using existing ignored local demo credentials. Re-running checks existing operators, stations, routes, buses, seat layouts and trip departure timestamps before creating anything.

## Local acceptance evidence

- [x] First seed added 34 routes, 102 vehicles and 408 trips; each trip has 20 seats, for 8,160 new trip seats.
- [x] Second seed run added 0 routes, 0 vehicles and 0 trips.
- [x] The local database now has 522 trips, including 416 future trips, and 8,443 trip seats. Existing records and volumes were retained.
- [x] Public search for Hà Nội → Đà Nẵng on 2026-12-14 returned three scheduled trips, each with 20 available seats. `GET /trips/locations` returned 35 upcoming route pairs.
- [x] Angular production build and all four headless browser tests passed. The rebuilt local Nginx preview at `http://127.0.0.1:8080/` shows the header without the yellow strip.
- [x] Source commit `c1c0d7b` passed [CI run 49098715701](https://github.com/ngok0495-beep/CV/actions/runs/49098715701): .NET 10 build/tests, Angular build/browser tests, Compose smoke, Phase 1–17 regression and broker compatibility.

## Limits

The timetable, fare and route distances are illustrative. The seeder writes only synthetic demo catalog, fleet and trip data. It does not modify personal profiles, bookings or payment records. The sample schedule uses UTC dates and hours as defined by the Trip search API; displayed clock times depend on the browser time zone.
