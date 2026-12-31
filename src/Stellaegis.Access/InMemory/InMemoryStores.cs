using System.Collections.Concurrent;
using Stellaegis.Primitives;

namespace Stellaegis.Access.InMemory;

/// <summary>The rights, in memory: for development and tests, lost with the process. One set per domain.</summary>
public sealed class InMemoryAccessData
{
    /// <summary>The memberships: subject → compartments.</summary>
    internal ConcurrentDictionary<string, HashSet<Compartment>> Memberships { get; } = new(StringComparer.Ordinal);

    /// <summary>The user grants: (subject, compartment) → permission → whether it requires a second factor.</summary>
    internal ConcurrentDictionary<(string Subject, Compartment Compartment), Dictionary<Permission, bool>> UserGrants { get; } = new();

    /// <summary>The admin grants: subject → permission → whether it requires a second factor.</summary>
    internal ConcurrentDictionary<string, Dictionary<Permission, bool>> AdminGrants { get; } = new(StringComparer.Ordinal);

    /// <summary>The client grants: (client, space) → permissions.</summary>
    internal ConcurrentDictionary<(string Client, Space Space), HashSet<Permission>> ClientGrants { get; } = new();

    /// <summary>The compartments suspended; the value says nothing.</summary>
    internal ConcurrentDictionary<Compartment, bool> Suspended { get; } = new();

    /// <summary>Removes every right, membership and suspension.</summary>
    public void Clear()
    {
        Memberships.Clear();
        UserGrants.Clear();
        AdminGrants.Clear();
        ClientGrants.Clear();
        Suspended.Clear();
    }

    internal static HashSet<Permission> Set(IReadOnlyCollection<Permission> values) => [.. values];

    internal static Dictionary<Permission, bool> Map(IReadOnlyCollection<AccessGrant> grants)
        => AccessGrant.Merge(grants).ToDictionary(grant => grant.Permission, grant => grant.RequiresSecondFactor);
}

internal sealed class InMemoryMembershipStore(InMemoryAccessData data) : IMembershipStore
{
    public Task<bool> IsMemberAsync(string subject, Compartment compartment, CancellationToken cancellationToken = default)
        => Task.FromResult(!data.Suspended.ContainsKey(compartment) && data.Memberships.TryGetValue(subject, out var set) && Contains(set, compartment));

    public Task<IReadOnlyList<Compartment>> ListAsync(string subject, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<Compartment>>(data.Memberships.TryGetValue(subject, out var set) ? Snapshot(set).Where(compartment => !data.Suspended.ContainsKey(compartment)).ToList() : []);

    public Task ReplaceAsync(string subject, IReadOnlyCollection<Compartment> compartments, CancellationToken cancellationToken = default)
    {
        if (compartments.Count == 0)
            data.Memberships.TryRemove(subject, out _);
        else
            data.Memberships[subject] = [.. compartments];
        return Task.CompletedTask;
    }

    public Task RemoveCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default)
    {
        foreach (var (subject, set) in data.Memberships)
        {
            lock (set)
                set.Remove(compartment);
            if (set.Count == 0)
                data.Memberships.TryRemove(subject, out _);
        }
        return Task.CompletedTask;
    }

    public Task RemoveSubjectAsync(string subject, CancellationToken cancellationToken = default)
    {
        data.Memberships.TryRemove(subject, out _);
        return Task.CompletedTask;
    }

    public Task SuspendCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default)
    {
        data.Suspended[compartment] = true;
        return Task.CompletedTask;
    }

    public Task ResumeCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default)
    {
        data.Suspended.TryRemove(compartment, out _);
        return Task.CompletedTask;
    }

    public Task<bool> IsCompartmentSuspendedAsync(Compartment compartment, CancellationToken cancellationToken = default)
        => Task.FromResult(data.Suspended.ContainsKey(compartment));

    private static bool Contains(HashSet<Compartment> set, Compartment compartment)
    {
        lock (set)
            return set.Contains(compartment);
    }

    private static List<Compartment> Snapshot(HashSet<Compartment> set)
    {
        lock (set)
            return set.OrderBy(c => c.Value, StringComparer.Ordinal).ToList();
    }
}

internal sealed class InMemoryUserGrantStore(InMemoryAccessData data) : IUserGrantStore
{
    public Task<AccessGrant?> FindAsync(string subject, Compartment compartment, Permission permission, CancellationToken cancellationToken = default)
        => Task.FromResult(data.UserGrants.TryGetValue((subject, compartment), out var map) ? Grants.Find(map, permission) : null);

