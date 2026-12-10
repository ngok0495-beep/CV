\set ON_ERROR_STOP on
SELECT format('CREATE ROLE reporting_service LOGIN PASSWORD %L', :'service_password')
WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname='reporting_service') \gexec
SELECT 'CREATE DATABASE reporting_db OWNER reporting_service'
WHERE NOT EXISTS (SELECT 1 FROM pg_database WHERE datname='reporting_db') \gexec
