using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Stellaegis.Primitives;
using Stellaegis.Primitives.AspNetCore;

namespace Stellaegis.Access.AspNetCore;

/// <summary>A decision asked for a person in a compartment.</summary>
/// <param name="Subject">The person, by the <c>sub</c> of their account.</param>
/// <param name="Compartment">The compartment the request acts in.</param>
/// <param name="Application">The code of the application the operation belongs to.</param>
/// <param name="Operation">The identity of the operation, <c>target.name</c>.</param>
/// <param name="Via">The client acting on the person's behalf, or <see langword="null"/>.</param>
/// <param name="SecondFactor">Whether the session of the person proved a second factor — what the caller read in the <c>amr</c> of its token.</param>
public sealed record UserDecisionRequest(string Subject, string Compartment, string Application, string Operation, string? Via = null, bool SecondFactor = false);

/// <summary>A decision asked for a person in the shared space — an operator of the platform.</summary>
/// <param name="Subject">The person, by the <c>sub</c> of their account.</param>
/// <param name="Application">The code of the application the operation belongs to.</param>
/// <param name="Operation">The identity of the operation, <c>target.name</c>.</param>
/// <param name="Via">The client acting on the person's behalf, or <see langword="null"/>.</param>
/// <param name="SecondFactor">Whether the session of the person proved a second factor — what the caller read in the <c>amr</c> of its token.</param>
public sealed record AdminDecisionRequest(string Subject, string Application, string Operation, string? Via = null, bool SecondFactor = false);

/// <summary>A decision asked for a client in a space.</summary>
/// <param name="Subject">The client, by its <c>client_id</c>.</param>
/// <param name="Space">The space, as a segment: a compartment, or <c>_shared</c>.</param>
/// <param name="Application">The code of the application the operation belongs to.</param>
/// <param name="Operation">The identity of the operation, <c>target.name</c>.</param>
/// <param name="Via">The client acting on the client's behalf, or <see langword="null"/>.</param>
/// <param name="SecondFactor">Unused for a client, which has no second factor; kept for the shape of the three questions.</param>
public sealed record ClientDecisionRequest(string Subject, string Space, string Application, string Operation, string? Via = null, bool SecondFactor = false);

/// <summary>What a person may do in an application, in a compartment, asked at once.</summary>
/// <param name="Subject">The person, by the <c>sub</c> of their account.</param>
/// <param name="Compartment">The compartment the request acts in.</param>
/// <param name="Application">The code of the application whose operations are asked.</param>
/// <param name="Via">The client acting on the person's behalf, or <see langword="null"/>.</param>
/// <param name="SecondFactor">Whether the session of the person proved a second factor.</param>
public sealed record UserRightsRequest(string Subject, string Compartment, string Application, string? Via = null, bool SecondFactor = false);

/// <summary>What a person may do in an application, in the shared space — an operator of the platform —, asked at once.</summary>
/// <param name="Subject">The person, by the <c>sub</c> of their account.</param>
/// <param name="Application">The code of the application whose operations are asked.</param>
/// <param name="Via">The client acting on the person's behalf, or <see langword="null"/>.</param>
/// <param name="SecondFactor">Whether the session of the person proved a second factor.</param>
public sealed record AdminRightsRequest(string Subject, string Application, string? Via = null, bool SecondFactor = false);

/// <summary>What a client may do in an application, in a space, asked at once.</summary>
/// <param name="Subject">The client, by its <c>client_id</c>.</param>
/// <param name="Space">The space, as a segment: a compartment, or <c>_shared</c>.</param>
/// <param name="Application">The code of the application whose operations are asked.</param>
/// <param name="Via">The client acting on the client's behalf, or <see langword="null"/>.</param>
public sealed record ClientRightsRequest(string Subject, string Space, string Application, string? Via = null);

