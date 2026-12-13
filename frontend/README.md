# Bus Booking frontend

This Angular 20 app serves a public trip search and seat selection flow, User tickets and tracking, plus Admin, Driver and Employee dashboards. Search suggestions come from scheduled trips. User booking requires login and opens only the signed sandbox checkout. Driver can pause/resume a simulated trip; Admin can start/stop the demo and inspect activity logs. SignalR reconnects and fetches the latest checkpoint. The UI labels all coordinates and distances as simulation data.

## Local commands

From this directory, after package registry access is available:

```powershell
npm.cmd install --no-audit --no-fund
npm.cmd run build
npm.cmd start
```

The development server starts at `http://localhost:4200/`. The Phase 0 demo Compose build serves the production output through Nginx at `http://127.0.0.1:8080/`.

`package-lock.json` includes `@microsoft/signalr`; CI and Docker use `npm ci`. The local demo needs no browser geolocation permission.

For a new synthetic demo stack, `scripts/seed-demo-routes.mjs` can add three readable example routes. Run it only inside the private Compose network with `ADMIN_SEED_EMAIL`, `ADMIN_SEED_PASSWORD`, and `INTERNAL_API_KEY` set; it skips a route pair when a future trip already exists. It creates demo stations, one operator and bus, seats and trips without changing existing records.
