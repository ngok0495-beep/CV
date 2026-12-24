# Phase 19 audit (desktop booking web)

Updated: 2026-12-17. This phase was added after Phase 18 to complete the web interface. It is scoped to the desktop browser and synthetic demo data. No public tunnel, server deployment, mobile app or personal-data migration is involved.

## Files, dependencies and acceptance criteria

- Reviewed and finalized the existing local edits in `frontend/src/app/app.html`, `app.scss`, `booking-search.html`, `booking-search.scss`, `frontend/src/index.html` and `frontend/src/styles.scss`.
- Added Vietnamese Angular locale registration in `frontend/src/app/app.config.ts`. The design uses the existing Angular 20 and browser stack; no production dependency or database migration was added.
- Acceptance requires the desktop page to build, existing Angular browser tests to pass, city selectors to retain all cities after selection, a synthetic trip search and seat fare to render, the selected seat to remain visible on hover, and the login dialog to open from booking.

## Result

- The booking page presents a desktop hero, route suggestions, search form, departure cards, seat map, passenger summary and sign-in dialog. The demo notice stays below the content.
- Angular's `vi-VN` locale renders the sample fare as `250.000 ₫`. The selected seat retains its orange state while hovered.
![Desktop booking web with a synthetic route](images/phase-19-desktop-home.png)

## Acceptance evidence

- [x] `npm run build` completed. Four Angular tests passed in headless Edge.
- [x] A local desktop browser flow at 1440 px used synthetic API responses and verified the full city list after selection, trip results, selected seat price, login dialog and absence of horizontal overflow. It did not use real accounts or payment data.
- [x] Four synthetic desktop sign-ins rendered the Admin, User, Employee and Driver dashboards without horizontal overflow. Each request was answered by a browser fixture; no real account was used.
- [x] The selected seat hover state and Vietnamese price formatting passed the desktop browser check.
- [x] Source commit `c6d744d` passed [CI run 49975881873](https://github.com/ngok0495-beep/CV/actions/runs/49975881873): .NET 10 build/tests, Angular build/browser tests, Compose and Phase 1–18 integration regression. CI stopped its demo stack without deleting volumes.

## Limits

The local desktop browser flow used synthetic responses because the local Docker daemon was unavailable. It verifies the web presentation and client interactions; the green CI service integration suite is the source of evidence for backend behavior. This phase does not claim a production release or deploy the application.

Phase 19 desktop web acceptance is complete locally and in CI.