/// <summary>
/// Maps the decision routes of Access, what a resource server apart calls through <c>Stellaegis.Access.Client</c>:
/// one route per domain, for the isolation of the three, the same decision behind. A yes answers 204, a refusal
/// 403 with the code of the error in the problem details, an ill-formed question 400. A question for a person says
/// whether the session proved a second factor; without it, a right that requires one is refused.
/// </summary>
/// <remarks>
/// <list type="bullet">
///   <item><c>POST access/users/decide</c> — a person in a compartment</item>
///   <item><c>POST access/admins/decide</c> — a person in the shared space</item>
///   <item><c>POST access/clients/decide</c> — a client in a space</item>
///   <item><c>POST access/users/rights</c>, <c>access/admins/rights</c>, <c>access/clients/rights</c> — the same three,
///   without an operation: the <see cref="AccessRights"/> of the subject, 200 with two empty lists when it holds nothing</item>
/// </list>
/// <para>
/// <b>Who may ask.</b> A caller asks about an application when it holds <c>decisions.read</c> in it, in the shared space:
/// <c>invoicing:decisions.read</c>. Access decides it itself, from the application the question names, and answers
/// <see cref="AccessErrors.AskerDenied"/> otherwise: a service serving two applications holds the two, and none learns the
/// rights held in another. The routes require an authenticated caller, and carry no operation, since the permission
/// depends on the question: <c>RequireAuthorizationPerPermission()</c> leaves them as they are. A host that declares them
/// <c>AllowAnonymous()</c>, its private network being its boundary, turns the check off.
/// </para>
/// <para>
/// The module has no compartments: the routes read no request context, and are mapped on a private network, called
/// machine to machine.
/// </para>
/// </remarks>
public static class AccessDecisionEndpoints
{
    /// <summary>Maps the decision routes under <c>access</c>, relative to <paramref name="endpoints"/>.</summary>
    /// <returns>The group holding the routes, for the host's authorization and further conventions.</returns>
    public static RouteGroupBuilder MapAccessDecisionEndpoints(this IEndpointRouteBuilder endpoints)
    {
        Guard.NotNull(endpoints);
        var group = endpoints.MapGroup("access")
            .BelongsTo<AccessModule>()
            .LoadsNoResource()
            .AddErrorTranslation();
        group.RequireAuthorization();

        group.MapPost("/users/decide", async (UserDecisionRequest request, HttpContext http, IAccessDecision decision, CancellationToken ct) =>
            {
                if (request is null || !Compartment.TryParse(request.Compartment, out var compartment))
                    return Invalid("A decision for a person names the compartment.");
                if (Question(request.Subject, request.Application, request.Operation, request.Via, SubjectKind.Person) is not { } question)
                    return Invalid("A decision names a subject, an application and an operation identity.");
                if (await RefusedAsync(http, decision, question.Permission.Application, ct) is { } refused)
                    return refused;
                return (await decision.DecideAsync(question.Subject, question.Via, compartment, question.Permission, request.SecondFactor, ct)).ToHttpResult();
            })
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        group.MapPost("/admins/decide", async (AdminDecisionRequest request, HttpContext http, IAccessDecision decision, CancellationToken ct) =>
            {
                if (request is null || Question(request.Subject, request.Application, request.Operation, request.Via, SubjectKind.Person) is not { } question)
                    return Invalid("A decision names a subject, an application and an operation identity.");
                if (await RefusedAsync(http, decision, question.Permission.Application, ct) is { } refused)
                    return refused;
                return (await decision.DecideAsync(question.Subject, question.Via, Space.Shared, question.Permission, request.SecondFactor, ct)).ToHttpResult();
            })
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        group.MapPost("/clients/decide", async (ClientDecisionRequest request, HttpContext http, IAccessDecision decision, CancellationToken ct) =>
            {
                if (request is null || !SpaceSegments.TryParse(request.Space, out var space))
                    return Invalid("A decision for a client names the space: a compartment, or _shared.");
                if (Question(request.Subject, request.Application, request.Operation, request.Via, SubjectKind.Client) is not { } question)
                    return Invalid("A decision names a subject, an application and an operation identity.");
                if (await RefusedAsync(http, decision, question.Permission.Application, ct) is { } refused)
                    return refused;
                return (await decision.DecideAsync(question.Subject, question.Via, space, question.Permission, secondFactor: false, ct)).ToHttpResult();
            })
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        group.MapPost("/users/rights", async (UserRightsRequest request, HttpContext http, IAccessRights rights, IAccessDecision decision, CancellationToken ct) =>
            {
                if (request is null || !Compartment.TryParse(request.Compartment, out var compartment))
                    return Invalid("The rights of a person are asked in a compartment.");
                if (!NameRules.IsApplicationCode(request.Application) || Subjects(request.Subject, request.Via, SubjectKind.Person) is not { } asked)
                    return Invalid("The rights are asked for a subject, in an application.");
                if (await RefusedAsync(http, decision, request.Application, ct) is { } refused)
                    return refused;
                return Results.Ok(await rights.ReadAsync(asked.Subject, asked.Via, compartment, request.Application, request.SecondFactor, ct));
            })
            .Produces<AccessRights>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        group.MapPost("/admins/rights", async (AdminRightsRequest request, HttpContext http, IAccessRights rights, IAccessDecision decision, CancellationToken ct) =>
            {
                if (request is null || !NameRules.IsApplicationCode(request.Application) || Subjects(request.Subject, request.Via, SubjectKind.Person) is not { } asked)
                    return Invalid("The rights are asked for a subject, in an application.");
                if (await RefusedAsync(http, decision, request.Application, ct) is { } refused)
                    return refused;
                return Results.Ok(await rights.ReadAsync(asked.Subject, asked.Via, Space.Shared, request.Application, request.SecondFactor, ct));
            })
            .Produces<AccessRights>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        group.MapPost("/clients/rights", async (ClientRightsRequest request, HttpContext http, IAccessRights rights, IAccessDecision decision, CancellationToken ct) =>
            {
                if (request is null || !SpaceSegments.TryParse(request.Space, out var space))
                    return Invalid("The rights of a client are asked in a space: a compartment, or _shared.");
                if (!NameRules.IsApplicationCode(request.Application) || Subjects(request.Subject, request.Via, SubjectKind.Client) is not { } asked)
                    return Invalid("The rights are asked for a subject, in an application.");
                if (await RefusedAsync(http, decision, request.Application, ct) is { } refused)
                    return refused;
                return Results.Ok(await rights.ReadAsync(asked.Subject, asked.Via, space, request.Application, secondFactor: false, ct));
            })
            .Produces<AccessRights>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status400BadRequest);

