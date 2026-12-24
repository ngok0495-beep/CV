# Phase 20 audit: one-hour session and selected trip scroll

Updated: 2026-12-24. Scope: local desktop web and Auth session behavior. No production deployment or personal-data migration.

## Changes and acceptance

- Auth issues access tokens with a one-hour expiry. The refresh family is valid for one hour from its original login; rotation preserves that deadline instead of extending it. Existing refresh families are limited by their earliest stored creation time without rewriting session rows. HTTPS refresh cookies use the remaining session lifetime.
- JWT lifetime checks in Auth, Gateway and the shared API host use zero clock skew so the one-hour token deadline is enforced consistently.
- The Angular page removes its local token at expiry, opens the sign-in dialog, and explains that the session ended.
- Follow-up: the desktop page stores the access token and original deadline in same-tab `sessionStorage`. F5 validates the saved token with `/auth/me` and reloads the role dashboard without renewing the deadline. Logout, expiry and invalid saved sessions clear storage. Passwords and refresh tokens are not stored by this page.
- Choosing a trip loads its seats and scrolls the desktop page to the trip, seat map and passenger details section. The sticky header offset and reduced-motion preference are respected.
- The Phase 1 integration check now asserts a 3,600-second login lifetime and verifies that refresh keeps the initial JWT deadline. Browser tests cover the visible session expiry and trip-section scroll.

## Verification

- [x] `dotnet build BusBooking.sln --no-restore -v minimal` passed with zero warnings and errors.
- [x] `dotnet test tests/Architecture.Tests/Architecture.Tests.csproj --no-restore -v minimal` passed 4/4.
- [x] `npm run build` in `frontend` passed.
- [x] `npm test -- --watch=false --browsers=ChromeHeadless` in `frontend`, using local Edge, passed 5/5.
- [x] Follow-up Angular browser suite passed 6/6 in local headless Edge, including F5 persistence, unchanged expiry, expiry cleanup and logout cleanup.
- [x] Local Compose Auth returned HTTP 200 and `expires_in = 3600` for the synthetic User account. Local Nginx was rebuilt with the updated Angular bundle and `http://127.0.0.1:8080/` returned HTTP 200. Existing Compose volumes were retained.
- [x] [CI run 51504943345, attempt 2](https://github.com/ngok0495-beep/CV/actions/runs/51504943345/attempts/2) passed the full .NET 10, Angular and Compose regression for the F5 follow-up on source commit `b293763`.
- [x] [CI run 51501338329](https://github.com/ngok0495-beep/CV/actions/runs/51501338329) passed the full .NET 10, Angular and Compose integration regression on source commit `e1da025`, including the updated Phase 1 session assertions.

## Limits

The browser expiry test shortens its timer after sign-in so it does not wait one hour. The Compose integration check verifies token expiry claims and refresh behavior against running services. The first CI attempt for `b293763` timed out waiting 30 seconds for the Phase 18 Reporting broker Audit record; attempt 2 passed unchanged, so this async test has a timing sensitivity. No external deployment was performed.
