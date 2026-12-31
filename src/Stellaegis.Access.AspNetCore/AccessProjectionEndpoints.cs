using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Stellaegis.Primitives;
using Stellaegis.Primitives.AspNetCore;

namespace Stellaegis.Access.AspNetCore;

/// <summary>A right of a person, as the projection routes carry it.</summary>
/// <param name="Application">The code of the application the operation is granted in.</param>
/// <param name="Operation">The identity of the operation, <c>target.name</c>.</param>
/// <param name="RequiresSecondFactor">Whether the decision refuses the right to a session that did not prove a second factor.</param>
public sealed record ProjectedGrant(string Application, string Operation, bool RequiresSecondFactor = false)
{
    /// <summary>The right as the routes carry it.</summary>
    public static ProjectedGrant Of(AccessGrant grant) => new(Guard.NotNull(grant).Permission.Application, grant.Permission.Operation, grant.RequiresSecondFactor);
}

/// <summary>A right of a client, as the projection routes carry it: a client has no second factor.</summary>
/// <param name="Application">The code of the application the operation is granted in.</param>
/// <param name="Operation">The identity of the operation, <c>target.name</c>.</param>
public sealed record ProjectedPermission(string Application, string Operation)
{
    /// <summary>The permission as the routes carry it.</summary>
    public static ProjectedPermission Of(Permission permission) => new(Guard.NotNull(permission).Application, permission.Operation);
}

/// <summary>The compartments a person is admitted in, among several persons projected at once.</summary>
/// <param name="Subject">The person.</param>
/// <param name="Compartments">The compartments, all of them; empty when they are admitted in none.</param>
public sealed record ProjectedMemberships(string Subject, string[] Compartments);

/// <summary>The rights of a person in a compartment, among several persons projected at once.</summary>
/// <param name="Subject">The person.</param>
/// <param name="Compartment">The compartment.</param>
/// <param name="Grants">The rights, all of them; empty when they hold none there.</param>
public sealed record ProjectedUserGrants(string Subject, string Compartment, ProjectedGrant[] Grants);

/// <summary>
/// Maps the projection routes of Access, what a registry in another process writes through: snapshots, never
/// deltas. Each write goes through <see cref="IAccessProjection"/>, so that the event of the module is published
/// as it is in process; the reads list what a subject holds.
/// </summary>
/// <remarks>
/// Under <c>grants.write</c>:
/// <list type="bullet">
///   <item><c>PUT access/memberships/{subject}</c> — the compartments the person is admitted in, as an array; empty removes them all</item>
///   <item><c>PUT access/user-grants/{subject}/{compartment}</c> — the rights the person holds in the compartment, as an
///   array of <c>{ "application": "invoicing", "operation": "items.read", "requiresSecondFactor": false }</c></item>
///   <item><c>PUT access/memberships</c>, <c>PUT access/user-grants</c> — the same of several persons at once,
///   <see cref="MaxSnapshots"/> at most: an array of <c>{ "subject": …, "compartments": […] }</c>, of
///   <c>{ "subject": …, "compartment": …, "grants": […] }</c></item>
///   <item><c>PUT access/admin-grants/{subject}</c> — the rights the person holds in the shared space, in the same form</item>
///   <item><c>PUT access/client-grants/{subject}/{space}</c> — the rights the client holds in the space, <c>_shared</c> or a compartment,
///   as an array of <c>{ "application": "invoicing", "operation": "items.read" }</c></item>
///   <item><c>PUT access/compartments/{compartment}/suspension</c>, <c>DELETE</c> of the same — the compartment is suspended, it
///   resumes: what is projected in it stays</item>
///   <item><c>DELETE access/compartments/{compartment}</c> — the compartment is terminated</item>
///   <item><c>DELETE access/subjects/persons/{subject}</c>, <c>DELETE access/subjects/clients/{subject}</c> — the subject is gone</item>
/// </list>
/// Under <c>grants.read</c>, the <c>GET</c> of the four first routes, in the form their <c>PUT</c> takes — the memberships
/// without the compartments suspended —, and that of a suspension, 200 with a boolean. The module has no compartments: the routes
/// read no request context, and the host grants these operations, in the shared space, to the client of its
/// registry.
/// </remarks>
public static class AccessProjectionEndpoints
{
    /// <summary>The most snapshots a route takes at once.</summary>
    public const int MaxSnapshots = 1000;

