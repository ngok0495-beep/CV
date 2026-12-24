# D19: Selected synchronous internal calls use gRPC

Status: Accepted architecture target; Phase 0 sample call verified locally on 2026-12-04. CI pass pending.

## Decision

Use versioned proto3 unary contracts over HTTP/2 for selected synchronous queries. The Phase 0 sample is Trip -> Catalog `GetRouteSnapshot`. The Catalog service reads only its own database. REST remains the frontend API; RabbitMQ remains the durable channel for Saga commands and integration events.

## Alternatives and tradeoffs

1. Internal REST/JSON: easy to inspect and already used, but lacks the agreed proto contract and generated client.
2. RabbitMQ request/reply for every query: durable transport, but unnecessary latency and complexity for a read that needs an immediate answer.
3. gRPC unary: typed contract and deadline propagation, but requires HTTP/2, package restore, private routing, and explicit service authentication.

## Contract and safety

`contracts/grpc/catalog/v1/route_query.proto` is the source contract. Do not reuse field numbers or publish gRPC ports. No customer data belongs in the route snapshot. A sample response is not proof of production readiness: service identity, TLS for deployment, deadline/cancellation, and contract tests still need evidence.

Phase 0 evidence: Catalog serves `GetRouteSnapshot` on HTTP/2 port 50051 in the private Compose network and checks the shared internal key. Trip uses a DI-managed gRPC client, propagates a 3-second deadline and cancellation, and exposes only a private test trigger. `scripts/integration-phase0.mjs` created a Catalog route, called Trip, verified the snapshot, checked a missing key returns 401, and checked Gateway returns 404 for the test trigger. The legacy route table has no revision field; the sample returns version 0 (unspecified). Production service identity and versioned snapshots remain future work.

## Change condition

Revisit an individual RPC when measurements or failure modes show an event/projection or REST call is more suitable. Do not replace the overall three-channel architecture without an approved ADR.
