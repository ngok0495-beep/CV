# Phase 6 audit (accepted)

Scope: Fleet owns vehicles, seat layouts and maintenance; Trip reads Fleet snapshots. Accepted on 2026-12-05 after CI passed.

## Baseline and preservation

- Phase 5 source commit `49e7728` passed [CI run 47451609153](https://github.com/ngok0495-beep/CV/actions/runs/47451609153); acceptance audit commit `df96a5d` is the Phase 6 branch base.
- Before Phase 6 migration, PostgreSQL custom archives were copied to ignored `.repo-git/backups/phase6-catalog-before.dump` (26,419 bytes) and `phase6-trip-before.dump` (30,847 bytes). `pg_restore -l` read both archives. Existing Catalog has 19 buses, 53 seat templates and 19 operators. No database or volume was removed.
- A new Fleet database and service role were created with a randomly generated password in ignored `.env.demo`. Fleet imported 19 vehicles and 53 seats from Catalog into one transaction; its checkpoint records `19:53`. Existing IDs were preserved. Catalog has no duplicate seat positions and all 19 legacy buses had complete declared layouts before import.
- Local ordered MD5 aggregates of the six vehicle fields and six seat-layout fields matched between Catalog and Fleet for all imported IDs (`vehicle_hash_equal=True`, `seat_hash_equal=True`). New Fleet vehicles have IDs above the imported range.

## Acceptance checklist

- [x] Fleet has its own database, schema, Admin APIs and private vehicle snapshot contract. Local migration reconciled 19 IDs and 53 seats; existing Trip snapshots remained in Trip.
- [x] Catalog vehicle writes return 405 after cutover. Local Phase 6 test created vehicle 20 in Fleet; Trip created new trips from Fleet, then rejected planned maintenance and a retired vehicle.
- [x] Local test rejected a duplicate seat code, duplicate seat position and overlapping maintenance (409), denied User access to Admin vehicle creation (403), changed a Fleet seat code and confirmed the earlier Trip kept its original seat snapshot. The final local run created vehicle 22.
- [x] Local `.NET 10` solution build passed with zero warnings/errors; Architecture.Tests 4/4, Compose config, OpenAPI JSON and Node syntax passed. All 15 Compose containers are running; PostgreSQL, RabbitMQ, Redis and Mailpit are healthy. Fleet backfill checkpoint and Phase 6 E2E script passed.
- [x] `dotnet list BusBooking.sln package --vulnerable --include-transitive` reported no vulnerable packages for any project, including Fleet and Contracts, using nuget.org and the installed SDK source.
- [x] [CI run 47455555365](https://github.com/ngok0495-beep/CV/actions/runs/47455555365) passed Phase 0–6 regression, fresh-volume migration reconciliation, Fleet E2E, fault tests and NuGet advisory scan at source commit `d7fc237`.

Phase 6 is accepted. Phase 7 may start.

## CI investigation

[CI run 47454693645](https://github.com/ngok0495-beep/CV/actions/runs/47454693645) passed build, Compose migration fixture and the Phase 2 new-trip script, then failed its legacy Trip snapshot backfill assertion. The worker still fetched vehicle snapshots from Catalog even though new vehicles are created in Fleet. The worker now calls Fleet using the stored trip interval. This failed run is not acceptance evidence; it was superseded by the successful run above.

Local verification after the fix: a legacy Trip row (ID 32) without snapshot fields was inserted using an existing route and imported vehicle. The Trip worker filled origin/destination, route version, vehicle version and `snapshot_at`; the SQL predicate for all fields returned `t`. The solution rebuilt with zero warnings/errors.
