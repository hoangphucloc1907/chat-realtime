-- Apart from 0005, so that reading the whole table does not happen under the lock that adding the constraint takes.
SET lock_timeout = '2s';
SET statement_timeout = '30s';

ALTER TABLE identity.users VALIDATE CONSTRAINT users_named_ck;
