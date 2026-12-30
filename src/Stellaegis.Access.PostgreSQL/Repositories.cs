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
            "select exists (select 1 from authz.memberships where subject = @subject and compartment = @compartment)",
            connection, transaction());
        command.Parameters.Add("subject", NpgsqlDbType.Text).Value = subject;
        command.Parameters.Add("compartment", NpgsqlDbType.Text).Value = compartment;
        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    public async Task<IReadOnlyList<string>> ListAsync(string subject, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(
            "select compartment from authz.memberships where subject = @subject order by compartment",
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
            "select exists (select 1 from authz.client_grants where subject = @subject and space = @space)",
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