    /// <summary>Maps the projection routes under <c>access</c>, relative to <paramref name="endpoints"/>.</summary>
    /// <returns>The group holding the routes, for the host's authorization and further conventions.</returns>
    public static RouteGroupBuilder MapAccessProjectionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        Guard.NotNull(endpoints);
        var group = endpoints.MapGroup("access")
            .BelongsTo<AccessModule>()
            .LoadsNoResource()
            .AddErrorTranslation();

        group.MapPut("/memberships/{subject}", async (string subject, string[] compartments, IAccessProjection projection, CancellationToken ct) =>
            {
                if (!IsSubject(subject) || compartments is null)
                    return Invalid("A membership snapshot names a person and an array of compartments.");
                if (Compartments(compartments, out var faulty) is not { } parsed)
                    return Invalid($"'{faulty}' is not a compartment.");
                await projection.ReplaceMembershipsAsync(subject, parsed, ct);
                return Results.NoContent();
            })
            .WithMetadata(AccessOperations.GrantsWrite)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        group.MapPut("/memberships", async (ProjectedMemberships[] snapshots, IAccessProjection projection, CancellationToken ct) =>
            {
                if (snapshots is null || snapshots.Length > MaxSnapshots)
                    return Invalid($"Several memberships are an array of {MaxSnapshots} snapshots at most.");
                var parsed = new List<MembershipSnapshot>(snapshots.Length);
                foreach (var snapshot in snapshots)
                {
                    if (!IsSubject(snapshot?.Subject) || snapshot!.Compartments is null)
                        return Invalid("A membership snapshot names a person and an array of compartments.");
                    if (Compartments(snapshot.Compartments, out var faulty) is not { } compartments)
                        return Invalid($"'{faulty}' is not a compartment.");
                    parsed.Add(new MembershipSnapshot(snapshot.Subject, compartments));
                }
                if (parsed.DistinctBy(snapshot => snapshot.Subject, StringComparer.Ordinal).Count() != parsed.Count)
                    return Invalid("A person comes once among several memberships.");
                await projection.ReplaceMembershipsAsync(parsed, ct);
                return Results.NoContent();
            })
            .WithMetadata(AccessOperations.GrantsWrite)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        group.MapPut("/user-grants", async (ProjectedUserGrants[] snapshots, IAccessProjection projection, CancellationToken ct) =>
            {
                if (snapshots is null || snapshots.Length > MaxSnapshots)
                    return Invalid($"Several grants are an array of {MaxSnapshots} snapshots at most.");
                var parsed = new List<UserGrantSnapshot>(snapshots.Length);
                foreach (var snapshot in snapshots)
                {
                    if (!IsSubject(snapshot?.Subject) || !Compartment.TryParse(snapshot!.Compartment, out var compartment))
                        return Invalid("A grant snapshot names a person and a compartment.");
                    if (Grants(snapshot.Grants) is not { } rights)
                        return Invalid($"A grant snapshot of a person is an array of rights, each an application and an operation — {Permission.Rule} — and whether it requires a second factor.");
                    parsed.Add(new UserGrantSnapshot(snapshot.Subject, compartment, rights));
                }
                if (parsed.DistinctBy(snapshot => (snapshot.Subject, snapshot.Compartment)).Count() != parsed.Count)
                    return Invalid("A person comes once per compartment among several grants.");
                await projection.ReplaceUserGrantsAsync(parsed, ct);
                return Results.NoContent();
            })
            .WithMetadata(AccessOperations.GrantsWrite)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        group.MapGet("/memberships/{subject}", async (string subject, IMembershipStore memberships, CancellationToken ct) =>
                IsSubject(subject)
                    ? Results.Ok((await memberships.ListAsync(subject, ct)).Select(compartment => compartment.Value).ToArray())
                    : Invalid("A subject is an actor."))
            .WithMetadata(AccessOperations.GrantsRead)
            .Produces<string[]>(StatusCodes.Status200OK);

