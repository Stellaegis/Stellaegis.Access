# Stellaegis.Access

Stellaegis.Access is the decision point of a .NET application assembled on
[Stellaegis.Primitives](https://github.com/Stellaegis/Stellaegis.Primitives): one question — an actor, a space, an
operation in an application, and whether the session proved a second factor — and one answer, yes or no, with a code. It holds the
effective rights a registry projects into it, each saying whether it requires a second factor, and decides on them;
it is the rights system that answers the policy per permission `Stellaegis.Primitives.AspNetCore` attaches to a
module's routes.

It knows neither accounts (`Stellaegis.Identity`), nor tokens (`Stellaegis.Issuer`), nor roles nor catalogue
(`Stellaegis.Registry`). And it stops at the rights of calling: whether an actor may perform an operation in a
space. What they may do with the data a route loads is the application's, through the resource hook of Primitives.

The library targets .NET 10 and is released under the MIT license.

## Packages

| Package | Contents | Depends on |
| --- | --- | --- |
| `Stellaegis.Access` | The decision, the four stores as ports and in memory, the projection by snapshots and its events, the module and its operations | `Stellaegis.Primitives`, `Stellaegis.Primitives.Hosting` |
| `Stellaegis.Access.PostgreSQL` | The stores on PostgreSQL, and the `authz` schema declared as a module database for the installation and the verification | `Stellaegis.Primitives.Data`, Npgsql |
| `Stellaegis.Access.SqlServer` | The same stores and the same `authz` schema on SQL Server | `Stellaegis.Primitives.Data`, Microsoft.Data.SqlClient |
| `Stellaegis.Access.AspNetCore` | Access as the rights system of a host — the policy per permission, answered from the request —, the decision routes a resource server apart calls, the projection routes a registry in another process writes through | `Stellaegis.Primitives.AspNetCore`, ASP.NET Core |
| `Stellaegis.Access.Client` | The decision over HTTP, under the same port as in process, behind a cache of the decisions that the events of Access invalidate | `Stellaegis.Access`, `Stellaegis.Primitives.Hosting`, `Stellaegis.Caching` |

The five packages share one version. They started at the major version of Stellaegis.Primitives, 5; 7.0.0 runs on
Primitives 6.2.0.

## A host, in full

An enterprise application — one compartment, the company, and the shared space of the platform — whose rights are
Access, in process. This is `samples/Stellaegis.Access.Sample`, which runs as is on a PostgreSQL server and plays
with `curl` ([samples/README.md](samples/README.md)).

```csharp
var builder = WebApplication.CreateBuilder(args);

builder.Services.AddStellaegisFrame(ApplicationFrame.SingleCompartment("acme").WithSharedSpace());
builder.Services.AddStellaegisRequestContext(c => c.ActorFrom(PersonOrClient).ViaFromClaim("act"));
builder.Services.AddStellaegisModule(InventoryModule.Declaration);        // the host's module, its operations declared

builder.Services.AddStellaegisAccessPostgreSQL(builder.Configuration);    // Stellaegis:Access:PostgreSQL, or AddStellaegisAccessSqlServer
builder.Services.AddStellaegisAccessPolicies();                            // every policy named after a permission is Access's to answer

builder.Services.AddAuthentication(...).AddJwtBearer(...);                // the tokens of the host's issuer

var app = builder.Build();
await app.Services.VerifyStellaegisDatabasesAsync();   // the installation ran before, under another role: prove it

app.UseAuthentication();
app.UseAuthorization();

app.MapGroup("/api").OfApplication("inventory").MapInventoryEndpoints()
   .RequireAuthorizationPerPermission();              // "inventory:items.read", "inventory:items.write", …
app.MapGroup("/api/admin").OfApplication("inventory").MapInventoryAdminEndpoints()
   .RequireAuthorizationPerPermission();              // "inventory:items.purge", acting on a compartment
app.MapGroup("/api").MapAccessDecisionEndpoints();    // what a resource server apart calls: Access decides who may ask
app.MapGroup("/api").OfApplication("stellaegis").MapAccessProjectionEndpoints()
   .RequireAuthorizationPerPermission();              // what a registry apart writes through

app.Run();
```

What the host brings is its own: the tokens it accepts, its modules, and the registry that projects the rights.

## A right belongs to an application

Several applications may share one Access, one registry and one set of accounts, and mount the same module: reading the
documents of invoicing is not reading those of payroll. A right is therefore a **permission**, an operation in an
application, `invoicing:documents.read`, and the group of routes says which application it belongs to:

```csharp
app.MapGroup("/api/invoicing").OfApplication("invoicing").MapDocumentsEndpoints().RequireAuthorizationPerPermission();
app.MapGroup("/api/payroll").OfApplication("payroll").MapDocumentsEndpoints().RequireAuthorizationPerPermission();
```

An application alone names itself the same way. The written form names policies and appears in messages; the tables and
the routes keep the two parts apart, `application` and `operation`, each under its own grammar — `Permission` of
Primitives. A route that carries an operation and belongs to no application stops the host at startup.

## The decision

Four steps, each monotone — a step never widens what the previous one allowed:

1. **The actor is admitted in the space.** In a compartment, a person is admitted by a membership, a client by
   holding any right there. In the shared space, a person is admitted by holding any right of an operator of the
   platform, a client by holding any right there. Not admitted: `Access.NotMember`, whatever the operation.
2. **The actor holds the operation in the space.** Read from the domain of the actor: a person in a compartment
   from the user grants, a person in the shared space from the admin grants, a client from the client grants.
   Not held: `Access.Denied`.
3. **The session proved a second factor, when the right requires one.** A right of a person says whether it does —
   the operation's requirement, as its module declares it and the installation hardens it, which the registry
   projects with the right. Without the proof: `Access.SecondFactorRequired`, said only to whoever holds the
   operation — anyone else hears `Access.Denied`. A client has no second factor, and its rights never require one.
4. **The client acting on the actor's behalf holds it too.** When the actor comes through a client — the
   `Actor.Via` of Primitives, the `act` claim of a token exchange — the client must hold the operation in the space
   as well: the rights of a person are restricted by those of the client acting for them, never widened. Not held:
   `Access.ViaDenied`.

```csharp
Result decision = await access.DecideAsync(actor, space, Permission.Of("inventory", InventoryOperations.Write), secondFactor: false, ct);
```

`IAccessDecision` is the port, in process and over HTTP alike. A refusal never says which right would have been
needed. Whether the session proved a second factor is the caller's to say, from the token it read: the policies of a
host read it from the `amr` of the principal, which holds `mfa` (RFC 8176) after a second factor — `pwd`, `otp`,
`mfa` after a code of an authenticator, `pwd`, `mfa` after a recovery code, as `Stellaegis.Identity` writes them —,
under its name or the one ASP.NET Core maps it to.

A refusal of a policy answers 403 with problem details carrying the code — `Access.NotMember`, `Access.Denied`,
`Access.SecondFactorRequired`, `Access.ViaDenied` —, as the decision routes do: a client tells a session to open
again with a second factor from a right it does not hold. The answer replaces ASP.NET Core's handler of the
outcomes; a host that brought its own keeps it, and finds the error on `AccessRefusal`.

### What a caller may do, before they ask

A screen hides a menu or greys a button by the rights of the person in front of it. `IAccessRights` reads them at once,
where asking the decision takes one question per operation:

```csharp
app.MapGet("/api/me/operations", (HttpContext http, CancellationToken ct) => http.ReadAccessRightsAsync(ct))
   .OfApplication("inventory").RequireAuthorization();
// { "allowed": ["items.read"], "awaitingSecondFactor": ["payroll.pay"] }
```

`ReadAccessRightsAsync(ct)` takes the caller, the client acting for them, the space and the second factor from the request
as the policies do, the application from the route, and answers what the decision would: `allowed` now, and `awaitingSecondFactor`, held but refused to this
session until it proves one, which a screen offers rather than hides. On a route that reads the request context, the
space is the compartment of the request; on a route without one, the shared space. The route asks an authenticated
caller and no operation: whoever holds nothing gets two empty lists, never a refusal. ⚠ It is a courtesy, not the
boundary: each route decides again. A host on
`Stellaegis.Access.Client` reads them the same way, over HTTP, and never from its cache.

Whether a client may act on a person's behalf at all is not Access's to say: it is an attribute of the client at
the issuer, checked when the token carrying `act` is issued. Access only intersects.

## Three domains, three tables, one decision

Rights are kept where they are granted, in the `authz` schema — five tables, each keyed on its columns, no
surrogate key, no row-level security (the module has no compartment: the space is a column of the key):

| Domain | Table | Key |
| --- | --- | --- |
| persons in a compartment | `memberships`, `user_grants` | `(subject, compartment)`, `(subject, compartment, application, operation)`, with `requires_second_factor` |
| operators of the platform | `admin_grants` | `(subject, application, operation)`, the shared space implicit, with `requires_second_factor` |
| clients | `client_grants` | `(subject, space, application, operation)`, the space a compartment or `_shared` |
| compartments suspended | `suspended_compartments` | `(compartment)`: no one is admitted in it, person or client, and what is projected in it stays |

The SQL Server schema has the same tables, names and rules; its identifiers carry a binary collation, so that it
compares them exactly whatever the collation of the database, and every table is clustered on its key.

A subject is the value of an `Actor`: the `sub` of a person — the GUID `Stellaegis.Identity` issues, in its `N`
form —, the `client_id` of a client, or a `job:` actor, which only the code names: a subject read from a token is
read by `Actor.TryParseClaim`, and a token naming a job is refused. The operation is its identity, `target.name`, the one the
module declared and labelled its route with; the application is the code its group of routes names.

A client of a compartment is named after it, `c_{compartment}_{name}`, and holds rights in that compartment only;
a client of the platform holds them in the shared space. The decision needs neither convention: a client is admitted
where it holds a right, and nowhere else.

### Where the space of a decision comes from

| The route | The space of the decision |
| --- | --- |
| reads the request context (`RequireRequestContext()`) | `IRequestContext.Space`: the compartment of the request, or the shared space when the group is marked `InSharedSpace()` |
| belongs to a module without compartments, and reads no context | the shared space: the accounts, the issuer, Access itself are administered from the platform |
| acts on spaces (`ActsOnSpaces()`), the compartment named in its path | the shared space: the compartment is the object of the route, not the space of the decision — purging a compartment is an act of administration |

So an operator of the platform purges a compartment from the shared space, and a member of that compartment holding
`items.purge` there does not. And an operator who is also a member of a compartment is, inside that compartment,
exactly in the situation of any member: the rights of the shared space grant nothing in a compartment.

### Where the actor comes from

From the request context when the route reads one — the host chooses the claim —, from the principal otherwise:
a `client_id` alone, or equal to the `sub` as in the token of a service (RFC 9068), makes a client; `sub` then
`NameIdentifier` a person, whose `client_id` is the client they signed in through; the kind is named from the principal,
not guessed from the form of the value. The client acting on the actor's behalf is the `Actor.Via` of the context, or the
`act` claim.

⚠ The default actor source of Primitives reads `sub` and `NameIdentifier` only. A host that serves clients on
compartmented routes declares a source that reads `client_id` too, as the example does:

```csharp
builder.Services.AddStellaegisRequestContext(c => c.ActorFrom(http =>
    http.User.FindFirst("sub")?.Value ?? http.User.FindFirst("client_id")?.Value is { } v ? Actor.Parse(v) : null));
```

## Declare, install, grant, project, decide

Access is the last link of a chain whose other links are elsewhere:

1. **Declare**, in code. Each module declares its operations, `ModuleDeclaration.…WithOperations(...)`, and labels
   its routes with them. The application's own modules do the same.
2. **Install.** The installation of the host enumerates the modules and records the catalogue of their operations,
   and the default roles of the application, in the registry. No seeder.
3. **Grant.** The administrators create roles, assign them, and assign memberships, through the routes of the
   registry — the platform's for the shared space, the compartment's for a compartment.
4. **Project.** The registry computes the effective rights of a subject in a space and sends the snapshot to
   Access. Access writes it flat: it knows the result, never the roles.
5. **Decide.** The route carries its operation, the handler reads the actor and the space, Access answers.

The registry is `Stellaegis.Registry`. Until it is there, the example's `install` verb projects the snapshots
itself.

## The projection

Snapshots, never deltas. `IAccessProjection` is what a registry calls, in process or through the projection routes:

| | What it says |
| --- | --- |
| `ReplaceMembershipsAsync(subject, compartments)` | the compartments the person is admitted in; empty removes them all |
| `ReplaceUserGrantsAsync(subject, compartment, grants)` | the rights the person holds in the compartment, each an `AccessGrant(Permission, RequiresSecondFactor)` |
| `ReplaceMembershipsAsync(snapshots)`, `ReplaceUserGrantsAsync(snapshots)` | the same of several persons at once, a few hundred at a time: a `MembershipSnapshot(Subject, Compartments)`, a `UserGrantSnapshot(Subject, Compartment, Grants)` each |
| `ReplaceAdminGrantsAsync(subject, grants)` | the rights the person holds in the shared space |
| `ReplaceClientGrantsAsync(clientId, space, permissions)` | the permissions the client holds in the space |
| `SuspendCompartmentAsync(compartment)`, `ResumeCompartmentAsync(compartment)` | the compartment admits no one, person or client, until it resumes; its memberships and rights stay, and what is projected meanwhile is kept too. `IsCompartmentSuspendedAsync` says whether it is |
| `RemoveCompartmentAsync(compartment)` | the compartment is terminated: every membership and right in it is gone |
| `RemoveSubjectAsync(subject)` | the subject is gone: every membership and right of it, everywhere |

Each replacement is one transaction, and each publishes an event through the `IEventPublisher` of Primitives —
`GrantsChangedEvent`, `MembershipsChangedEvent`, `CompartmentRemovedEvent`, `SubjectRemovedEvent` — so that the
caches of resource servers apart drop what changed. Several snapshots at once are one transaction, all or none, and publish
`PersonsChangedEvent`, up to 200 persons each: a role that thousands of persons hold would otherwise put thousands of
events in the queue of a bus, which drops the oldest when it is full. The module subscribes to nothing: the host connects
its bus, and declares the five events on it, to everyone. A compartment suspended publishes `CompartmentRemovedEvent`, since a
cache drops the same; one that resumes publishes nothing, since a refusal is never cached.
A `Permission` is well formed by construction, and the tables check the two grammars again; a permission given twice in a
snapshot requires a second factor when either says so. `AccessGrant.Of(application, operation)` takes the requirement the
module declares on its `Operation`.

## Installing, then verifying

Two executants, two roles, as everywhere in the family: an installer installs, under a role that owns the schema;
the application verifies at every startup, under its own role, which was granted its data rights and never a DDL
right.

```csharp
await DatabaseLifecycle.InstallAsync([AccessDatabase.Value], frame, openAsAdministrator, applicationRole: "myapp_app");
```

The installation creates the schema, applies its scripts once and records each with its checksum, and grants the
application's role what it needs. The application then verifies — `AddStellaegisDatabaseVerification()` in a
generic host, `app.Services.VerifyStellaegisDatabasesAsync()` in an ASP.NET Core host — and refuses to start when
the schema is not installed, or not as the package declares it.

## The routes of Access

Under `MapAccessDecisionEndpoints`, what a resource server apart calls:

| Route | Body | Answer |
| --- | --- | --- |
| `POST access/users/decide` | `{ subject, compartment, application, operation, via?, secondFactor? }` | 204 yes; 403 with the code; 400 `Decision.Invalid` |
| `POST access/admins/decide` | `{ subject, application, operation, via?, secondFactor? }` | idem |
| `POST access/clients/decide` | `{ subject, space, application, operation, via? }` — `space` a compartment or `_shared` | idem |
| `POST access/users/rights`, `access/admins/rights`, `access/clients/rights` | the same without `operation` | 200 `{ allowed, awaitingSecondFactor }`, empty when nothing is held; 403 `Access.AskerDenied`; 400 `Decision.Invalid` |

**Who may ask.** A caller asks about an application when it holds `decisions.read` in it, in the shared space:
`invoicing:decisions.read`. Access decides that itself, from the application the question names, and answers 403
`Access.AskerDenied` otherwise. A host that serves two applications is one client holding two rights, and none learns what
is held in another application. These routes ask for an authenticated caller and carry no operation, since the permission
depends on the question; a host whose private network is the boundary maps them `.AllowAnonymous()`, and the check is off.

Under `MapAccessProjectionEndpoints`, what a registry in another process writes through, `grants.write` for the
writes, `grants.read` for the reads: `PUT`/`GET access/memberships/{subject}`, `access/user-grants/{subject}/{compartment}`,
`access/admin-grants/{subject}`, `access/client-grants/{subject}/{space}`; `DELETE access/compartments/{compartment}`,
`access/subjects/persons/{subject}`, `access/subjects/clients/{subject}`; `PUT`, `DELETE` and `GET
access/compartments/{compartment}/suspension`. `PUT access/memberships` takes several persons at once,
`[{ "subject": …, "compartments": […] }]`, and `PUT access/user-grants`, `[{ "subject": …, "compartment": …, "grants": […] }]`:
1,000 at most. The rights of a person travel as
`[{ "application": "inventory", "operation": "items.read", "requiresSecondFactor": false }]`, those of a client as
`[{ "application": "inventory", "operation": "items.read" }]`. `stellaegis:grants.write` writes the rights of every
application: it is the registry's, and no one else's.

Both groups belong to the module and read no request context: the host grants `decisions.read` to the clients of
its resource servers, each in the applications it serves, and `grants.write` to the client of its registry in the
application of the base, in the shared space, and maps them on a private network, called machine to machine.

## A resource server apart

A host without Access in process takes `Stellaegis.Access.Client`, and the same `AddStellaegisAccessPolicies()`:

```csharp
builder.Services.AddStellaegisAccessClient(builder.Configuration);   // Stellaegis:Access:Client, Stellaegis:Access:Cache
builder.Services.AddSingleton<IAccessClientTokenProvider, MyM2MToken>();   // the bearer it presents to the decision routes
builder.Services.AddStellaegisAccessPolicies();
```

`HttpAccessDecision` implements `IAccessDecision` over the three decision routes, choosing the route by the kind of
the subject and the space, and says whether the session proved a second factor. Only a decision reaches the person:
a 204 is a yes, a 403 carrying a code of `AccessErrors` the refusal; anything else throws `HttpRequestException`, and
the request fails — a 401 of the client's own token among them, or `Access.AskerDenied` when the client does not hold
`decisions.read` in the application it asks about: faults of the installation, which the person cannot mend. Behind it, `AccessDecisionCache`
keeps the yes only — a right granted is seen at once, a refusal is never kept; a yes given to a session that proved
a second factor never answers one that did not — for `Stellaegis:Access:Cache:Expiration`, five minutes unless set, under the segments of
the space and of the subjects. The host invalidates from its subscriptions to the events of Access:

```csharp
bus.Subscribe<GrantsChangedEvent>((e, _) => { cache.Invalidate(e); return Task.CompletedTask; });
```

## Options

| Section | Options |
| --- | --- |
| `Stellaegis:Access:PostgreSQL` or `Stellaegis:Access:SqlServer` | `ConnectionString`, under the application's role |
| `Stellaegis:Access:Client` | `BaseUrl` — the address the decision routes are mapped under —, `Timeout` |
| `Stellaegis:Access:Cache` | `Enabled`, `Expiration`, `SizeLimit` |

Every option is validated when the host starts.

## Tests

`tests/Stellaegis.Access.Tests`: each step of the decision in memory, persons and clients, compartments and the
shared space, two applications holding the same operation, the second factor and its proof, the intersection by `Via`, the snapshots and the removals and their
events; the four stores against PostgreSQL and SQL Server under the application's role, with the installation, the update from 6.x and the verification, the `CHECK`s of the schema, a
snapshot refused leaving the previous rights in place; the policies on the routes of a host — a member with and
without the right, a non-member, a client in its space and in another, a person through a client —, a route of a
module without compartments and a route acting on spaces decided in the shared space, the decision and projection
routes and who may call them, the refusals and their codes, a resource server apart on the test server and its
cache invalidated.

The database tests take the servers named by `STELLAEGIS_TEST_POSTGRESQL` and `STELLAEGIS_TEST_SQLSERVER`, and are
skipped without them. On SQL Server they create their database and drop it, and run as a user without login, by
`EXECUTE AS USER`. On GitHub, every commit on `main`, every pull request and every publication runs them against two
containers, and fails on any test skipped.

## Security

Report a vulnerability in private, as [the security policy](https://github.com/Stellaegis/Stellaegis.Access/security/policy) says,
and not in a public issue.

## License

MIT — see [LICENSE](LICENSE). Third-party notices are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
