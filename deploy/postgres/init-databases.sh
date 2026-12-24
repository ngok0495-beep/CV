#!/usr/bin/env bash
set -euo pipefail

for service in auth user catalog fleet driver employee dispatch trip booking payment notification ticket tracking reporting audit; do
  variable="${service^^}_DB_PASSWORD"
  password="${!variable:-}"
  if [[ -z "$password" ]]; then
    echo "Missing $variable" >&2
    exit 1
  fi

  psql --username "$POSTGRES_USER" --dbname postgres \
    --set=ON_ERROR_STOP=1 --set="role=${service}_service" \
    --set="database=${service}_db" --set="service_password=$password" <<'SQL'
SELECT format('CREATE ROLE %I LOGIN PASSWORD %L', :'role', :'service_password') \gexec
SELECT format('CREATE DATABASE %I OWNER %I', :'database', :'role') \gexec
SQL

  if [[ "$service" != auth ]]; then
    psql --username "$POSTGRES_USER" --dbname "${service}_db" \
      --set=ON_ERROR_STOP=1 --set="role=${service}_service" <<SQL
SET ROLE :"role";
\i /schemas/${service}.schema.sql
RESET ROLE;
SQL
  fi
done
