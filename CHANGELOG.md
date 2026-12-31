# Changelog

All notable changes to this project are documented in this file.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/), and this project
adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [7.1.0] — 2026-12-31

A compartment is suspended without losing its rights, and several persons are projected in one write.

### Added

- **A compartment is suspended, and resumes**: `IAccessProjection.SuspendCompartmentAsync`, `ResumeCompartmentAsync` and
  `IsCompartmentSuspendedAsync`; `PUT`, `DELETE` and `GET access/compartments/{compartment}/suspension`. No one is admitted in it,
  person or client, and what is projected in it stays. A registry could only remove the compartment and project everything
  again: half a minute for 10,000 members, and the rights of its clients, which the registry does not hold, were lost.
  Suspending publishes `CompartmentRemovedEvent`: a resource server apart changes nothing.
- **The projection takes several snapshots at once**: `IAccessProjection.ReplaceMembershipsAsync(MembershipSnapshot[])` and
  `ReplaceUserGrantsAsync(UserGrantSnapshot[])`, one transaction each, all or none. Only what changed is written. The
  stores take them too, `IMembershipStore` and `IUserGrantStore`; an implementation of the host's own keeps compiling, and
  writes them one by one. A change that touches thousands of persons wrote them one by one, two transactions and two events
  each.
- **`PersonsChangedEvent`**, what those two publish: up to 200 persons to an event, instead of an event a person. The cache
  of `Stellaegis.Access.Client` drops what it holds for each. A host that calls them declares the event on its bus, to
  everyone, as it does the four others; a resource server apart updates `Stellaegis.Access.Client` and declares it too
  **before** the registry's host uses them, or it keeps a withdrawn right until its cache expires.
- **The routes** `PUT access/memberships` and `PUT access/user-grants`, for a registry in another process: 1,000 snapshots at
  most.

### Changed

- **The schema**: the table `suspended_compartments`. Script `0003_authz.sql`, on both engines.
- `IMembershipStore.IsMemberAsync` and `ListAsync`, `IClientGrantStore.HasAnyAsync`, and `GET access/memberships/{subject}` leave out a
  suspended compartment. A store of the host's own that does not suspend refuses `SuspendCompartmentAsync`; the rest runs.

### Updating from 7.0.0

Run the installation again, the hosts stopped. Nothing changes in the code of a host that uses neither.

## [7.0.0] — 2026-12-30

A right belongs to an application. Several applications may share one Access and mount the same module: `documents.read`
in invoicing is no longer `documents.read` in payroll. Runs on `Stellaegis.Primitives` 6.2.0.

### Changed

- **A right is a permission**, an operation in an application: `Permission` of Primitives, written
  `invoicing:documents.read`. The decision, the rights, the stores, the projection and the cache take one where they took
  an operation: `IAccessDecision.DecideAsync(…, Permission, …)`, `AccessGrant(Permission, RequiresSecondFactor)`,
  `AccessGrant.Of(application, operation)`. `IAccessRights.ReadAsync` takes the application, and answers its operations.
- **A policy is named after a permission.** `AddStellaegisAccessPolicies()` answers `invoicing:documents.read`, which
  `RequireAuthorizationPerPermission()` of Primitives names on the routes of a group marked `OfApplication("invoicing")`.
  A policy named `documents.read` is no longer Access's: the host does not start.
- **`HttpContext.ReadAccessRightsAsync(ct)`** reads the rights of the application the route belongs to, and throws on a
  route that belongs to none.
- **Who may ask Access depends on the question.** The caller of a decision or rights route holds `decisions.read` in the
  application it asks about, in the shared space; Access checks it, and answers 403 `Access.AskerDenied` otherwise. The
  routes carry no operation any more.
- **Over HTTP**, the questions carry `application` beside `operation`; the rights of a client are projected as objects,
  `[{ "application": …, "operation": … }]`, as those of a person are.
- **The schema**: `application`, a column of the three tables of rights and of their keys. Script `0002_authz.sql`, on
  both engines.
- **Npgsql 10.0.4 and Microsoft.Extensions 10.0.16.**

### Removed

- `OperationIdentities`: a `Permission` is well formed by construction.

### Fixed

- **A service that may not ask is no longer read as a refusal of the person.** `Stellaegis.Access.Client` throws on
  `Access.AskerDenied`, as on any fault of the installation.
- **Two questions never share an entry of the cache.** Its key was joined with colons, which an identifier may hold: two
  crafted identifiers could read the same. It is joined with a character no identifier holds.

