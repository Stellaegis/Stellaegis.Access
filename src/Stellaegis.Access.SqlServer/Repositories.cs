using System.Data;
using Microsoft.Data.SqlClient;
using Stellaegis.Primitives;

namespace Stellaegis.Access.SqlServer;

/// <summary>The sizes the parameters of the statements are declared with.</summary>
internal static class Sizes
{
    /// <summary>
    /// The size of every string parameter: the largest an <c>nvarchar(n)</c> takes, and every string column of
    /// <c>authz</c> is one. A size taken from the column would cut a longer value without an error, and a decision
    /// would then compare what is left of it; a size taken from each value gives SQL Server one plan per length.
    /// A parameter for an <c>nvarchar(max)</c> declares -1 instead: under this size, a longer text is cut.
    /// </summary>
    public const int Text = 4000;
}

/// <summary>The rows of <c>authz.memberships</c>, read and written on the connection of a unit of work.</summary>
internal sealed class MembershipRepository(SqlConnection connection, Func<SqlTransaction?> transaction)
{
    public async Task<bool> ExistsAsync(string subject, string compartment, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            "select case when exists (select 1 from authz.memberships where subject = @subject and compartment = @compartment) then cast(1 as bit) else cast(0 as bit) end",
            connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = compartment;
        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    public async Task<IReadOnlyList<string>> ListAsync(string subject, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            "select compartment from authz.memberships where subject = @subject order by compartment",
            connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var compartments = new List<string>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            compartments.Add(reader.GetString("compartment"));
        return compartments;
    }

    public async Task InsertAsync(string subject, string[] compartments, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            "insert into authz.memberships (subject, compartment) values (@subject, @compartment)",
            connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        var compartment = command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text);
        foreach (var value in compartments)
        {
            compartment.Value = value;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task DeleteBySubjectAsync(string subject, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("delete from authz.memberships where subject = @subject", connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteByCompartmentAsync(string compartment, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("delete from authz.memberships where compartment = @compartment", connection, transaction());
        command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = compartment;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>The rows of <c>authz.user_grants</c>: the rights of persons in a compartment.</summary>
internal sealed class UserGrantRepository(SqlConnection connection, Func<SqlTransaction?> transaction)
{
    public async Task<GrantRow?> FindAsync(string subject, string compartment, Permission permission, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            $"select {GrantRow.Columns} from authz.user_grants where subject = @subject and compartment = @compartment and application = @application and operation = @operation",
            connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = compartment;
        command.Parameters.Add("@application", SqlDbType.NVarChar, Sizes.Text).Value = permission.Application;
        command.Parameters.Add("@operation", SqlDbType.NVarChar, Sizes.Text).Value = permission.Operation;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? GrantRow.Read(reader) : null;
    }

    public async Task<IReadOnlyList<GrantRow>> ListAsync(string subject, string compartment, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            $"select {GrantRow.Columns} from authz.user_grants where subject = @subject and compartment = @compartment order by application, operation",
            connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = compartment;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var grants = new List<GrantRow>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            grants.Add(GrantRow.Read(reader));
        return grants;
    }

    public async Task InsertAsync(string subject, string compartment, IReadOnlyList<AccessGrant> grants, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            "insert into authz.user_grants (subject, compartment, application, operation, requires_second_factor) values (@subject, @compartment, @application, @operation, @requires)",
            connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = compartment;
        var application = command.Parameters.Add("@application", SqlDbType.NVarChar, Sizes.Text);
        var operation = command.Parameters.Add("@operation", SqlDbType.NVarChar, Sizes.Text);
        var requires = command.Parameters.Add("@requires", SqlDbType.Bit);
        foreach (var grant in grants)
        {
            application.Value = grant.Permission.Application;
            operation.Value = grant.Permission.Operation;
            requires.Value = grant.RequiresSecondFactor;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task DeleteAsync(string subject, string compartment, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("delete from authz.user_grants where subject = @subject and compartment = @compartment", connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = compartment;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteBySubjectAsync(string subject, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("delete from authz.user_grants where subject = @subject", connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteByCompartmentAsync(string compartment, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("delete from authz.user_grants where compartment = @compartment", connection, transaction());
        command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = compartment;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>The rows of <c>authz.admin_grants</c>: the rights of the operators of the platform, in the shared space.</summary>
internal sealed class AdminGrantRepository(SqlConnection connection, Func<SqlTransaction?> transaction)
{
    public async Task<GrantRow?> FindAsync(string subject, Permission permission, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            $"select {GrantRow.Columns} from authz.admin_grants where subject = @subject and application = @application and operation = @operation",
            connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        command.Parameters.Add("@application", SqlDbType.NVarChar, Sizes.Text).Value = permission.Application;
        command.Parameters.Add("@operation", SqlDbType.NVarChar, Sizes.Text).Value = permission.Operation;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? GrantRow.Read(reader) : null;
    }

    public async Task<bool> HasAnyAsync(string subject, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            "select case when exists (select 1 from authz.admin_grants where subject = @subject) then cast(1 as bit) else cast(0 as bit) end",
            connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    public async Task<IReadOnlyList<GrantRow>> ListAsync(string subject, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            $"select {GrantRow.Columns} from authz.admin_grants where subject = @subject order by application, operation",
            connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var grants = new List<GrantRow>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            grants.Add(GrantRow.Read(reader));
        return grants;
    }

    public async Task InsertAsync(string subject, IReadOnlyList<AccessGrant> grants, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            "insert into authz.admin_grants (subject, application, operation, requires_second_factor) values (@subject, @application, @operation, @requires)",
            connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        var application = command.Parameters.Add("@application", SqlDbType.NVarChar, Sizes.Text);
        var operation = command.Parameters.Add("@operation", SqlDbType.NVarChar, Sizes.Text);
        var requires = command.Parameters.Add("@requires", SqlDbType.Bit);
        foreach (var grant in grants)
        {
            application.Value = grant.Permission.Application;
            operation.Value = grant.Permission.Operation;
            requires.Value = grant.RequiresSecondFactor;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task DeleteBySubjectAsync(string subject, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("delete from authz.admin_grants where subject = @subject", connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>The rows of <c>authz.client_grants</c>: the rights of clients, in a compartment or in the shared space.</summary>
internal sealed class ClientGrantRepository(SqlConnection connection, Func<SqlTransaction?> transaction)
{
    public async Task<bool> HoldsAsync(string subject, string space, Permission permission, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            "select case when exists (select 1 from authz.client_grants where subject = @subject and space = @space and application = @application and operation = @operation) then cast(1 as bit) else cast(0 as bit) end",
            connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        command.Parameters.Add("@space", SqlDbType.NVarChar, Sizes.Text).Value = space;
        command.Parameters.Add("@application", SqlDbType.NVarChar, Sizes.Text).Value = permission.Application;
        command.Parameters.Add("@operation", SqlDbType.NVarChar, Sizes.Text).Value = permission.Operation;
        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    public async Task<bool> HasAnyAsync(string subject, string space, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            "select case when exists (select 1 from authz.client_grants where subject = @subject and space = @space) then cast(1 as bit) else cast(0 as bit) end",
            connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        command.Parameters.Add("@space", SqlDbType.NVarChar, Sizes.Text).Value = space;
        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    public async Task<IReadOnlyList<Permission>> ListAsync(string subject, string space, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            "select application, operation from authz.client_grants where subject = @subject and space = @space order by application, operation",
            connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        command.Parameters.Add("@space", SqlDbType.NVarChar, Sizes.Text).Value = space;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        var permissions = new List<Permission>();
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            permissions.Add(PermissionColumns.Read(reader.GetString("application"), reader.GetString("operation")));
        return permissions;
    }

    public async Task InsertAsync(string subject, string space, IReadOnlyList<Permission> permissions, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            "insert into authz.client_grants (subject, space, application, operation) values (@subject, @space, @application, @operation)",
            connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        command.Parameters.Add("@space", SqlDbType.NVarChar, Sizes.Text).Value = space;
        var application = command.Parameters.Add("@application", SqlDbType.NVarChar, Sizes.Text);
        var operation = command.Parameters.Add("@operation", SqlDbType.NVarChar, Sizes.Text);
        foreach (var permission in permissions)
        {
            application.Value = permission.Application;
            operation.Value = permission.Operation;
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task DeleteAsync(string subject, string space, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("delete from authz.client_grants where subject = @subject and space = @space", connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        command.Parameters.Add("@space", SqlDbType.NVarChar, Sizes.Text).Value = space;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteBySubjectAsync(string subject, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("delete from authz.client_grants where subject = @subject", connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteBySpaceAsync(string space, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("delete from authz.client_grants where space = @space", connection, transaction());
        command.Parameters.Add("@space", SqlDbType.NVarChar, Sizes.Text).Value = space;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>A row of <c>authz.user_grants</c> or <c>authz.admin_grants</c>, as the decision reads it.</summary>
internal sealed record GrantRow(string Application, string Operation, bool RequiresSecondFactor)
{
    /// <summary>The columns <see cref="Read"/> reads.</summary>
    public const string Columns = "application, operation, requires_second_factor";

    public static GrantRow Read(SqlDataReader row) => new(row.GetString("application"), row.GetString("operation"), row.GetBoolean("requires_second_factor"));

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
