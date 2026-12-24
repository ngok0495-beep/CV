# Seven PostgreSQL containers to one instance: rehearsal plan

Status: Fresh demo backup/restore rehearsal passed on 2026-12-04. Legacy-volume migration remains design only. No pre-existing volume has been copied, modified, or deleted.

The local rehearsal dumped `catalog_db` with `pg_dump -Fc` and restored it into new `phase0_catalog_restore` in the isolated demo PostgreSQL instance. Both commands succeeded; both databases had 2 stations, 1 route, 8 public tables, and 24 public constraints at comparison time. The restore database was retained. This does not validate a cutover from legacy PostgreSQL volumes or event reconciliation.

## Ownership and mapping

Each existing database remains a separate logical database with a dedicated login role. Names stay `auth_db`, `user_db`, `catalog_db`, `trip_db`, `booking_db`, `payment_db`, and `notification_db`; the eight future databases are provisioned only when their services arrive. A shared PostgreSQL instance does not authorize a service to query another service's database.

## Rehearsal sequence

1. Inventory current volumes, PostgreSQL major versions, schema objects, row counts, and constraints. Back up each database with a consistent `pg_dump` before any migration.
2. Create a separate `compose.demo.yml` project and named volume. Its init script creates only the seven logical databases and roles on a fresh volume. Never point the new stack at an old PostgreSQL data directory.
3. Restore each dump into its matching logical database. Auth Identity tables must be restored before Auth starts; do not rely on `EnsureCreated` to migrate existing data. Apply explicit versioned migrations only after backup and rehearsal.
4. Compare table counts, primary/unique keys, foreign keys, selected checksums, and representative API reads. Reconcile `outbox_events`, `inbox_events`, and `service_refs` before enabling event publishers. Check pending and delivered event counts to avoid duplicate or lost delivery.
5. Run service health, login, catalog/trip search, and outbox/inbox smoke tests on the rehearsal stack. Record command output and data checks in the Phase 0 audit.
6. For actual cutover, stop writes through the old ingress, take a final backup, restore the delta or repeat a full restore, then switch only after validation. Keep the old volumes intact until the rollback window has passed.

## Rollback

If counts, authentication, or smoke tests fail, stop the new ingress and restart the old Compose project against its original volumes. Do not run both stacks as active writers against the same logical business state. Document any events accepted during a cutover attempt before retrying.

The migration cannot be declared complete until a restore rehearsal has run with Docker access and the results are reviewed.
