# D20–D22: Local demo topology and capacity target

Status: Accepted architecture target; deployment and load results pending.

## Decision

Use Docker Compose on one host, Cloudflare Quick Tunnel for temporary HTTPS access, Nginx bound to host loopback as the only ingress, YARP behind it, and one PostgreSQL instance with a distinct logical database and role for each business service. Keep broker, cache, database, gRPC, metrics, and `/internal` off the public route. Target 20 concurrent demo users; measure with k6 before claiming capacity.

## Alternatives and tradeoffs

1. Seven independent PostgreSQL containers: preserves current local volumes, but uses more resources and differs from the final topology.
2. One PostgreSQL instance with separate databases: lower host overhead and still respects database-per-service; migration requires backup, restore rehearsal, role isolation, and rollback.
3. Paid hosting or multi-host HA: beyond the zero-hosting-budget demo scope.

## Migration rule

Do not delete or repoint existing volumes as part of infrastructure scaffolding. Bring up a separate stack for rehearsal and compare row counts/checksums before cutover. Provision only databases for implemented services now; add logical databases as the remaining services are introduced, reaching 15 in V3.

## Change condition

Review the topology if measured host resources cannot sustain the 20-user workload or if the provider's tunnel terms change. Record real CPU, RAM, latency, error, and tunnel results; a Compose file alone is not capacity evidence.
