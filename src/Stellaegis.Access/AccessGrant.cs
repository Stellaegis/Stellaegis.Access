using Stellaegis.Primitives;

namespace Stellaegis.Access;

/// <summary>
/// A right of a person, as a registry projects it: a permission — an operation in an application,
/// <c>invoicing:documents.read</c> —, and whether the decision refuses it to a session that did not prove a second factor.
/// The requirement belongs to the operation — its module declares it, an installation hardens it —, never to the role that
/// grants it; the registry says it with each right, and Access keeps it beside the right.
/// </summary>
/// <param name="Permission">What is granted: the operation, in the application that mounts it.</param>
/// <param name="RequiresSecondFactor">Whether the session must have proven a second factor for the decision to say yes.</param>
public sealed record AccessGrant(Permission Permission, bool RequiresSecondFactor = false)
{
    /// <summary>The grant of <paramref name="operation"/> in <paramref name="application"/>, with the requirement its module declares.</summary>
    /// <exception cref="ArgumentException"><paramref name="application"/> is not an application code.</exception>
    public static AccessGrant Of(string application, Operation operation)
        => new(Permission.Of(application, operation), operation.RequiresSecondFactor);

    /// <summary>
    /// The grants, one per permission: one projected twice requires a second factor when either says so — the stricter
    /// wins.
    /// </summary>
    public static IReadOnlyList<AccessGrant> Merge(IEnumerable<AccessGrant> grants)
        => Guard.NotNull(grants)
            .GroupBy(grant => Guard.NotNull(grant).Permission)
            .Select(group => new AccessGrant(group.Key, group.Any(grant => grant.RequiresSecondFactor)))
            .ToList();
}
