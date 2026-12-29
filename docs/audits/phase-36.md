# Phase 36 — Password recovery hardening and email verification policy

Date: 2026-12-29. Scope: Auth, Booking and customer web.

## Delivered

- Changing a password invalidates all outstanding reset codes for that account. Successfully resetting a password consumes every other outstanding reset code in the same transaction.
- Password change now has the Auth per-client rate limit and uses Identity's per-account failed-attempt lockout (five failures, 15 minutes). Temporary passwords still use the same change flow.
- Booking has an opt-in `REQUIRE_VERIFIED_EMAIL_FOR_BOOKING` policy for both self-service and counter bookings. When enabled, Booking checks Auth's active, verified USER record before writing a booking. Service failure returns 503 rather than treating the account as unverified.
- Customer profile shows email verification status and the existing send/submit code flow. The demo policy remains off by default so existing synthetic accounts and local tests can book; turn it on after validating email delivery and verified demo accounts.

## Verification

- `dotnet build BusBooking.sln --no-restore -v:q`: passed, 0 warnings.
- `dotnet test tests/Architecture.Tests/Architecture.Tests.csproj --no-restore -v:q`: 9 passed.
- `npm run build`: passed without bundle warning.
- Angular headless tests using Edge as Chrome binary: 15 passed.
- `docker compose --env-file .env.demo -f compose.demo.yml config --quiet`: passed.
- No production deployment.

## Next

Run the integrated demo checks, review documentation and push the completed changes to the project Git branch.
