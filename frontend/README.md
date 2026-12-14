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

For a synthetic demo stack, run `powershell -File scripts/seed-demo-routes.ps1` from the repository root after Compose is up. It uses ignored local demo credentials and the private Compose network. The seed covers 34 route pairs across 23 cities and three departure times on each sampled date: daily for two weeks, then weekly through day 180 (up to 3,876 trips with 20 seats each). Re-running it skips existing route, bus, seat and departure records. Distances, fares and timetables are illustrative rather than live transport data.

Run `node scripts/seed-demo-role-accounts.mjs` after the route seed to prepare local ADMIN, USER, DRIVER and EMPLOYEE sign-ins. The credentials are stored in ignored `scripts/.role-demo-credentials.json`. The Driver gets a future trip assignment and the Employee gets a current shift. Re-running the script verifies the same accounts without creating duplicates.
