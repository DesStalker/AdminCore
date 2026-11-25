-- Run as the cluster administrator on an AdminCore PostgreSQL 16+ instance.
-- Existing core role/database are preserved. Set login credentials outside this file.
\set ON_ERROR_STOP on
SELECT 'CREATE ROLE admincore LOGIN NOSUPERUSER NOCREATEDB NOCREATEROLE'
WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'admincore') \gexec
SELECT 'CREATE DATABASE admincore OWNER admincore'
WHERE NOT EXISTS (SELECT FROM pg_database WHERE datname = 'admincore') \gexec
SELECT 'CREATE ROLE admincore_provisioner LOGIN NOSUPERUSER CREATEDB CREATEROLE NOREPLICATION NOBYPASSRLS'
WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'admincore_provisioner') \gexec
REVOKE ALL ON DATABASE admincore FROM PUBLIC;
REVOKE ALL ON DATABASE postgres FROM PUBLIC;
REVOKE ALL ON DATABASE template1 FROM PUBLIC;
GRANT CONNECT ON DATABASE postgres TO admincore_provisioner;
GRANT CONNECT, TEMPORARY ON DATABASE admincore TO admincore;
\connect admincore
REVOKE CREATE ON SCHEMA public FROM PUBLIC;
GRANT USAGE, CREATE ON SCHEMA public TO admincore;
