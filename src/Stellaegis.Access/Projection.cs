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
    /// Replaces the memberships of several persons at once, in one transaction: what a registry calls when a change
    /// touches many — a compartment that resumes —, a few hundred at a time. Each person comes once. A
    /// <see cref="PersonsChangedEvent"/> says it, instead of an event a person: a host whose bus declares its events
    /// declares that one. An implementation of the host's own replaces them one by one unless it says otherwise.
    /// </summary>
    async Task ReplaceMembershipsAsync(IReadOnlyCollection<MembershipSnapshot> snapshots, CancellationToken cancellationToken = default)
    {
        foreach (var snapshot in Guard.NotNull(snapshots))
            await ReplaceMembershipsAsync(snapshot.Subject, snapshot.Compartments, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Replaces the rights of several persons, each in a compartment, at once: as
    /// <see cref="ReplaceMembershipsAsync(IReadOnlyCollection{MembershipSnapshot}, CancellationToken)"/>, for a role that
    /// changed or a compartment that resumes. Each person comes once per compartment.
    /// </summary>
    async Task ReplaceUserGrantsAsync(IReadOnlyCollection<UserGrantSnapshot> snapshots, CancellationToken cancellationToken = default)
    {
        foreach (var snapshot in Guard.NotNull(snapshots))
            await ReplaceUserGrantsAsync(snapshot.Subject, snapshot.Compartment, snapshot.Grants, cancellationToken).ConfigureAwait(false);
    }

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

    /// <summary>
    /// Suspends the compartment: no one is admitted in it, person or client, until it resumes. What was projected in it stays, and
    /// what is projected meanwhile is written: both count again once it resumes. An implementation of the host's own that does not
    /// suspend refuses.
    /// </summary>
    Task SuspendCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default)
        => throw new NotSupportedException($"{GetType().Name} does not suspend a compartment.");

    /// <summary>Lifts the suspension of the compartment: what is projected in it counts again. Nothing when it is not suspended.</summary>
    Task ResumeCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>
    /// Whether the compartment is suspended here: a registry that suspended one by removing it finds none, and projects its
    /// members again.
    /// </summary>
    Task<bool> IsCompartmentSuspendedAsync(Compartment compartment, CancellationToken cancellationToken = default) => Task.FromResult(false);

    /// <summary>Removes every membership and every right granted in the compartment, and its suspension, once it is terminated.</summary>
    Task RemoveCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default);

    /// <summary>Removes every membership and every right of the subject, in every space, once it is gone.</summary>
    Task RemoveSubjectAsync(AccessSubject subject, CancellationToken cancellationToken = default);
}

/// <summary>The compartments a person is admitted in, all of them: a snapshot among several written at once.</summary>
/// <param name="Subject">The person, by the <c>sub</c> of their account.</param>
/// <param name="Compartments">The compartments; empty when they are admitted in none.</param>
public sealed record MembershipSnapshot(string Subject, IReadOnlyCollection<Compartment> Compartments);

/// <summary>The rights of a person in a compartment, all of them: a snapshot among several written at once.</summary>
/// <param name="Subject">The person, by the <c>sub</c> of their account.</param>
/// <param name="Compartment">The compartment.</param>
/// <param name="Grants">The rights; empty when they hold none there.</param>
public sealed record UserGrantSnapshot(string Subject, Compartment Compartment, IReadOnlyCollection<AccessGrant> Grants);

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

    public async Task ReplaceMembershipsAsync(IReadOnlyCollection<MembershipSnapshot> snapshots, CancellationToken cancellationToken = default)
    {
        Guard.NotNull(snapshots);
        foreach (var snapshot in snapshots)
        {
            Guard.NotWhiteSpace(snapshot.Subject);
            Guard.NotNull(snapshot.Compartments);
        }
        if (snapshots.DistinctBy(snapshot => snapshot.Subject, StringComparer.Ordinal).Count() != snapshots.Count)
            throw new ArgumentException("A person comes once among the snapshots of memberships.", nameof(snapshots));
        if (snapshots.Count == 0)
            return;
        await memberships.ReplaceAsync(snapshots, cancellationToken).ConfigureAwait(false);
        await PublishAsync(snapshots.Select(snapshot => snapshot.Subject), cancellationToken).ConfigureAwait(false);
    }

    public async Task ReplaceUserGrantsAsync(IReadOnlyCollection<UserGrantSnapshot> snapshots, CancellationToken cancellationToken = default)
    {
        Guard.NotNull(snapshots);
        foreach (var snapshot in snapshots)
        {
            Guard.NotWhiteSpace(snapshot.Subject);
            Guard.NotNull(snapshot.Compartment);
        }
        if (snapshots.DistinctBy(snapshot => (snapshot.Subject, snapshot.Compartment)).Count() != snapshots.Count)
            throw new ArgumentException("A person comes once per compartment among the snapshots of rights.", nameof(snapshots));
        if (snapshots.Count == 0)
            return;
        await userGrants.ReplaceAsync([.. snapshots.Select(snapshot => snapshot with { Grants = AccessGrant.Merge(snapshot.Grants) })], cancellationToken).ConfigureAwait(false);
        await PublishAsync(snapshots.Select(snapshot => snapshot.Subject), cancellationToken).ConfigureAwait(false);
    }

    // An event names a bounded number of persons: a transport bounds the size of a message.
    private async Task PublishAsync(IEnumerable<string> subjects, CancellationToken cancellationToken)
    {
        foreach (var some in subjects.Distinct(StringComparer.Ordinal).Chunk(PersonsChangedEvent.MaxSubjects))
            await publisher.PublishAsync(new PersonsChangedEvent { OccurredAt = time.GetUtcNow(), Subjects = some }, cancellationToken).ConfigureAwait(false);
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

    public async Task SuspendCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default)
    {
        Guard.NotNull(compartment);
        await memberships.SuspendCompartmentAsync(compartment, cancellationToken).ConfigureAwait(false);
        // The caches drop the same as for a compartment removed. A compartment that resumes needs no event: a refusal is never cached.
        await publisher.PublishAsync(new CompartmentRemovedEvent { OccurredAt = time.GetUtcNow(), Compartment = compartment }, cancellationToken).ConfigureAwait(false);
    }

    public Task ResumeCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default)
        => memberships.ResumeCompartmentAsync(Guard.NotNull(compartment), cancellationToken);

    public Task<bool> IsCompartmentSuspendedAsync(Compartment compartment, CancellationToken cancellationToken = default)
        => memberships.IsCompartmentSuspendedAsync(Guard.NotNull(compartment), cancellationToken);

    public async Task RemoveCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default)
    {
        Guard.NotNull(compartment);
        await memberships.RemoveCompartmentAsync(compartment, cancellationToken).ConfigureAwait(false);
        await userGrants.RemoveCompartmentAsync(compartment, cancellationToken).ConfigureAwait(false);
        await clientGrants.RemoveCompartmentAsync(compartment, cancellationToken).ConfigureAwait(false);
        // Last: interrupted before, a suspended compartment stays closed.
        await memberships.ResumeCompartmentAsync(compartment, cancellationToken).ConfigureAwait(false);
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
