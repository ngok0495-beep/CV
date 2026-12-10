# Bus Booking frontend (Phase 11)

This Angular 20 app serves the Driver and Employee dashboards and Phase 11 tracking views for all four roles. Driver can pause/resume a simulated trip; Admin can start/stop the demo and inspect per-trip role activity logs. User tracking requires a verified issued ticket. SignalR reconnects and fetches the latest checkpoint; the marker never moves backward on an older sequence. The UI labels all coordinates and distances as simulation data.

## Local commands

From this directory, after package registry access is available:

```powershell
npm.cmd install --no-audit --no-fund
npm.cmd run build
npm.cmd start
```

The development server starts at `http://localhost:4200/`. The Phase 0 demo Compose build serves the production output through Nginx at `http://127.0.0.1:8080/`.

`package-lock.json` includes `@microsoft/signalr`; CI and Docker use `npm ci`. The local demo needs no browser geolocation permission.
