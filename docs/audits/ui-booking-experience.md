# Booking UI milestone audit

Updated: 2026-12-13. This milestone follows the accepted Phase 17 audit. It addresses the requested public booking interface and the local .NET restore failure. Phase 18 remains the planned trace continuity work.

## Changes

- Installed the pinned .NET SDK 10.0.405 locally. The earlier NuGet restore error came from an SDK 9-only host while `global.json` requires SDK 10.0.405. The solution still targets .NET 10.
- Reworked the Angular landing page into a search-first travel booking flow with blue and white cards, route suggestions, trip results, seat selection, passenger details, total fare and signed sandbox checkout. Customers can register or sign in from the page. Admin, Driver and Employee dashboards remain available with the updated shell and styles.
- Added public `GET /trips/locations`, returning up to 100 upcoming scheduled route pairs with their next departure and trip count. Gateway and OpenAPI now expose the route. The Phase 2 integration script checks it.
- Added a repeatable script that creates three synthetic, readable demo routes when those route pairs have no future trip. It does not update existing records or use personal data.
- The local preview is available at `http://127.0.0.1:8080/`. The route cards use synthetic demo data. GPS and payment continue to be labeled as simulation and sandbox features.

## Acceptance evidence

- [x] `dotnet restore BusBooking.sln` passed after installing SDK 10.0.405.
- [x] `dotnet build BusBooking.sln --no-restore -c Release` passed with 0 warnings and 0 errors.
- [x] `dotnet test BusBooking.sln --no-build -c Release` passed all 4 architecture tests.
- [x] `node scripts/check-dotnet10.mjs` verified 23 projects and 20 Dockerfiles using SDK 10.0.405 and runtime 10.0.16.
- [x] Angular production build passed; headless Edge ran all 4 frontend tests successfully.
- [x] Local demo homepage and `GET /trips/locations` returned HTTP 200. Three readable demo routes remained present after restarting the demo stack.
- [x] Source commit `ba1b99d` passed [CI run 49093493013](https://github.com/ngok0495-beep/CV/actions/runs/49093493013): .NET 10 build/tests, Angular build/browser tests, dependency checks, Compose smoke, Phase 1–17 regression and MassTransit compatibility. CI stopped its stack without deleting volumes.

## Limits and handoff

The current checkout is the existing signed sandbox flow. The route suggestions and featured trips reflect available scheduled data; they are not a production timetable. This milestone does not implement the Phase 18 REST, gRPC and broker trace continuity plan. No personal data or existing Docker volumes were removed.

The booking UI milestone is complete. Phase 18 can continue from the accepted Phase 17 baseline.
