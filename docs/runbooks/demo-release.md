# V3 demo release runbook

This runbook serves synthetic data from one local host through a temporary Cloudflare Quick Tunnel. It is a development demo, not a production deployment. The tunnel hostname changes on each start and anyone with the URL can reach the public login page. Do not use real customer, payment or GPS data.

## Prepare and start

1. Keep generated secrets in the ignored `.env.demo`; never paste them into source, a CI log or a tunnel URL. Use only generated `example.test` accounts. Share application Admin credentials only with an authorized demo operator.
2. Run `docker compose --env-file .env.demo -f compose.demo.yml up -d --build` and `docker compose --env-file .env.demo -f compose.demo.yml ps`. Nginx must be the only host port, bound to `127.0.0.1:8080`. Verify `http://127.0.0.1:8080/` displays the Demo Environment banner and `/internal/events` returns 404.
3. Install the [official cloudflared executable](https://developers.cloudflare.com/tunnel/downloads/) if needed. Start `cloudflared tunnel --url http://127.0.0.1:8080` in a terminal you can stop. Do not install it as an automatic system service for this demo. If Quick Tunnel provisioning returns 429, wait and retry later; do not create a paid tunnel to bypass the limit.
4. Copy the `https://<random>.trycloudflare.com` URL shown by cloudflared to authorized testers for the current session only. Test the banner, four application roles, booking/QR, the signed mock webhook, and SignalR WebSocket reconnect. The URL is not a permanent domain and must not be committed.

## Security and behavior checks

- `scripts/integration-phase15.mjs` exercises checkout, ticket QR ownership, signed mock webhook, blocked private paths, banner and HTTPS refresh cookie on synthetic fixtures. `scripts/tunnel-realtime-phase15.mjs` tests a simulated trip over WebSocket, reconnect and latest-state recovery; `scripts/tunnel-connections-phase15.mjs` checks a 20-connection broadcast. `scripts/cookie-phase15.mjs` checks local HTTP compatibility and HTTPS cookie rotation through the proxy in CI.
- HTTPS login must put the refresh token in a `Secure`, `HttpOnly`, `SameSite=Strict` cookie and omit it from JSON. The browser sends the cookie to the same origin. Local HTTP API clients retain the JSON refresh-token response.
- Do not open PostgreSQL, RabbitMQ, Redis, Mailpit, gRPC, metrics or `/internal` to the tunnel. Nginx and the Gateway are the only public request path. Payment uses the signed sandbox mock; no real charges or messages are sent.
- Frontend tracking uses WebSocket with Long Polling fallback and reconnects by reading the latest sequence. It never collects a device's GPS. Only a Driver can pause or resume the simulation.

## Stop and retain

Stop cloudflared with Ctrl+C before shutting down the stack. The temporary URL then stops routing to the local app. To stop containers, use `docker compose --env-file .env.demo -f compose.demo.yml down` without `-v`; this preserves the demo database and broker volumes. Review or remove only synthetic test fixtures using their explicit IDs. For private PostgreSQL backup and isolated restore, follow [backup-restore.md](backup-restore.md).

GitHub Actions runs build, security checks, integration regression and a short k6 smoke on pushes. It does not deploy to this host. The 20 VU, 15-minute local load result and resource samples are recorded in the [Phase 14 audit](../audits/phase-14.md); the Quick Tunnel is not load tested.

Cloudflare's [Quick Tunnel documentation](https://developers.cloudflare.com/tunnel/get-started/quick-tunnels/) states that these tunnels have no uptime guarantee, allow up to 200 in-flight requests, do not support SSE, and use a new hostname each time. These are service limits, not a measured 200-user capacity claim.
