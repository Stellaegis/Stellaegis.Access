-- ============================================================================
-- Stellaegis.Access — the rights schema on SQL Server, script 0003: the compartments suspended
-- ============================================================================
-- The same change as the PostgreSQL script: a suspended compartment admits no one, and keeps every
-- membership and right projected in it. The first step of a decision in a compartment reads this
-- table, for a person and for a client.
-- ============================================================================

create table authz.suspended_compartments (
  compartment  nvarchar(63) collate Latin1_General_100_BIN2 not null,

  constraint pk_suspended_compartments primary key clustered (compartment),
  constraint ck_suspended_compartments_compartment check (
    len(compartment) between 3 and 63 and compartment like N'[a-z]%' and compartment not like N'%[^a-z0-9-]%'
    and compartment not like N'%-' and compartment not like N'%--%')
);