    public Task<IReadOnlyList<AccessGrant>> ListAsync(string subject, Compartment compartment, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AccessGrant>>(data.UserGrants.TryGetValue((subject, compartment), out var map) ? Grants.Snapshot(map) : []);

    public Task ReplaceAsync(string subject, Compartment compartment, IReadOnlyCollection<AccessGrant> grants, CancellationToken cancellationToken = default)
    {
        if (grants.Count == 0)
            data.UserGrants.TryRemove((subject, compartment), out _);
        else
            data.UserGrants[(subject, compartment)] = InMemoryAccessData.Map(grants);
        return Task.CompletedTask;
    }

    public Task RemoveCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default)
    {
        foreach (var key in data.UserGrants.Keys.Where(k => k.Compartment == compartment).ToList())
            data.UserGrants.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    public Task RemoveSubjectAsync(string subject, CancellationToken cancellationToken = default)
    {
        foreach (var key in data.UserGrants.Keys.Where(k => string.Equals(k.Subject, subject, StringComparison.Ordinal)).ToList())
            data.UserGrants.TryRemove(key, out _);
        return Task.CompletedTask;
    }
}

internal sealed class InMemoryAdminGrantStore(InMemoryAccessData data) : IAdminGrantStore
{
    public Task<AccessGrant?> FindAsync(string subject, Permission permission, CancellationToken cancellationToken = default)
        => Task.FromResult(data.AdminGrants.TryGetValue(subject, out var map) ? Grants.Find(map, permission) : null);

    public Task<bool> HasAnyAsync(string subject, CancellationToken cancellationToken = default)
        => Task.FromResult(data.AdminGrants.TryGetValue(subject, out var map) && Grants.Any(map));

    public Task<IReadOnlyList<AccessGrant>> ListAsync(string subject, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<AccessGrant>>(data.AdminGrants.TryGetValue(subject, out var map) ? Grants.Snapshot(map) : []);

    public Task ReplaceAsync(string subject, IReadOnlyCollection<AccessGrant> grants, CancellationToken cancellationToken = default)
    {
        if (grants.Count == 0)
            data.AdminGrants.TryRemove(subject, out _);
        else
            data.AdminGrants[subject] = InMemoryAccessData.Map(grants);
        return Task.CompletedTask;
    }

    public Task RemoveSubjectAsync(string subject, CancellationToken cancellationToken = default)
    {
        data.AdminGrants.TryRemove(subject, out _);
        return Task.CompletedTask;
    }
}

internal sealed class InMemoryClientGrantStore(InMemoryAccessData data) : IClientGrantStore
{
    public Task<bool> HoldsAsync(string clientId, Space space, Permission permission, CancellationToken cancellationToken = default)
        => Task.FromResult(data.ClientGrants.TryGetValue((clientId, space), out var set) && Sets.Contains(set, permission));

    public Task<bool> HasAnyAsync(string clientId, Space space, CancellationToken cancellationToken = default)
        => Task.FromResult(!(space.Compartment is { } compartment && data.Suspended.ContainsKey(compartment))
            && data.ClientGrants.TryGetValue((clientId, space), out var set) && Sets.Any(set));

    public Task<IReadOnlyList<Permission>> ListAsync(string clientId, Space space, CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<Permission>>(data.ClientGrants.TryGetValue((clientId, space), out var set) ? Sets.Snapshot(set) : []);

    public Task ReplaceAsync(string clientId, Space space, IReadOnlyCollection<Permission> permissions, CancellationToken cancellationToken = default)
    {
        if (permissions.Count == 0)
            data.ClientGrants.TryRemove((clientId, space), out _);
        else
            data.ClientGrants[(clientId, space)] = InMemoryAccessData.Set(permissions);
        return Task.CompletedTask;
    }

    public Task RemoveCompartmentAsync(Compartment compartment, CancellationToken cancellationToken = default)
    {
        foreach (var key in data.ClientGrants.Keys.Where(k => k.Space.Compartment == compartment).ToList())
            data.ClientGrants.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    public Task RemoveSubjectAsync(string clientId, CancellationToken cancellationToken = default)
    {
        foreach (var key in data.ClientGrants.Keys.Where(k => string.Equals(k.Client, clientId, StringComparison.Ordinal)).ToList())
            data.ClientGrants.TryRemove(key, out _);
        return Task.CompletedTask;
    }
}

/// <summary>Reads of a set of permissions under its lock, the set being replaced whole by a projection.</summary>
internal static class Sets
{
    public static bool Contains(HashSet<Permission> set, Permission permission)
    {
        lock (set)
            return set.Contains(permission);
    }

    public static bool Any(HashSet<Permission> set)
    {
        lock (set)
            return set.Count > 0;
    }

    public static List<Permission> Snapshot(HashSet<Permission> set)
    {
        lock (set)
            return set.OrderBy(permission => permission.Application, StringComparer.Ordinal).ThenBy(permission => permission.Operation, StringComparer.Ordinal).ToList();
    }
}

/// <summary>Reads of the grants of a person under their lock, the map being replaced whole by a projection.</summary>
internal static class Grants
{
    public static AccessGrant? Find(Dictionary<Permission, bool> map, Permission permission)
    {
        lock (map)
            return map.TryGetValue(permission, out var requires) ? new AccessGrant(permission, requires) : null;
    }

    public static bool Any(Dictionary<Permission, bool> map)
    {
        lock (map)
            return map.Count > 0;
    }

    public static List<AccessGrant> Snapshot(Dictionary<Permission, bool> map)
    {
        lock (map)
            return map.OrderBy(pair => pair.Key.Application, StringComparer.Ordinal).ThenBy(pair => pair.Key.Operation, StringComparer.Ordinal).Select(pair => new AccessGrant(pair.Key, pair.Value)).ToList();
    }
}
