# PostgreSQL backup and isolated restore

This runbook applies to the local demo Compose stack. Backups may contain account and trip data. Keep them outside the repository, restrict access, and remove them according to the operator's retention policy. Never restore over a running service database.

## Back up

1. Confirm that PostgreSQL is healthy and there is enough free disk space.
2. For each of `auth_db`, `user_db`, `catalog_db`, `fleet_db`, `driver_db`, `employee_db`, `dispatch_db`, `trip_db`, `booking_db`, `payment_db`, `notification_db`, `ticket_db`, `tracking_db`, `reporting_db`, and `audit_db`, run `pg_dump -U bootstrap -Fc -f /tmp/<database>.dump <database>` inside the PostgreSQL container.
3. Copy each archive with `docker cp` to a private directory outside this repository. Record its SHA-256 checksum and PostgreSQL version. Remove the temporary archive from the container after the copy succeeds.
4. Encrypt the private directory before moving it to another machine. Never place archives or passwords in Git, CI artifacts, chat, or a public URL.

## Verify without replacing data

1. Create a new, clearly named PostgreSQL database on an isolated PostgreSQL instance of the same major version. Do not reuse a service database name.
2. Run `pg_restore --exit-on-error -d <isolated_database> <archive>` and check row counts, foreign keys, important totals and application migrations against the backup time.
3. Test application startup against the isolated restore with outbound email, payment and broker publishing disabled. Do not connect the isolated test to the live demo network.
4. Destroy only the isolated test instance after its name and location have been checked.

`scripts/backup-restore-phase14.sh` exercises the archive and restore commands in CI and locally with three synthetic rows. It guards both temporary database names, verifies a checksum and deletes only its own fixture databases. It never reads a service database.

## Recovery

Stop writes, make a fresh backup of the affected database, restore the selected verified archive into a new database, and compare it with the old database before changing service configuration. For multi-service recovery, select a consistent point in time across databases and RabbitMQ; a single database archive does not represent an atomic snapshot of the whole system. Keep the old database until the application and event replay have been validated.
