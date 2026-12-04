# Bus Booking frontend (Phase 0)

This is the Angular 20 and Angular Material shell for the target frontend. It currently serves a minimal Phase 0 page; the existing Auth-hosted HTML flow remains the migration reference. Login and booking screens are scheduled for later phases and are not implemented here.

## Local commands

From this directory, after package registry access is available:

```powershell
npm.cmd install --no-audit --no-fund
npm.cmd run build
npm.cmd start
```

The development server starts at `http://localhost:4200/`. The Phase 0 demo Compose build serves the production output through Nginx at `http://127.0.0.1:8080/`.

`package-lock.json` has not yet been generated because the npm registry was unavailable in the audit environment. Once it can be generated and reviewed, use `npm ci` for CI and Docker builds.