        group.MapPut("/user-grants/{subject}/{compartment}", async (string subject, string compartment, ProjectedGrant[] grants, IAccessProjection projection, CancellationToken ct) =>
            {
                if (!IsSubject(subject) || !Compartment.TryParse(compartment, out var parsed))
                    return Invalid("A grant snapshot names a person and a compartment.");
                if (Grants(grants) is not { } rights)
                    return Invalid($"A grant snapshot of a person is an array of rights, each an application and an operation — {Permission.Rule} — and whether it requires a second factor.");
                await projection.ReplaceUserGrantsAsync(subject, parsed, rights, ct);
                return Results.NoContent();
            })
            .WithMetadata(AccessOperations.GrantsWrite)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        group.MapGet("/user-grants/{subject}/{compartment}", async (string subject, string compartment, IUserGrantStore grants, CancellationToken ct) =>
                IsSubject(subject) && Compartment.TryParse(compartment, out var parsed)
                    ? Results.Ok((await grants.ListAsync(subject, parsed, ct)).Select(ProjectedGrant.Of).ToArray())
                    : Invalid("A grant snapshot names a person and a compartment."))
            .WithMetadata(AccessOperations.GrantsRead)
            .Produces<ProjectedGrant[]>(StatusCodes.Status200OK);

        group.MapPut("/admin-grants/{subject}", async (string subject, ProjectedGrant[] grants, IAccessProjection projection, CancellationToken ct) =>
            {
                if (!IsSubject(subject))
                    return Invalid("A grant snapshot names a person.");
                if (Grants(grants) is not { } rights)
                    return Invalid($"A grant snapshot of a person is an array of rights, each an application and an operation — {Permission.Rule} — and whether it requires a second factor.");
                await projection.ReplaceAdminGrantsAsync(subject, rights, ct);
                return Results.NoContent();
            })
            .WithMetadata(AccessOperations.GrantsWrite)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        group.MapGet("/admin-grants/{subject}", async (string subject, IAdminGrantStore grants, CancellationToken ct) =>
                IsSubject(subject)
                    ? Results.Ok((await grants.ListAsync(subject, ct)).Select(ProjectedGrant.Of).ToArray())
                    : Invalid("A subject is an actor."))
            .WithMetadata(AccessOperations.GrantsRead)
            .Produces<ProjectedGrant[]>(StatusCodes.Status200OK);

        group.MapPut("/client-grants/{subject}/{space}", async (string subject, string space, ProjectedPermission[] permissions, IAccessProjection projection, CancellationToken ct) =>
            {
                if (!IsSubject(subject) || !SpaceSegments.TryParse(space, out var parsed))
                    return Invalid("A grant snapshot names a client and a space: a compartment, or _shared.");
                if (Permissions(permissions) is not { } rights)
                    return Invalid($"A grant snapshot of a client is an array of rights, each an application and an operation — {Permission.Rule}.");
                await projection.ReplaceClientGrantsAsync(subject, parsed, rights, ct);
                return Results.NoContent();
            })
            .WithMetadata(AccessOperations.GrantsWrite)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        group.MapGet("/client-grants/{subject}/{space}", async (string subject, string space, IClientGrantStore grants, CancellationToken ct) =>
                IsSubject(subject) && SpaceSegments.TryParse(space, out var parsed)
                    ? Results.Ok((await grants.ListAsync(subject, parsed, ct)).Select(ProjectedPermission.Of).ToArray())
                    : Invalid("A grant snapshot names a client and a space: a compartment, or _shared."))
            .WithMetadata(AccessOperations.GrantsRead)
            .Produces<ProjectedPermission[]>(StatusCodes.Status200OK);

