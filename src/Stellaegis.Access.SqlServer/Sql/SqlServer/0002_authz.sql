-- ============================================================================
-- Stellaegis.Access — the rights schema on SQL Server, script 0002: the application of a right
-- ============================================================================
-- The same change as the PostgreSQL script: a right names the application it is granted in, in a
-- column of its own, under the grammar of a module name and a binary collation; the operation keeps
-- its own. The rights written before name none and are projections: they are removed, and the registry
-- projects them again. The memberships stay.
--
-- The longest key, (subject, compartment, application, operation), is 762 bytes; a clustered key
-- takes 900.
-- ============================================================================

delete from authz.user_grants;
delete from authz.admin_grants;
delete from authz.client_grants;

alter table authz.user_grants drop constraint pk_user_grants;
alter table authz.user_grants add
  application nvarchar(63) collate Latin1_General_100_BIN2 not null,
  constraint pk_user_grants primary key clustered (subject, compartment, application, operation),
  constraint ck_user_grants_application check (
    len(application) between 3 and 63 and application like N'[a-z]%' and application not like N'%[^a-z0-9]%');

alter table authz.admin_grants drop constraint pk_admin_grants;
alter table authz.admin_grants add
  application nvarchar(63) collate Latin1_General_100_BIN2 not null,
  constraint pk_admin_grants primary key clustered (subject, application, operation),
  constraint ck_admin_grants_application check (
    len(application) between 3 and 63 and application like N'[a-z]%' and application not like N'%[^a-z0-9]%');

alter table authz.client_grants drop constraint pk_client_grants;
alter table authz.client_grants add
  application nvarchar(63) collate Latin1_General_100_BIN2 not null,
  constraint pk_client_grants primary key clustered (subject, space, application, operation),
  constraint ck_client_grants_application check (
    len(application) between 3 and 63 and application like N'[a-z]%' and application not like N'%[^a-z0-9]%');
