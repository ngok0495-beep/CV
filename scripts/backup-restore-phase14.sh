#!/bin/sh
set -eu

# Run inside the demo PostgreSQL container. Both names are reserved for this test.
source_db=phase14_fixture
restore_db=phase14_restored
archive=/tmp/phase14-fixture.dump
for db in "$source_db" "$restore_db"; do
  if psql -U bootstrap -d postgres -Atc "SELECT 1 FROM pg_database WHERE datname='$db'" | grep -q 1; then
    echo "Refusing to modify existing database $db" >&2
    exit 1
  fi
done
cleanup() {
  dropdb -U bootstrap --if-exists "$restore_db"
  dropdb -U bootstrap --if-exists "$source_db"
  rm -f "$archive"
}
trap cleanup EXIT INT TERM
createdb -U bootstrap "$source_db"
psql -U bootstrap -d "$source_db" -v ON_ERROR_STOP=1 <<'SQL'
CREATE TABLE phase14_probe (id bigint PRIMARY KEY, label text NOT NULL);
INSERT INTO phase14_probe VALUES (1, 'synthetic-a'), (2, 'synthetic-b'), (3, 'synthetic-c');
SQL
pg_dump -U bootstrap -Fc -f "$archive" "$source_db"
test -s "$archive"
createdb -U bootstrap "$restore_db"
pg_restore -U bootstrap -d "$restore_db" --exit-on-error "$archive"
source_hash=$(psql -U bootstrap -d "$source_db" -Atc "SELECT md5(string_agg(id || ':' || label, ',' ORDER BY id)) FROM phase14_probe")
restore_hash=$(psql -U bootstrap -d "$restore_db" -Atc "SELECT md5(string_agg(id || ':' || label, ',' ORDER BY id)) FROM phase14_probe")
test "$source_hash" = "$restore_hash"
test "$(psql -U bootstrap -d "$restore_db" -Atc 'SELECT count(*) FROM phase14_probe')" = 3
echo "Phase 14 PostgreSQL custom-format backup and isolated restore passed: 3 synthetic rows, matching checksum."
