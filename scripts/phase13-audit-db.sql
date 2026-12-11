\set ON_ERROR_STOP on
SELECT format('CREATE ROLE audit_service LOGIN PASSWORD %L', :'service_password')
WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname='audit_service') \gexec
SELECT 'CREATE DATABASE audit_db OWNER audit_service'
WHERE NOT EXISTS (SELECT 1 FROM pg_database WHERE datname='audit_db') \gexec
