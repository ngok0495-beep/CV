# Phase 29 — Customer ticket QR on the web

Date: 2026-12-29. Scope: Angular web. No production deployment or personal-data changes.

## Delivered

- Selecting an issued ticket now fetches its existing owner-scoped `GET /tickets/{id}/qr` SVG with the customer's Bearer token and displays it in the ticket panel.
- Non-issued tickets show an invalid-QR message. Switching tickets, refreshing a changed ticket, logging out, or destroying the page revokes the prior in-memory Blob URL. No QR token is placed in the page URL or browser storage.
- The ticket panel includes a clear QR heading and boarding instruction. Tracking selection still works.

## Verification

- `npm run build`: passed.
- Angular headless tests on Edge: 14 passed. The new test checks the Bearer request, rendered Blob URL and URL revocation on logout.
- Ticket QR owner scope and invalid-status behavior were already covered by the Phase 5 backend contracts; this phase adds the missing web presentation.

## Next phase

Customer cancellation with an explicit fee policy and the existing Payment refund flow.
