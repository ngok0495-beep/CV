# Phase 35 — Forgot and reset password web flow

Date: 2026-12-29. Scope: public Angular authentication dialog.

## Delivered

- Added forms to request a password reset email and submit the one-time code with a new password. The request always shows the same message regardless of whether the email exists.
- Added basic matching and length checks, clears the token and password fields after success, and returns to sign-in.
- Reused the existing Auth API and its 30-minute token lifetime. No password or reset token is saved in browser storage.

## Verification

- `npm run build`: passed.
- Angular headless tests using Edge as Chrome binary: 15 passed; the new test checks the request bodies and UI transition.
- No production deployment.

## Next phase

Invalidate outstanding reset codes after password change, limit failed password-change attempts, and decide how email verification should affect booking.
