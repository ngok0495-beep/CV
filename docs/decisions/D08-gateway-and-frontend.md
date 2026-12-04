# D08: Gateway and frontend entry point

Status: Accepted architecture target; implementation pending verification.

## Decision

Nginx serves the Angular/TypeScript/Angular Material application and forwards an explicit REST/WebSocket allowlist to YARP. The browser uses same-origin relative URLs. Business services retain authorization at the owner. The Auth-hosted HTML/JavaScript UI and Auth search aggregation remain temporary migration sources.

## Why

The current Auth service serves browser assets and scans Catalog/Trip lists for search. An ingress and Gateway centralize public routing without giving the browser the shared internal API key. Trip remains the target owner of trip search.

## Alternatives and tradeoffs

1. Keep static UI and aggregation in Auth: simplest short term, but mixes identity and search responsibilities.
2. Expose every service directly: fewer proxy hops, but a larger public attack surface and repeated client routing configuration.
3. Nginx plus YARP: one public entry point, at the cost of two proxy configurations and explicit route tests.

## Change condition

Revise only with an approved ADR that preserves the 15-service boundary, same-origin frontend API, owner authorization, and private internal routes.
