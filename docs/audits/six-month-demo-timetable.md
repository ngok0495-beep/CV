# Six-month synthetic timetable audit

Updated: 2026-12-14. This follows the accepted booking UI and synthetic demo seed audits. It does not change the Phase 18 trace continuity scope.

## Changes

- Expanded the repeatable seed to 34 route pairs across 23 cities. Each pair has three departure hours on each sampled date: daily for the first two weeks, then weekly through day 180. Vehicles remain dedicated to a departure slot to avoid overlapping schedules.
- Added an exact plate-number filter to Admin Fleet vehicle listing. The seeder uses it to find older synthetic vehicles beyond the previous 100-row listing window and resume without duplicate plates. Phase 6 integration and OpenAPI cover the filter.
- Public Trip search and seat-map reads now exclude departures earlier than the current time. Upcoming location suggestions already had this guard. The Trip hold service also rejects holds once departure is too close.

## Local acceptance evidence

- [x] Seed added 3,570 new trips. The local demo now has 3,978 synthetic trips across dates from 2026-12-14 to 2027-06-12, with 20 seats per new trip.
- [x] Running the seeder again added 0 routes, 0 vehicles and 0 trips.
- [x] Public search for Hà Nội → Đà Nẵng on 2027-06-12 returned 3 trips. A past test route search returned 0, and its seat-map endpoint returned 404.
- [x] Local .NET 10 solution build passed with 0 warnings and errors; all 4 architecture tests passed. OpenAPI JSON and Node script syntax validated.
- [x] Source commit `4c5e999` passed [CI run 49205003485](https://github.com/ngok0495-beep/CV/actions/runs/49205003485): .NET 10 build/tests, Angular browser tests, Compose smoke, Phase 1–17 regression and broker compatibility.

## Retention boundary

Old trips are removed from customer-facing search and seat selection. They remain in storage when they may be referenced by bookings, tickets, holds, dispatch, tracking or reports. At the start of this change the demo had 106 past trips, 40 with seat-hold records, and 979 bookings in the separate Booking database. Physical deletion of that history would break cross-service references and may affect personal booking data, so no existing trip rows or volumes were deleted. A future physical retention job needs an archive and cross-service reference policy before it can safely remove such records.

The sample dates, prices, distances and time slots are illustrative; they are not a live transport timetable.