### Updating from 6.2.0

1. **Name your application**, a lowercase code of 3 to 63 letters and digits, and mark the groups:
   `.OfApplication("invoicing")` and `.RequireAuthorizationPerPermission()`, in place of
   `.RequireAuthorizationPerOperation(operation => operation.ToString())`. The projection routes of Access belong to the
   base, `stellaegis`; the decision routes take neither.
2. **Install.** ⚠ The script removes every right, and keeps the memberships: a right of 6.x names no application, and
   nothing tells which. Nobody holds anything until the registry has projected the rights again. Stop the hosts, install,
   project, start.
3. **Grant `decisions.read`** to the client of each resource server in every application it serves, in the shared space.
4. **Update the hosts together**: a `Stellaegis.Access.Client` of 6.x is refused by the routes of 7.0.0 with a 400.

## [6.2.0] — 2026-12-30

What a caller may do, read at once, in process or over HTTP: what the menus of an application are built from. And a
service is at last decided as the client it is.

### Added

- **What a caller may do, read at once.** `IAccessRights` answers the operations a subject holds in a space, those the
  decision would allow and those that only wait for a second factor, and `HttpContext.ReadAccessRightsAsync(ct)` asks it
  for the caller of a route, read as the policies read them. A host that asked the decision once per operation to
  build its menus asks once; and it no longer reads the `amr` of the token itself. No schema changes. The README,
  § *What a caller may do, before they ask*.
- **The same reading over HTTP**: `POST access/users/rights`, `access/admins/rights` and `access/clients/rights`, under
  `decisions.read`, beside the three decisions; `Stellaegis.Access.Client` answers `IAccessRights` through them, so that
  a host apart from Access builds its menus as one that holds it.

### Fixed

- **The token of a service names a client.** `Stellaegis.Issuer` writes the client id in `sub` as in `client_id`, after
  RFC 9068, and Access read any `sub` as a person: a service holding its rights was refused with `Access.NotMember`. A
  `sub` equal to the `client_id` is now a client; a person's token, whose `client_id` is another, stays a person.

### Updating from 6.1.2

Take the version: a host has nothing to change, and no schema does. A service whose token was refused with
`Access.NotMember` is now decided on the rights of its client: check that those granted are those you mean.

To read the rights over HTTP, `Stellaegis.Access.Client` calls routes that the host of Access has from 6.2.0 only: update
that host first.

## [6.1.2] — 2026-11-16

On `Stellaegis.Primitives` 6.0.0, whose `Stellaegis.Primitives.Data` no longer references Dapper: an application
that takes the adapters of this package no longer receives Dapper through them. What the packages do is unchanged,
and so is their SQL.

### Changed

- **`Stellaegis.Primitives` 6.0.0, `Stellaegis.Caching` 5.0.2, Microsoft.Extensions 10.0.15 and
  `Microsoft.Data.SqlClient` 7.1.2.** The adapters stopped using Dapper in 6.1.1; until this version it still came
  with `Stellaegis.Primitives.Data` 5.x, which both adapters reference.
- **The repositories read each row by the names of its columns**, where 6.1.1 read it by position. By position, a
  row depends on the order of a list of columns written elsewhere. The statements and what they return are the
  same.

### Updating from 6.1.1

Take the version: a host has nothing to change in what it asks of this package. The version brings Primitives 6.0.0
to the host, and two things follow from that, both described in the CHANGELOG of Primitives, § *Updating from 5.6.0*:

1. **The other packages of the family the host references take a version that runs without what
   `Stellaegis.Primitives.Data` 6.0.0 removed.** That section lists the least version of each. An older PostgreSQL
   or SQL Server adapter restores on Primitives 6 and fails at its first query.
2. **Code of the host that used Dapper without referencing it now references it itself**: Dapper came through
   these packages, and no longer does.

## [6.1.1] — 2026-11-11

The stores talk to their engine through its provider, and the adapters no longer reference Dapper. What the packages
do is unchanged, and so is their SQL.

### Changed

- **`Stellaegis.Access.PostgreSQL` and `Stellaegis.Access.SqlServer` no longer reference Dapper.** Their repositories
  run `NpgsqlCommand` and `SqlCommand`, each parameter under its declared type, each row read by position. Dapper
  still comes with `Stellaegis.Primitives.Data` 5.x, which both adapters reference.
- **`Stellaegis.Caching` 5.0.1.**

### Updating from 6.1.0

