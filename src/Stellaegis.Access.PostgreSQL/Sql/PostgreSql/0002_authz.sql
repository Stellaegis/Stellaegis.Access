-- ============================================================================
-- Stellaegis.Access — the rights schema, script 0002: the application a right is granted in
-- ============================================================================
-- Several applications share one set of rights, and may mount the same module: documents.read in one
-- is not documents.read in the other. A right now names its application, in a column of its own: the
-- operation keeps its grammar, the application has the one of a module name.
--
-- The rights written before name no application, and nothing here can tell which. They are
-- projections: this script removes them, and the registry projects them again — its installation
-- does. The memberships stay.
-- ============================================================================

delete from authz.user_grants;
delete from authz.admin_grants;
delete from authz.client_grants;

alter table authz.user_grants
  drop constraint pk_user_grants,
  add column application varchar(63) not null,
  add constraint pk_user_grants primary key (subject, compartment, application, operation),
  add constraint ck_user_grants_application check (application ~ '^[a-z][a-z0-9]{2,62}$');

alter table authz.admin_grants
  drop constraint pk_admin_grants,
  add column application varchar(63) not null,
  add constraint pk_admin_grants primary key (subject, application, operation),
  add constraint ck_admin_grants_application check (application ~ '^[a-z][a-z0-9]{2,62}$');

alter table authz.client_grants
  drop constraint pk_client_grants,
  add column application varchar(63) not null,
  add constraint pk_client_grants primary key (subject, space, application, operation),
  add constraint ck_client_grants_application check (application ~ '^[a-z][a-z0-9]{2,62}$');

comment on column authz.user_grants.application   is 'The code of the application the operation is granted in.';
comment on column authz.admin_grants.application  is 'The code of the application the operation is granted in.';
comment on column authz.client_grants.application is 'The code of the application the operation is granted in.';
