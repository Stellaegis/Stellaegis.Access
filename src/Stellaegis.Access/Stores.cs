using Stellaegis.Primitives;

namespace Stellaegis.Access;

/// <summary>
/// Where the memberships of persons are kept: which compartments a person is admitted in. One row per
/// <c>(subject, compartment)</c>, replaced by snapshot: the registry says which compartments a person belongs to,
/// never which one to add. A suspended compartment admits no one, person or client, and keeps what was projected in it.
/// Each method is one atomic write.
/// </summary>
public interface IMembershipStore
{
    /// <summary>Whether the person is admitted in the compartment: a member of it, and it is not suspended.</summary>
    Task<bool> IsMemberAsync(string subject, Compartment compartment, CancellationToken cancellationToken = default);

    /// <summary>The compartments the person is admitted in, but those suspended.</summary>
    Task<IReadOnlyList<Compartment>> ListAsync(string subject, CancellationToken cancellationToken = default);

    /// <summary>Replaces the memberships of the person by <paramref name="compartments"/>; empty removes them all.</summary>
    Task ReplaceAsync(string subject, IReadOnlyCollection<Compartment> compartments, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the memberships of several persons, each once, in one transaction. By default one by one, each its own
    /// write: an adapter writes them in one.
    /// </summary>
    async Task ReplaceAsync(IReadOnlyCollection<MembershipSnapshot> snapshots, CancellationToken cancellationToken = default)
    {
        foreach (var snapshot in Guard.NotNull(snapshots))
            await ReplaceAsync(snapshot.Subject, snapshot.Compartments, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Suspends the compartment: it admits no one until it resumes, and everything projected in it stays. Nothing when it is
    /// suspended. A store that does not implement it refuses.
    /// </summary>
    Task SuspendCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default)
        => throw new NotSupportedException($"{GetType().Name} does not suspend a compartment.");

    /// <summary>Lifts the suspension of the compartment; nothing when it is not suspended.</summary>
    Task ResumeCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default) => Task.CompletedTask;

    /// <summary>Whether the compartment is suspended.</summary>
    Task<bool> IsCompartmentSuspendedAsync(Compartment compartment, CancellationToken cancellationToken = default) => Task.FromResult(false);

    /// <summary>Removes every membership of the compartment, once it is terminated.</summary>
    Task RemoveCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default);

    /// <summary>Removes every membership of the person, once the account is gone.</summary>
    Task RemoveSubjectAsync(string subject, CancellationToken cancellationToken = default);
}

/// <summary>
/// Where the rights of persons in compartments are kept: one row per <c>(subject, compartment, application,
/// operation)</c>, with whether it requires a second factor. Replaced by snapshot, a compartment at a time.
/// </summary>
public interface IUserGrantStore
{
    /// <summary>The right of the person on the permission in the compartment, or <see langword="null"/> when they do not hold it.</summary>
    Task<AccessGrant?> FindAsync(string subject, Compartment compartment, Permission permission, CancellationToken cancellationToken = default);

    /// <summary>The rights of the person in the compartment, in the order of their permissions.</summary>
    Task<IReadOnlyList<AccessGrant>> ListAsync(string subject, Compartment compartment, CancellationToken cancellationToken = default);

    /// <summary>Replaces the rights of the person in the compartment by <paramref name="grants"/>, one per permission; empty removes them all.</summary>
    Task ReplaceAsync(string subject, Compartment compartment, IReadOnlyCollection<AccessGrant> grants, CancellationToken cancellationToken = default);

    /// <summary>
    /// Replaces the rights of several persons, each once per compartment, in one transaction. By default one by one, each
    /// its own write: an adapter writes them in one.
    /// </summary>
    async Task ReplaceAsync(IReadOnlyCollection<UserGrantSnapshot> snapshots, CancellationToken cancellationToken = default)
    {
        foreach (var snapshot in Guard.NotNull(snapshots))
            await ReplaceAsync(snapshot.Subject, snapshot.Compartment, snapshot.Grants, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Removes every right granted in the compartment, once it is terminated.</summary>
    Task RemoveCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default);

    /// <summary>Removes every right of the person, in every compartment.</summary>
    Task RemoveSubjectAsync(string subject, CancellationToken cancellationToken = default);
}

/// <summary>
/// Where the rights of the operators of the platform are kept: one row per <c>(subject, application, operation)</c>, the
/// shared space implicit, with whether it requires a second factor. A person with any row here is admitted in the shared
/// space. Replaced by snapshot.
/// </summary>
public interface IAdminGrantStore
{
    /// <summary>The right of the person on the permission in the shared space, or <see langword="null"/> when they do not hold it.</summary>
    Task<AccessGrant?> FindAsync(string subject, Permission permission, CancellationToken cancellationToken = default);

    /// <summary>Whether the person holds any operation in the shared space — is an operator of the platform.</summary>
    Task<bool> HasAnyAsync(string subject, CancellationToken cancellationToken = default);

    /// <summary>The rights of the person in the shared space, in the order of their permissions.</summary>
    Task<IReadOnlyList<AccessGrant>> ListAsync(string subject, CancellationToken cancellationToken = default);

    /// <summary>Replaces the rights of the person in the shared space by <paramref name="grants"/>, one per permission; empty removes them all.</summary>
    Task ReplaceAsync(string subject, IReadOnlyCollection<AccessGrant> grants, CancellationToken cancellationToken = default);

    /// <summary>Removes every right of the person in the shared space.</summary>
    Task RemoveSubjectAsync(string subject, CancellationToken cancellationToken = default);
}

/// <summary>
/// Where the rights of clients are kept: one row per <c>(client, space, application, operation)</c>, the space a
/// compartment or the shared space. A client with any row in a space is admitted in it: a client of a compartment has rights in
/// its own compartment and nowhere else, a client of the platform in the shared space. Replaced by snapshot, a
/// space at a time.
/// </summary>
public interface IClientGrantStore
{
    /// <summary>Whether the client holds the permission in the space.</summary>
    Task<bool> HoldsAsync(string clientId, Space space, Permission permission, CancellationToken cancellationToken = default);

    /// <summary>Whether the client holds any operation in the space, and the space is not a suspended compartment — is admitted in it.</summary>
    Task<bool> HasAnyAsync(string clientId, Space space, CancellationToken cancellationToken = default);

    /// <summary>The permissions the client holds in the space, in their order.</summary>
    Task<IReadOnlyList<Permission>> ListAsync(string clientId, Space space, CancellationToken cancellationToken = default);

    /// <summary>Replaces the rights of the client in the space by <paramref name="permissions"/>; empty removes them all.</summary>
    Task ReplaceAsync(string clientId, Space space, IReadOnlyCollection<Permission> permissions, CancellationToken cancellationToken = default);

    /// <summary>Removes every right granted in the compartment, once it is terminated.</summary>
    Task RemoveCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default);

    /// <summary>Removes every right of the client, in every space.</summary>
    Task RemoveSubjectAsync(string clientId, CancellationToken cancellationToken = default);
}