Take the version: a host has nothing to change.

## [6.1.0] — 2026-11-09

On `Stellaegis.Primitives` 5.6.0. Its startup refuses a host it used to let through badly assembled, and it reads a
401 or a 403 of an internal call as a failure — which the client took for the answer of Access. A resource server
on Primitives 5.6.0 and `Stellaegis.Access.Client` 6.0.0 answers 500 to every person Access refuses: take this
version.

### Fixed

- **The client relays only a decision.** `HttpAccessDecision` read every problem details as the refusal of the
  person: on Primitives 5.6.0 a refusal of Access became a failure, and the resource server answered 500 instead of
  403; and a 401 of the client's own token reached the person as a refusal. A 204 is a yes, a 403 carrying a code of
  `AccessErrors` is the refusal, given back as that error; anything else — a 401, a 403 without such a code, a
  question found malformed, a success that is not the 204 — throws `HttpRequestException`.
- **A subject read from a token is never a job.** On a route that reads no request context, the policies took the
  subject from `sub` or `client_id` as it was: a token naming `job:install` was decided as that subject. They read it
  with `Actor.TryParseClaim` now, and a token naming a job is refused.

### Changed

- **`Stellaegis.Primitives` 5.6.0 and the 10.0.14 runtime.**

### Updating from 6.0.0

Take the version — on a resource server apart, before Primitives 5.6.0 reaches it. A host meets what the startup of
Primitives 5.6.0 now refuses, listed with its way out in the CHANGELOG of Primitives, § *Updating from 5.5.0*. A host
whose own actor source reads a claim reads it with `Actor.TryParseClaim`, as the example does. A client calling Access
in plain http to another machine declares `AllowPlainHttp`.

## [6.0.0] — 2026-10-23

The second factor at the decision, and the stores on SQL Server. A right of a person now says whether it requires a
session opened with a second factor — the operation's requirement, which the registry projects with the right —,
and the decision asks the session for one: without it, such a right is refused under its own code, which a refusal
of a policy now answers in its problem details.

### Migrating from 5.x

1. **Reinstall the schema.** `0001_authz.sql` is corrected in place — no database held real data yet: drop the
   schema `authz` (`drop schema authz cascade`) and run the installation again. The verification at startup refuses
   a schema installed from the 5.x script, and says so.
2. **Project rights, not operations, for persons.** `IAccessProjection.ReplaceUserGrantsAsync` and
   `ReplaceAdminGrantsAsync` take `IReadOnlyCollection<AccessGrant>`; `AccessGrant.Of(operation)` takes the
   requirement the module declares. The projection routes `PUT access/user-grants/…` and `access/admin-grants/…` take
   `[{ "operation", "requiresSecondFactor" }]`, and their `GET` answer it. The rights of clients are unchanged.
3. **Say whether the session proved a second factor.** `IAccessDecision.DecideAsync` takes `bool secondFactor`
   before the cancellation token; the decision routes take `secondFactor` in the question of a person, `false` when
   absent. `AddStellaegisAccessPolicies()` reads it from the `amr` of the principal, `mfa` under either name of the
   claim.
4. **Read the refusal as problem details.** A refusal of a policy answers 403 with the code instead of a bare 403,
   in place of ASP.NET Core's handler of the outcomes; a host that registered its own
   `IAuthorizationMiddlewareResultHandler` keeps it, and finds the error on `AccessRefusal`.
5. **A store of your own** implements `IUserGrantStore.FindAsync` and `IAdminGrantStore.FindAsync` in place of
   `HoldsAsync`, and lists and replaces `AccessGrant`s; `AccessDecisionCache.TryGetYes` and `SetYes` take the proof.

### Added

- `Stellaegis.Access.SqlServer`: the stores and the schema `authz` on SQL Server, the same tables and rules as on
  PostgreSQL, registered by `AddStellaegisAccessSqlServer` from `Stellaegis:Access:SqlServer`.
- `AccessGrant`, `AccessErrors.SecondFactorRequired` (`Access.SecondFactorRequired`), `AccessRefusal`.

### Changed

- The decision has four steps: admitted, holds the operation, proved a second factor when the right requires one,
  the client acting on one's behalf holds it too. The third is said only to whoever holds the operation.
- An operation given twice in a snapshot requires a second factor when either says so.
- The cache of a resource server apart keys a yes by the proof: a yes given to a session that proved a second factor
  never answers one that did not.
- The packages take `Stellaegis.Primitives` 5.3.0.

