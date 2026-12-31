using Stellaegis.Primitives;

namespace Stellaegis.Access;

/// <summary>
/// What a subject may do in one application, in a space, read at once: what a screen of that application needs to know before
/// it offers a gesture. Each list holds the identities of its operations, <c>target.name</c>, in their order.
/// </summary>
/// <param name="Allowed">The operations a decision would allow to this session.</param>
/// <param name="AwaitingSecondFactor">
/// The operations held that a decision would refuse to this session alone, for want of a second factor: a screen offers
/// to prove one rather than hide them.
/// </param>
public sealed record AccessRights(IReadOnlyList<string> Allowed, IReadOnlyList<string> AwaitingSecondFactor)
{
    /// <summary>Nothing held.</summary>
    public static AccessRights None { get; } = new([], []);
}

/// <summary>
/// Reads the operations of an application a subject holds in a space, as <see cref="IAccessDecision"/> decides them one by one: admitted
/// in the space, holding the operation, the client acting on their behalf holding it too. A courtesy to the caller,
/// never the boundary: the route decides again, on the rights of that moment.
/// </summary>
public interface IAccessRights
{
    /// <summary>
    /// The rights of an actor in <paramref name="application"/>, whose subject is read from its form (<see cref="AccessSubject.Of"/>), and whose
    /// <see cref="Actor.Via"/>, when present, is the client acting on its behalf.
    /// </summary>
    Task<AccessRights> ReadAsync(Actor actor, Space space, string application, bool secondFactor, CancellationToken cancellationToken = default);

    /// <summary>
    /// The rights in <paramref name="application"/> of a subject the caller has named, <paramref name="via"/> being the client acting on its behalf, or
    /// <see langword="null"/>, and <paramref name="secondFactor"/> whether the session of the person proved a second
    /// factor. A subject not admitted in the space holds nothing there.
    /// </summary>
    Task<AccessRights> ReadAsync(AccessSubject subject, AccessSubject? via, Space space, string application, bool secondFactor, CancellationToken cancellationToken = default);
}

/// <summary>The rights read from the four stores of the domains.</summary>
internal sealed class AccessRightsReader(
    IMembershipStore memberships,
    IUserGrantStore userGrants,
    IAdminGrantStore adminGrants,
    IClientGrantStore clientGrants) : IAccessRights
{
    public Task<AccessRights> ReadAsync(Actor actor, Space space, string application, bool secondFactor, CancellationToken cancellationToken = default)
    {
        Guard.NotNull(actor);
        return ReadAsync(AccessSubject.Of(actor), actor.Via is { } via ? AccessSubject.Of(via) : null, space, application, secondFactor, cancellationToken);
    }

    public async Task<AccessRights> ReadAsync(AccessSubject subject, AccessSubject? via, Space space, string application, bool secondFactor, CancellationToken cancellationToken = default)
    {
        Guard.NotNull(subject);
        Guard.NotNull(space);
        Guard.Satisfies(application, NameRules.IsApplicationCode, $"'{application}' is not a valid application code: {NameRules.ApplicationCodeRule}.");

        var held = (await HeldAsync(subject, space, cancellationToken).ConfigureAwait(false))
            .Where(grant => string.Equals(grant.Permission.Application, application, StringComparison.Ordinal))
            .ToList();
        if (held.Count == 0)
            return AccessRights.None;

        // What the client does not hold is out of both lists: a second factor would not open it. A via is a client
        // whatever its form says, as the decision takes it.
        if (via is not null)
        {
            var through = (await clientGrants.ListAsync(via.Id, space, cancellationToken).ConfigureAwait(false)).ToHashSet();
            held = held.Where(grant => through.Contains(grant.Permission)).ToList();
        }

        return new AccessRights(
            Identities(held.Where(grant => secondFactor || !grant.RequiresSecondFactor)),
            Identities(held.Where(grant => !secondFactor && grant.RequiresSecondFactor)));
    }

    // In the shared space, holding anything is being admitted: the list says both. A compartment may be suspended.
    private async Task<IReadOnlyList<AccessGrant>> HeldAsync(AccessSubject subject, Space space, CancellationToken cancellationToken)
    {
        if (subject.Kind == SubjectKind.Client)
        {
            if (space.Compartment is not null && !await clientGrants.HasAnyAsync(subject.Id, space, cancellationToken).ConfigureAwait(false))
                return [];
            return (await clientGrants.ListAsync(subject.Id, space, cancellationToken).ConfigureAwait(false)).Select(permission => new AccessGrant(permission)).ToList();
        }
        if (space.Compartment is not { } compartment)
            return await adminGrants.ListAsync(subject.Id, cancellationToken).ConfigureAwait(false);
        return await memberships.IsMemberAsync(subject.Id, compartment, cancellationToken).ConfigureAwait(false)
            ? await userGrants.ListAsync(subject.Id, compartment, cancellationToken).ConfigureAwait(false)
            : [];
    }

    private static List<string> Identities(IEnumerable<AccessGrant> grants)
        => grants.Select(grant => grant.Permission.Operation).Order(StringComparer.Ordinal).ToList();
}
