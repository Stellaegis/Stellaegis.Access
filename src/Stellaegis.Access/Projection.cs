using Stellaegis.Primitives;

namespace Stellaegis.Access;

/// <summary>
/// How the rights get into Access: snapshots, never deltas. A registry — in process, or through the projection
/// routes of <c>Stellaegis.Access.AspNetCore</c> — says all the memberships of a person, all the rights of a
/// subject in a space, that a compartment is terminated, that a subject is gone; Access writes it flat. The host
/// calls these from its subscriptions to the registry's events. Each projection publishes an event of the module,
/// so that the decision caches of resource servers apart drop what changed.
/// </summary>
public interface IAccessProjection
{
    /// <summary>Replaces the compartments the person is admitted in; empty removes them all.</summary>
    Task ReplaceMembershipsAsync(string subject, IReadOnlyCollection<Compartment> compartments, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the rights of a person in a compartment, each with whether it requires a second factor; empty removes
    /// them all. A permission given twice requires a second factor when either says so.
    /// </summary>
    Task ReplaceUserGrantsAsync(string subject, Compartment compartment, IReadOnlyCollection<AccessGrant> grants, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the rights of a person in the shared space — what makes them an operator of the platform —, each with
    /// whether it requires a second factor; empty removes them all.
    /// </summary>
    Task ReplaceAdminGrantsAsync(string subject, IReadOnlyCollection<AccessGrant> grants, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the rights of a client in a space; empty removes them all, and the client is no longer admitted there.
    /// A client has no second factor: its rights are permissions alone.
    /// </summary>
    Task ReplaceClientGrantsAsync(string clientId, Space space, IReadOnlyCollection<Permission> permissions, CancellationToken cancellationToken = default);

    /// <summary>Removes every membership and every right granted in the compartment, once it is terminated.</summary>
    Task RemoveCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default);

    /// <summary>Removes every membership and every right of the subject, in every space, once it is gone.</summary>
    Task RemoveSubjectAsync(AccessSubject subject, CancellationToken cancellationToken = default);
}

/// <summary>The projection on the four stores, publishing an event after each write.</summary>
internal sealed class AccessProjection(
    IMembershipStore memberships,
    IUserGrantStore userGrants,
    IAdminGrantStore adminGrants,
    IClientGrantStore clientGrants,
    IEventPublisher publisher,
    TimeProvider time) : IAccessProjection
{
    public async Task ReplaceMembershipsAsync(string subject, IReadOnlyCollection<Compartment> compartments, CancellationToken cancellationToken = default)
    {
        Guard.NotWhiteSpace(subject);
        Guard.NotNull(compartments);
        await memberships.ReplaceAsync(subject, compartments, cancellationToken).ConfigureAwait(false);
        await publisher.PublishAsync(new MembershipsChangedEvent { OccurredAt = time.GetUtcNow(), Subject = subject }, cancellationToken).ConfigureAwait(false);
    }

    public async Task ReplaceUserGrantsAsync(string subject, Compartment compartment, IReadOnlyCollection<AccessGrant> grants, CancellationToken cancellationToken = default)
    {
        Guard.NotWhiteSpace(subject);
        Guard.NotNull(compartment);
        await userGrants.ReplaceAsync(subject, compartment, AccessGrant.Merge(grants), cancellationToken).ConfigureAwait(false);
        await publisher.PublishAsync(new GrantsChangedEvent { OccurredAt = time.GetUtcNow(), Subject = AccessSubject.Person(subject), Compartment = compartment }, cancellationToken).ConfigureAwait(false);
    }

    public async Task ReplaceAdminGrantsAsync(string subject, IReadOnlyCollection<AccessGrant> grants, CancellationToken cancellationToken = default)
    {
        Guard.NotWhiteSpace(subject);
        await adminGrants.ReplaceAsync(subject, AccessGrant.Merge(grants), cancellationToken).ConfigureAwait(false);
        await publisher.PublishAsync(new GrantsChangedEvent { OccurredAt = time.GetUtcNow(), Subject = AccessSubject.Person(subject), Compartment = null }, cancellationToken).ConfigureAwait(false);
    }

    public async Task ReplaceClientGrantsAsync(string clientId, Space space, IReadOnlyCollection<Permission> permissions, CancellationToken cancellationToken = default)
    {
        Guard.NotWhiteSpace(clientId);
        Guard.NotNull(space);
        await clientGrants.ReplaceAsync(clientId, space, Guard.NotNull(permissions), cancellationToken).ConfigureAwait(false);
        await publisher.PublishAsync(new GrantsChangedEvent { OccurredAt = time.GetUtcNow(), Subject = AccessSubject.Client(clientId), Compartment = space.Compartment }, cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default)
    {
        Guard.NotNull(compartment);
        await memberships.RemoveCompartmentAsync(compartment, cancellationToken).ConfigureAwait(false);
        await userGrants.RemoveCompartmentAsync(compartment, cancellationToken).ConfigureAwait(false);
        await clientGrants.RemoveCompartmentAsync(compartment, cancellationToken).ConfigureAwait(false);
        await publisher.PublishAsync(new CompartmentRemovedEvent { OccurredAt = time.GetUtcNow(), Compartment = compartment }, cancellationToken).ConfigureAwait(false);
    }

    public async Task RemoveSubjectAsync(AccessSubject subject, CancellationToken cancellationToken = default)
    {
        Guard.NotNull(subject);
        if (subject.Kind == SubjectKind.Person)
        {
            await memberships.RemoveSubjectAsync(subject.Id, cancellationToken).ConfigureAwait(false);
            await userGrants.RemoveSubjectAsync(subject.Id, cancellationToken).ConfigureAwait(false);
            await adminGrants.RemoveSubjectAsync(subject.Id, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await clientGrants.RemoveSubjectAsync(subject.Id, cancellationToken).ConfigureAwait(false);
        }
        await publisher.PublishAsync(new SubjectRemovedEvent { OccurredAt = time.GetUtcNow(), Subject = subject }, cancellationToken).ConfigureAwait(false);
    }
}