        group.MapPut("/compartments/{compartment}/suspension", async (string compartment, IAccessProjection projection, CancellationToken ct) =>
            {
                if (!Compartment.TryParse(compartment, out var parsed))
                    return Invalid($"'{compartment}' is not a compartment.");
                await projection.SuspendCompartmentAsync(parsed, ct);
                return Results.NoContent();
            })
            .WithMetadata(AccessOperations.GrantsWrite)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        group.MapDelete("/compartments/{compartment}/suspension", async (string compartment, IAccessProjection projection, CancellationToken ct) =>
            {
                if (!Compartment.TryParse(compartment, out var parsed))
                    return Invalid($"'{compartment}' is not a compartment.");
                await projection.ResumeCompartmentAsync(parsed, ct);
                return Results.NoContent();
            })
            .WithMetadata(AccessOperations.GrantsWrite)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        group.MapGet("/compartments/{compartment}/suspension", async (string compartment, IAccessProjection projection, CancellationToken ct) =>
                Compartment.TryParse(compartment, out var parsed)
                    ? Results.Ok(await projection.IsCompartmentSuspendedAsync(parsed, ct))
                    : Invalid($"'{compartment}' is not a compartment."))
            .WithMetadata(AccessOperations.GrantsRead)
            .Produces<bool>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        group.MapDelete("/compartments/{compartment}", async (string compartment, IAccessProjection projection, CancellationToken ct) =>
            {
                if (!Compartment.TryParse(compartment, out var parsed))
                    return Invalid($"'{compartment}' is not a compartment.");
                await projection.RemoveCompartmentAsync(parsed, ct);
                return Results.NoContent();
            })
            .WithMetadata(AccessOperations.GrantsWrite)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        group.MapDelete("/subjects/persons/{subject}", async (string subject, IAccessProjection projection, CancellationToken ct) =>
            {
                if (!IsSubject(subject))
                    return Invalid("A subject is an actor.");
                await projection.RemoveSubjectAsync(AccessSubject.Person(subject), ct);
                return Results.NoContent();
            })
            .WithMetadata(AccessOperations.GrantsWrite)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        group.MapDelete("/subjects/clients/{subject}", async (string subject, IAccessProjection projection, CancellationToken ct) =>
            {
                if (!IsSubject(subject))
                    return Invalid("A subject is an actor.");
                await projection.RemoveSubjectAsync(AccessSubject.Client(subject), ct);
                return Results.NoContent();
            })
            .WithMetadata(AccessOperations.GrantsWrite)
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        return group;
    }

    private static IResult Invalid(string message) => Result.Failure(Error.Validation("Projection.Invalid", message)).ToHttpResult();

    private static bool IsSubject(string? subject) => Actor.TryParse(subject, out _);

    private static List<Compartment>? Compartments(string[] values, out string? faulty)
    {
        faulty = null;
        var compartments = new List<Compartment>(values.Length);
        foreach (var value in values)
        {
            if (!Compartment.TryParse(value, out var compartment))
            {
                faulty = value;
                return null;
            }
            compartments.Add(compartment);
        }
        return compartments;
    }

    // One faulty right refuses the snapshot: a snapshot is whole, or it is not one.
    private static List<Permission>? Permissions(ProjectedPermission[]? rights)
    {
        var permissions = new List<Permission>(rights?.Length ?? 0);
        foreach (var right in rights ?? [])
        {
            if (!Permission.TryOf(right?.Application, right?.Operation, out var permission))
                return null;
            permissions.Add(permission);
        }
        return rights is null ? null : permissions;
    }

    private static List<AccessGrant>? Grants(ProjectedGrant[]? rights)
        => Permissions(rights?.Select(right => right is null ? null! : new ProjectedPermission(right.Application, right.Operation)).ToArray()) is { } permissions
            ? permissions.Zip(rights!, (permission, right) => new AccessGrant(permission, right.RequiresSecondFactor)).ToList()
            : null;
}