## [5.0.0] — 2026-10-21

First release of the packages: the authorization of the Stellaegis framework, extracted and rewritten on
`Stellaegis.Primitives` 5.1 as a decision on an actor, a space and an operation. They start at the major version
of the family. Access decides, and does nothing else: it knows neither accounts, nor tokens, nor roles, nor a
catalogue, and stops at the rights of calling.

### What it keeps from the framework

The decision point as a service of its own, in process or apart; effective rights projected flat by the registry,
never computed here; the three domains of the framework — the users of a tenant, the administrators of the
platform, the applications — each with its table and its decision route; the cache of decisions of a resource
server apart, five minutes, invalidated by segments.

### What changes for a host coming from the framework

1. **One question, three steps.** `IAccessDecision.DecideAsync(actor, space, operation)` replaces
   `IPermissionEvaluator.EvaluateUserAsync` and `EvaluateAdminAsync`: admitted in the space, holds the operation,
   the client acting on one's behalf holds it too. The answer is a `Result` with a code — `Access.NotMember`,
   `Access.Denied`, `Access.ViaDenied`.
2. **No policy prefix.** `user:`, `app:` and `admin:` are gone: a policy is named after an operation, `items.read`,
   and the domain is read from the request — a person in a compartment, a person in the shared space, a client.
   `AddStellaegisAccessPolicies()` replaces `AddStellaegisAuthorizationPolicies()`, and answers the policies
   `RequireAuthorizationPerOperation` of Primitives names.
3. **No `apiCode`.** `[StellaegisApiCode<TApi>]`, `IStellaegisApi` and `ApiCodeMetadataValidator` are gone: the
   operation carries its target, and the module its name.
4. **No expression.** `PermissionExpression`, its `*` and `+`, are gone: a route carries one operation; a
   combination is one more operation.
5. **The space is part of the key.** `tenant_slug` is replaced by the compartment, and a client's rights are keyed
   by the space it holds them in: a client of one compartment holds nothing in another, which the framework's
   evaluation of applications did not check.
6. **Membership is a projection, not a synthetic permission.** `TenantMembership`'s atom `tenant/enter` is replaced
   by the `memberships` table, projected by the registry; `AddStellaegisTenantIsolation` and its fallback policy,
   `TenantMembershipRequirement`, `TenantAnonymousRouteGuard` are gone — the startup check of Primitives holds the
   routes, and the decision fails closed without a membership.
7. **Four tables, one schema `authz`**: `memberships`, `user_grants`, `admin_grants`, `client_grants`, keyed on
   their columns, installed by `DatabaseLifecycle.InstallAsync([AccessDatabase.Value], …)` under an administration
   role and verified at every startup under the application's role, rather than applied by hand from `docs/sql`.
8. **Snapshots through `IAccessProjection`**, each one transaction, each publishing an `IEvent` —
   `GrantsChangedEvent`, `MembershipsChangedEvent`, `CompartmentRemovedEvent`, `SubjectRemovedEvent` — through
   `IEventPublisher`; the module subscribes to nothing, the host connects its bus. The `SyncAll…` of
   `IAuthorizationStore` and `UseStellaegisAuthorizationBackplane` are gone.
9. **A client acting on a person's behalf** is decided: the `Actor.Via` of Primitives, or the `act` claim of a token
   exchange, must hold the operation too. Whether the client may act for persons at all is the issuer's attribute,
   not a right here.
10. **No bootstrap seeder.** `AccessBootstrapSeeder`, which wrote the first administrator's rights straight into
    the store, is gone: the installation projects them, as the example's `install` verb does.
11. **`Stellaegis.Access.Client` replaces `Authorization.Client` and `Authorization.InProcess`**: one port,
    `IAccessDecision`, implemented over HTTP behind `AccessDecisionCache`; in process, the core is the decision and
    needs no client. `Stellaegis:ExternalServices:Access` becomes `Stellaegis:Access:Client`,
    `Stellaegis:Authorization:Cache` becomes `Stellaegis:Access:Cache`.
12. **The catalogue constants are gone.** `AdminPermissions`, `TenancyPermissions`, `TenancyRoleTemplates`, which
    the framework kept in `Authorization` for modules that were not it, belong to the modules that declare the
    operations and to the registry that holds the roles.
13. **`CurrentUser` is not taken over.** `ICurrentUserContext` is the actor of the request context of Primitives;
    the registry of user links per tenant database belongs to the platform.