        return group;
    }

    private static IResult Invalid(string message) => Result.Failure(Error.Validation("Decision.Invalid", message)).ToHttpResult();

    // Who may ask depends on the question: the caller holds decisions.read in the application it asks about. A route the
    // host opened to anyone asks nobody.
    private static async Task<IResult?> RefusedAsync(HttpContext http, IAccessDecision decision, string application, CancellationToken ct)
    {
        if (http.GetEndpoint()?.Metadata.GetMetadata<IAllowAnonymous>() is not null)
            return null;
        var asks = Permission.Of(application, AccessOperations.DecisionsRead);
        return Callers.Read(http) is { } caller
            && (await decision.DecideAsync(caller.Subject, caller.Via, Space.Shared, asks, caller.SecondFactor, ct)).IsSuccess
                ? null
                : Result.Failure(AccessErrors.AskerDenied).ToHttpResult();
    }

    private static (AccessSubject Subject, AccessSubject? Via, Permission Permission)? Question(string? subject, string? application, string? operation, string? via, SubjectKind kind)
        => Subjects(subject, via, kind) is { } asked && Permission.TryOf(application, operation, out var permission)
            ? (asked.Subject, asked.Via, permission)
            : null;

    private static (AccessSubject Subject, AccessSubject? Via)? Subjects(string? subject, string? via, SubjectKind kind)
    {
        if (string.IsNullOrWhiteSpace(subject) || !Actor.TryParse(subject, out _))
            return null;
        if (via is not null && (string.IsNullOrWhiteSpace(via) || !Actor.TryParse(via, out _)))
            return null;
        return (new AccessSubject(kind, subject), via is null ? null : AccessSubject.Client(via));
    }
}
