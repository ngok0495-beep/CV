\set ON_ERROR_STOP on
SELECT format('CREATE ROLE tracking_service LOGIN PASSWORD %L', :'service_password')
WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname='tracking_service') \gexec
SELECT 'CREATE DATABASE tracking_db OWNER tracking_service'
WHERE NOT EXISTS (SELECT 1 FROM pg_database WHERE datname='tracking_db') \gexec
