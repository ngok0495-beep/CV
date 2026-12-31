# Phase 42 — Customer QR and employee camera check-in

Date: 2026-12-31. Scope: customer and employee Angular web. No production deployment.

## Delivered

- After a booking reaches `CONFIRMED`, the customer page refreshes its bookings and polls the Ticket service briefly for the issued ticket of that booking. It opens the matching QR automatically and scrolls to the ticket section. Each seat keeps its own ticket and QR. If delivery is delayed, the page offers the existing refresh action.
- The employee dashboard has a camera scanner for QR tickets. A valid BusBooking QR is sent to the existing `POST /tickets/check-in` API for the selected trip. The camera stops after a scan, when the employee changes trips, on logout and when the page closes. Manual entry or a keyboard-style USB scanner remains available.
- The server continues to issue QR only after payment confirmation. Check-in validation remains server-side: employee role and active shift, correct operator and trip, open boarding, verified ticket, token integrity and one-time use.
- The camera decoder is loaded only when the scanner is opened. The web package pins `@zxing/browser` 0.1.5 and `@zxing/library` 0.21.3 for Node 22 compatibility. The SignalR nested `ws` dependency was updated to 7.5.16 to clear a high-severity advisory.

## Verification

- Angular production build passed locally and inside the Nginx Docker image. The decoder is a lazy chunk.
- Angular headless tests: 18 passed, including delayed ticket issuance and employee scan submission/cleanup.
- `npm audit --omit=dev --audit-level=high`: 0 vulnerabilities.
- The previous CI run stopped on the newly reported `ws` advisory; the pinned patched dependency in this phase clears that gate locally.
- Local demo at `http://127.0.0.1:8080/` returned 200. An issued demo ticket's owner-scoped QR endpoint returned SVG through Nginx.
- Backend QR issuance and employee check-in, including invalid/duplicate/wrong-trip checks, were already covered by the Phase 5 and Phase 10 integration contracts; the CI run for this change will repeat them.

Camera access needs a secure browser context such as HTTPS or localhost. See [MDN getUserMedia](https://developer.mozilla.org/en-US/docs/Web/API/MediaDevices/getUserMedia) and the [ZXing browser camera API](https://github.com/zxing-js/browser).
