using System.Data;
using Npgsql;
using NpgsqlTypes;
using Stellaegis.Primitives;

namespace Stellaegis.Access.PostgreSQL;

/// <summary>The rows of <c>authz.memberships</c>, read and written on the connection of a unit of work.</summary>
internal sealed class MembershipRepository(NpgsqlConnection connection, Func<NpgsqlTransaction?> transaction)
{
    public async Task<bool> ExistsAsync(string subject, string compartment, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "select exists (select 1 from authz.memberships where subject = @subject and compartment = @compartment) and not exists (select 1 from authz.suspended_compartments where compartment = @compartment)",
            connection, transaction());
        command.Parameters.Add("subject", NpgsqlDbType.Text).Value = subject;
        command.Parameters.Add("compartment", NpgsqlDbType.Text).Value = compartment;
        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    public async Task<IReadOnlyList<string>> ListAsync(string subject, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "select compartment from authz.memberships m where subject = @subject and not exists (select 1 from authz.suspended_compartments s where s.compartment = m.compartment) order by compartment",
            connection, transaction());
        command.Parameters.Add("subject", NpgsqlDbType.Text).Value = subject;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var compartments = new List<string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            compartments.Add(reader.GetString("compartment"));
        return compartments;
    }

    public async Task InsertAsync(string subject, string[] compartments, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            insert into authz.memberships (subject, compartment)
            select @subject, unnest(@compartments)
            """,
            connection, transaction());
        command.Parameters.Add("subject", NpgsqlDbType.Text).Value = subject;
        command.Parameters.Add("compartments", NpgsqlDbType.Array | NpgsqlDbType.Text).Value = compartments;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Writes the suspension of the compartment; nothing when it is there.</summary>
    public Task SuspendAsync(string compartment, CancellationToken cancellationToken)
        => ExecuteAsync("insert into authz.suspended_compartments (compartment) values (@compartment) on conflict do nothing", compartment, cancellationToken);

    /// <summary>Removes the suspension of the compartment; nothing when there is none.</summary>
    public Task ResumeAsync(string compartment, CancellationToken cancellationToken)
        => ExecuteAsync("delete from authz.suspended_compartments where compartment = @compartment", compartment, cancellationToken);

    public async Task<bool> IsSuspendedAsync(string compartment, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("select exists (select 1 from authz.suspended_compartments where compartment = @compartment)", connection, transaction());
        command.Parameters.Add("compartment", NpgsqlDbType.Text).Value = compartment;
        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    private async Task ExecuteAsync(string sql, string compartment, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection, transaction());
        command.Parameters.Add("compartment", NpgsqlDbType.Text).Value = compartment;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Replaces the memberships of several persons: what changed only is written, so that a snapshot already there writes nothing.</summary>
    public async Task ReplaceAsync(IReadOnlyCollection<MembershipSnapshot> snapshots, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            delete from authz.memberships m
            where m.subject = any(@persons)
              and not exists (select 1 from unnest(@subjects, @compartments) as s (subject, compartment) where s.subject = m.subject and s.compartment = m.compartment);
            insert into authz.memberships (subject, compartment)
            select distinct s.subject, s.compartment from unnest(@subjects, @compartments) as s (subject, compartment)
            on conflict do nothing
            """,
            connection, transaction());
        var rows = snapshots.SelectMany(snapshot => snapshot.Compartments.Select(compartment => (snapshot.Subject, Compartment: compartment.Value))).ToList();
        command.Parameters.Add("persons", NpgsqlDbType.Array | NpgsqlDbType.Text).Value = snapshots.Select(snapshot => snapshot.Subject).ToArray();
        command.Parameters.Add("subjects", NpgsqlDbType.Array | NpgsqlDbType.Text).Value = rows.Select(row => row.Subject).ToArray();
        command.Parameters.Add("compartments", NpgsqlDbType.Array | NpgsqlDbType.Text).Value = rows.Select(row => row.Compartment).ToArray();
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteBySubjectAsync(string subject, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("delete from authz.memberships where subject = @subject", connection, transaction());
        command.Parameters.Add("subject", NpgsqlDbType.Text).Value = subject;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteByCompartmentAsync(string compartment, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("delete from authz.memberships where compartment = @compartment", connection, transaction());
        command.Parameters.Add("compartment", NpgsqlDbType.Text).Value = compartment;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>The rows of <c>authz.user_grants</c>: the rights of persons in a compartment.</summary>
internal sealed class UserGrantRepository(NpgsqlConnection connection, Func<NpgsqlTransaction?> transaction)
{
    public async Task<GrantRow?> FindAsync(string subject, string compartment, Permission permission, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            $"select {GrantRow.Columns} from authz.user_grants where subject = @subject and compartment = @compartment and application = @application and operation = @operation",
            connection, transaction());
        command.Parameters.Add("subject", NpgsqlDbType.Text).Value = subject;
        command.Parameters.Add("compartment", NpgsqlDbType.Text).Value = compartment;
        command.Parameters.Add("application", NpgsqlDbType.Text).Value = permission.Application;
        command.Parameters.Add("operation", NpgsqlDbType.Text).Value = permission.Operation;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? GrantRow.Read(reader) : null;
    }

    public async Task<IReadOnlyList<GrantRow>> ListAsync(string subject, string compartment, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            $"select {GrantRow.Columns} from authz.user_grants where subject = @subject and compartment = @compartment order by application, operation",
            connection, transaction());
        command.Parameters.Add("subject", NpgsqlDbType.Text).Value = subject;
        command.Parameters.Add("compartment", NpgsqlDbType.Text).Value = compartment;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var grants = new List<GrantRow>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            grants.Add(GrantRow.Read(reader));
        return grants;
    }

    public async Task InsertAsync(string subject, string compartment, IReadOnlyList<AccessGrant> grants, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            insert into authz.user_grants (subject, compartment, application, operation, requires_second_factor)
            select @subject, @compartment, g.application, g.operation, g.requires
            from unnest(@applications, @operations, @requires) as g (application, operation, requires)
            """,
            connection, transaction());
        command.Parameters.Add("subject", NpgsqlDbType.Text).Value = subject;
        command.Parameters.Add("compartment", NpgsqlDbType.Text).Value = compartment;
        command.Parameters.Add("applications", NpgsqlDbType.Array | NpgsqlDbType.Text).Value = grants.Select(grant => grant.Permission.Application).ToArray();
        command.Parameters.Add("operations", NpgsqlDbType.Array | NpgsqlDbType.Text).Value = grants.Select(grant => grant.Permission.Operation).ToArray();
        command.Parameters.Add("requires", NpgsqlDbType.Array | NpgsqlDbType.Boolean).Value = grants.Select(grant => grant.RequiresSecondFactor).ToArray();
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteAsync(string subject, string compartment, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("delete from authz.user_grants where subject = @subject and compartment = @compartment", connection, transaction());
        command.Parameters.Add("subject", NpgsqlDbType.Text).Value = subject;
        command.Parameters.Add("compartment", NpgsqlDbType.Text).Value = compartment;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Replaces the rights of several persons: what changed only is written, so that a snapshot already there writes nothing.</summary>
    public async Task ReplaceAsync(IReadOnlyCollection<UserGrantSnapshot> snapshots, CancellationToken cancellationToken)
    {
        // What each person holds is read first, once, by the key: joined in one go, the planner reads the rights of a person
        // again for each of them. A right already there is not handed to the insertion, since the checks of the table run on
        // every row it receives and cost more than the writing.
        await using var command = new NpgsqlCommand(
            """
            with p as materialized (
              select * from unnest(@subjects, @compartments, @sets) as p (subject, compartment, set)),
            wanted as materialized (
              select p.subject, p.compartment, s.application, s.operation, s.requires
              from p join unnest(@grant_sets, @applications, @operations, @requires) as s (set, application, operation, requires) on s.set = p.set),
            held as materialized (
              select p.subject, p.compartment, h.application, h.operation, h.requires_second_factor
              from p cross join lateral (
                select g.application, g.operation, g.requires_second_factor from authz.user_grants g
                where g.subject = p.subject and g.compartment = p.compartment offset 0) h),
            removed as (
              delete from authz.user_grants g
              using (
                select h.* from held h where not exists (
                  select 1 from wanted w
                  where w.subject = h.subject and w.compartment = h.compartment and w.application = h.application and w.operation = h.operation)) gone
              where g.subject = gone.subject and g.compartment = gone.compartment and g.application = gone.application and g.operation = gone.operation),
            changed as (
              update authz.user_grants g set requires_second_factor = other.requires
              from (
                select w.* from wanted w join held h
                  on h.subject = w.subject and h.compartment = w.compartment and h.application = w.application and h.operation = w.operation
                where h.requires_second_factor <> w.requires) other
              where g.subject = other.subject and g.compartment = other.compartment and g.application = other.application and g.operation = other.operation)
            insert into authz.user_grants (subject, compartment, application, operation, requires_second_factor)
            select w.subject, w.compartment, w.application, w.operation, w.requires from wanted w
            where not exists (
              select 1 from held h
              where h.subject = w.subject and h.compartment = w.compartment and h.application = w.application and h.operation = w.operation)
            on conflict (subject, compartment, application, operation) do update set requires_second_factor = excluded.requires_second_factor
            """,
            connection, transaction());
        var (persons, grants) = GrantSets.Of(snapshots);
        command.Parameters.Add("subjects", NpgsqlDbType.Array | NpgsqlDbType.Text).Value = persons.Select(person => person.Subject).ToArray();
        command.Parameters.Add("compartments", NpgsqlDbType.Array | NpgsqlDbType.Text).Value = persons.Select(person => person.Compartment).ToArray();
        command.Parameters.Add("sets", NpgsqlDbType.Array | NpgsqlDbType.Integer).Value = persons.Select(person => person.Set).ToArray();
        command.Parameters.Add("grant_sets", NpgsqlDbType.Array | NpgsqlDbType.Integer).Value = grants.Select(grant => grant.Set).ToArray();
        command.Parameters.Add("applications", NpgsqlDbType.Array | NpgsqlDbType.Text).Value = grants.Select(grant => grant.Grant.Permission.Application).ToArray();
        command.Parameters.Add("operations", NpgsqlDbType.Array | NpgsqlDbType.Text).Value = grants.Select(grant => grant.Grant.Permission.Operation).ToArray();
        command.Parameters.Add("requires", NpgsqlDbType.Array | NpgsqlDbType.Boolean).Value = grants.Select(grant => grant.Grant.RequiresSecondFactor).ToArray();
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteBySubjectAsync(string subject, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("delete from authz.user_grants where subject = @subject", connection, transaction());
        command.Parameters.Add("subject", NpgsqlDbType.Text).Value = subject;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteByCompartmentAsync(string compartment, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("delete from authz.user_grants where compartment = @compartment", connection, transaction());
        command.Parameters.Add("compartment", NpgsqlDbType.Text).Value = compartment;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>The rows of <c>authz.admin_grants</c>: the rights of the operators of the platform, in the shared space.</summary>
internal sealed class AdminGrantRepository(NpgsqlConnection connection, Func<NpgsqlTransaction?> transaction)
{
    public async Task<GrantRow?> FindAsync(string subject, Permission permission, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            $"select {GrantRow.Columns} from authz.admin_grants where subject = @subject and application = @application and operation = @operation",
            connection, transaction());
        command.Parameters.Add("subject", NpgsqlDbType.Text).Value = subject;
        command.Parameters.Add("application", NpgsqlDbType.Text).Value = permission.Application;
        command.Parameters.Add("operation", NpgsqlDbType.Text).Value = permission.Operation;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? GrantRow.Read(reader) : null;
    }

    public async Task<bool> HasAnyAsync(string subject, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "select exists (select 1 from authz.admin_grants where subject = @subject)",
            connection, transaction());
        command.Parameters.Add("subject", NpgsqlDbType.Text).Value = subject;
        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    public async Task<IReadOnlyList<GrantRow>> ListAsync(string subject, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            $"select {GrantRow.Columns} from authz.admin_grants where subject = @subject order by application, operation",
            connection, transaction());
        command.Parameters.Add("subject", NpgsqlDbType.Text).Value = subject;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var grants = new List<GrantRow>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            grants.Add(GrantRow.Read(reader));
        return grants;
    }

    public async Task InsertAsync(string subject, IReadOnlyList<AccessGrant> grants, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            insert into authz.admin_grants (subject, application, operation, requires_second_factor)
            select @subject, g.application, g.operation, g.requires
            from unnest(@applications, @operations, @requires) as g (application, operation, requires)
            """,
            connection, transaction());
        command.Parameters.Add("subject", NpgsqlDbType.Text).Value = subject;
        command.Parameters.Add("applications", NpgsqlDbType.Array | NpgsqlDbType.Text).Value = grants.Select(grant => grant.Permission.Application).ToArray();
        command.Parameters.Add("operations", NpgsqlDbType.Array | NpgsqlDbType.Text).Value = grants.Select(grant => grant.Permission.Operation).ToArray();
        command.Parameters.Add("requires", NpgsqlDbType.Array | NpgsqlDbType.Boolean).Value = grants.Select(grant => grant.RequiresSecondFactor).ToArray();
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteBySubjectAsync(string subject, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("delete from authz.admin_grants where subject = @subject", connection, transaction());
        command.Parameters.Add("subject", NpgsqlDbType.Text).Value = subject;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>The rows of <c>authz.client_grants</c>: the rights of clients, in a compartment or in the shared space.</summary>
internal sealed class ClientGrantRepository(NpgsqlConnection connection, Func<NpgsqlTransaction?> transaction)
{
    public async Task<bool> HoldsAsync(string subject, string space, Permission permission, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "select exists (select 1 from authz.client_grants where subject = @subject and space = @space and application = @application and operation = @operation)",
            connection, transaction());
        command.Parameters.Add("subject", NpgsqlDbType.Text).Value = subject;
        command.Parameters.Add("space", NpgsqlDbType.Text).Value = space;
        command.Parameters.Add("application", NpgsqlDbType.Text).Value = permission.Application;
        command.Parameters.Add("operation", NpgsqlDbType.Text).Value = permission.Operation;
        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    public async Task<bool> HasAnyAsync(string subject, string space, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "select exists (select 1 from authz.client_grants where subject = @subject and space = @space) and not exists (select 1 from authz.suspended_compartments where compartment = @space)",
            connection, transaction());
        command.Parameters.Add("subject", NpgsqlDbType.Text).Value = subject;
        command.Parameters.Add("space", NpgsqlDbType.Text).Value = space;
        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    public async Task<IReadOnlyList<Permission>> ListAsync(string subject, string space, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "select application, operation from authz.client_grants where subject = @subject and space = @space order by application, operation",
            connection, transaction());
        command.Parameters.Add("subject", NpgsqlDbType.Text).Value = subject;
        command.Parameters.Add("space", NpgsqlDbType.Text).Value = space;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var permissions = new List<Permission>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            permissions.Add(PermissionColumns.Read(reader.GetString("application"), reader.GetString("operation")));
        return permissions;
    }

    public async Task InsertAsync(string subject, string space, IReadOnlyList<Permission> permissions, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            """
            insert into authz.client_grants (subject, space, application, operation)
            select @subject, @space, g.application, g.operation from unnest(@applications, @operations) as g (application, operation)
            """,
            connection, transaction());
        command.Parameters.Add("subject", NpgsqlDbType.Text).Value = subject;
        command.Parameters.Add("space", NpgsqlDbType.Text).Value = space;
        command.Parameters.Add("applications", NpgsqlDbType.Array | NpgsqlDbType.Text).Value = permissions.Select(permission => permission.Application).ToArray();
        command.Parameters.Add("operations", NpgsqlDbType.Array | NpgsqlDbType.Text).Value = permissions.Select(permission => permission.Operation).ToArray();
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteAsync(string subject, string space, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("delete from authz.client_grants where subject = @subject and space = @space", connection, transaction());
        command.Parameters.Add("subject", NpgsqlDbType.Text).Value = subject;
        command.Parameters.Add("space", NpgsqlDbType.Text).Value = space;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteBySubjectAsync(string subject, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("delete from authz.client_grants where subject = @subject", connection, transaction());
        command.Parameters.Add("subject", NpgsqlDbType.Text).Value = subject;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteBySpaceAsync(string space, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand("delete from authz.client_grants where space = @space", connection, transaction());
        command.Parameters.Add("space", NpgsqlDbType.Text).Value = space;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>A row of <c>authz.user_grants</c> or <c>authz.admin_grants</c>, as the decision reads it.</summary>
internal sealed record GrantRow(string Application, string Operation, bool RequiresSecondFactor)
{
    /// <summary>The columns <see cref="Read"/> reads.</summary>
    public const string Columns = "application, operation, requires_second_factor";

    public static GrantRow Read(NpgsqlDataReader row) => new(row.GetString("application"), row.GetString("operation"), row.GetBoolean("requires_second_factor"));

    public AccessGrant ToGrant() => new(PermissionColumns.Read(Application, Operation), RequiresSecondFactor);
}

/// <summary>Reads a permission from the two columns that keep it, each under its own rule.</summary>
internal static class PermissionColumns
{
    public static Permission Read(string application, string operation)
        => Permission.TryOf(application, operation, out var permission)
            ? permission
            : throw new InvalidOperationException($"authz holds a right on '{operation}' in '{application}', which names no permission: {Permission.Rule}.");
}

/// <summary>
/// Several snapshots of rights as one statement takes them: the persons, each with the number of their set of rights, and
/// the sets, each once. A role changed or a compartment resumed gives thousands of persons a handful of different sets.
/// </summary>
internal sealed record GrantSets(IReadOnlyList<(string Subject, string Compartment, int Set)> Persons, IReadOnlyList<(int Set, AccessGrant Grant)> Grants)
{
    public static GrantSets Of(IReadOnlyCollection<UserGrantSnapshot> snapshots)
    {
        var numbers = new Dictionary<string, int>(StringComparer.Ordinal);
        var persons = new List<(string, string, int)>(snapshots.Count);
        var grants = new List<(int, AccessGrant)>();
        foreach (var snapshot in snapshots)
        {
            var set = AccessGrant.Merge(snapshot.Grants);
            var key = string.Join('\n', set.Select(grant => $"{grant.Permission} {grant.RequiresSecondFactor}").Order(StringComparer.Ordinal));
            if (!numbers.TryGetValue(key, out var number))
            {
                numbers.Add(key, number = numbers.Count);
                grants.AddRange(set.Select(grant => (number, grant)));
            }
            persons.Add((snapshot.Subject, snapshot.Compartment.Value, number));
        }
        return new GrantSets(persons, grants);
    }
}
