# D35 — V3 demo release boundary

Date: 2026-12-12. Status: accepted for the V3 demo.

## Decision

The V3 demonstration runs the existing 15 services and Gateway in local Docker Compose. Nginx alone binds `127.0.0.1:8080`. A foreground `cloudflared tunnel --url http://127.0.0.1:8080` process creates a temporary HTTPS `trycloudflare.com` URL. The URL is shared only for the current demo session and is never committed. CI builds and tests the stack but does not deploy to the personal host. The operator stops the tunnel first and then stops Compose without deleting volumes.

The UI displays a persistent Demo Environment banner. All test accounts, trip locations and payment data are synthetic. Tracking uses a server-side GPS simulation; no device GPS is collected. The signed mock webhook is the only payment provider in this release. Internal services, consoles, mail and metrics stay behind Nginx's allowlist and the internal Docker network.

Nginx preserves the visitor HTTPS scheme supplied by Cloudflare and overwrites a dedicated internal scheme header before forwarding to the Gateway. Auth uses that header only on the private service path to issue a `Secure`, `HttpOnly`, `SameSite=Strict` refresh cookie for HTTPS, with no refresh token in the JSON response. Local HTTP clients retain the JSON response for development. Nginx access logs use `$uri` instead of the full request URI, so SignalR's query-string access token is absent from local logs. WebSocket is the preferred SignalR transport, with Long Polling fallback; the client reconnects and reads the latest sequence.

## Limits

Cloudflare's [Quick Tunnel documentation](https://developers.cloudflare.com/tunnel/get-started/quick-tunnels/) states there is no uptime guarantee, a limit of 200 in-flight requests, no Server-Sent Events, and a new hostname each time. The 20 VU test in Phase 14 ran locally; it does not establish Quick Tunnel capacity. This release is a development demo and does not represent production hosting or production security certification. The remaining Audit, cross-service tracing and telemetry gaps are listed in the [Phase 14 audit](../audits/phase-14.md).
