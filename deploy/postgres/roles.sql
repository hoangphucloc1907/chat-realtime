-- Database roles with least privilege (data-model §2.5). Run by psql as the superuser at every start; safe to repeat.
-- Needs the psql variables app_password and migrator_password. The tables' own rights are granted in migrations/.
\set ON_ERROR_STOP on

SELECT format('CREATE ROLE %I', name)
  FROM unnest(ARRAY['app_migrator', 'app_rw', 'app_maintenance', 'app_readonly']) AS name
 WHERE NOT EXISTS (SELECT FROM pg_roles WHERE rolname = name)
\gexec

ALTER ROLE app_migrator    LOGIN NOSUPERUSER NOCREATEROLE NOCREATEDB PASSWORD :'migrator_password';
ALTER ROLE app_rw          LOGIN NOSUPERUSER NOCREATEROLE NOCREATEDB PASSWORD :'app_password';
-- Only for the operators of extension types such as citext; tables are always named with their schema.
ALTER ROLE app_rw SET search_path = extensions;
-- Nothing signs in with these yet: the superuser enters them with SET ROLE. The retention jobs get a login and a
-- secret of their own when they are built.
ALTER ROLE app_maintenance NOLOGIN NOSUPERUSER NOCREATEROLE NOCREATEDB;
ALTER ROLE app_readonly    NOLOGIN NOSUPERUSER NOCREATEROLE NOCREATEDB;

REVOKE ALL ON DATABASE :"DBNAME" FROM PUBLIC;
REVOKE ALL ON SCHEMA public FROM PUBLIC;
GRANT CONNECT, CREATE ON DATABASE :"DBNAME" TO app_migrator;
GRANT CONNECT ON DATABASE :"DBNAME" TO app_rw, app_maintenance, app_readonly;
