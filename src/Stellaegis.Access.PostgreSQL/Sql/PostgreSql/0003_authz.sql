-- ============================================================================
-- Stellaegis.Access — the rights schema, script 0003: the compartments suspended
-- ============================================================================
-- A suspended compartment admits no one, and keeps every membership and right projected in it: one row
-- here, in place of thousands removed then written again when it resumes. The first step of a decision
-- in a compartment reads it, for a person and for a client.
-- ============================================================================

create table authz.suspended_compartments (
  compartment  varchar(63) not null,

  constraint pk_suspended_compartments primary key (compartment),
  constraint ck_suspended_compartments_compartment check (
    compartment ~ '^[a-z][a-z0-9-]{1,61}[a-z0-9]$' and compartment !~ '--')
);

comment on table  authz.suspended_compartments             is 'The compartments that admit no one until they resume, projected by the registry. Their memberships and rights stay.';
comment on column authz.suspended_compartments.compartment is 'The compartment, by its value.';
