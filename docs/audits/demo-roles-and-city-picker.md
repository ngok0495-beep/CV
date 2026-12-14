# Demo role accounts and city picker audit

Updated: 2026-12-14. This follows the accepted six-month demo timetable milestone and does not change the Phase 18 trace continuity scope.

## Changes

- Added a repeatable local script that prepares synthetic ADMIN, USER, DRIVER and EMPLOYEE accounts. It uses the existing local Admin seed, creates a new User and staff accounts, completes the required staff password change, assigns the Driver to a future synthetic trip, and schedules an Employee shift.
- Stored the four test logins in ignored `scripts/.role-demo-credentials.json`. The script does not print passwords or commit them. Re-running it verifies the accounts and leaves their assignments unchanged.
- Replaced the native datalist on the public booking form with city selectors. Opening either selector displays the full current city list even after a city has been chosen. Fixture-only place names are excluded from the list.

## Acceptance evidence

- [x] All four accounts logged in and reported their expected roles. Driver has synthetic trip #128; Employee has synthetic shift #19. Staff accounts no longer require a password change.
- [x] A second account-seed run succeeded without adding accounts or assignments.
- [x] Angular production build passed. Four headless browser tests passed, including an assertion that both city selectors retain all options after a city is selected.
- [x] Rebuilt local Nginx preview at `http://127.0.0.1:8080/` returned HTTP 200.
- [x] Source commit `d96895b` passed [CI run 49207904563](https://github.com/ngok0495-beep/CV/actions/runs/49207904563): .NET 10 build/tests, Angular build/browser tests, Compose smoke, Phase 1–17 regression and broker compatibility.

## Limits

These are local demo accounts using `example.test` addresses and random passwords. Credentials remain in the ignored file on this machine. The Driver assignment and Employee shift are synthetic; they are not real transport operations.
