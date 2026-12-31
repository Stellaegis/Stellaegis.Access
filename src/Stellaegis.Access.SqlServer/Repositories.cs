using System.Data;
using System.Text.Json;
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
            "select case when exists (select 1 from authz.memberships where subject = @subject and compartment = @compartment) and not exists (select 1 from authz.suspended_compartments where compartment = @compartment) then cast(1 as bit) else cast(0 as bit) end",
            connection, transaction());
        command.Parameters.Add("@subject", SqlDbType.NVarChar, Sizes.Text).Value = subject;
        command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = compartment;
        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    public async Task<IReadOnlyList<string>> ListAsync(string subject, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            "select compartment from authz.memberships as m where subject = @subject and not exists (select 1 from authz.suspended_compartments as s where s.compartment = m.compartment) order by compartment",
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

    /// <summary>Writes the suspension of the compartment; nothing when it is there.</summary>
    public Task SuspendAsync(string compartment, CancellationToken cancellationToken)
        => ExecuteAsync("insert into authz.suspended_compartments (compartment) select @compartment where not exists (select 1 from authz.suspended_compartments with (updlock, holdlock) where compartment = @compartment)", compartment, cancellationToken);

    /// <summary>Removes the suspension of the compartment; nothing when there is none.</summary>
    public Task ResumeAsync(string compartment, CancellationToken cancellationToken)
        => ExecuteAsync("delete from authz.suspended_compartments where compartment = @compartment", compartment, cancellationToken);

    public async Task<bool> IsSuspendedAsync(string compartment, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand("select case when exists (select 1 from authz.suspended_compartments where compartment = @compartment) then cast(1 as bit) else cast(0 as bit) end", connection, transaction());
        command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = compartment;
        return (bool)(await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false))!;
    }

    private async Task ExecuteAsync(string sql, string compartment, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(sql, connection, transaction());
        command.Parameters.Add("@compartment", SqlDbType.NVarChar, Sizes.Text).Value = compartment;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Replaces the memberships of several persons: what changed only is written, so that a snapshot already there writes nothing.</summary>
    public async Task ReplaceAsync(IReadOnlyCollection<MembershipSnapshot> snapshots, CancellationToken cancellationToken)
    {
        // A value longer than its column fails the insertion into the temporary table, as it would into the table.
        await using var command = new SqlCommand(
            """
            create table #persons (subject nvarchar(128) collate Latin1_General_100_BIN2 not null primary key);
            create table #rows (subject nvarchar(128) collate Latin1_General_100_BIN2 not null, compartment nvarchar(63) collate Latin1_General_100_BIN2 not null, primary key (subject, compartment));
            insert into #persons (subject) select value from openjson(@persons);
            insert into #rows (subject, compartment) select distinct s, c from openjson(@rows) with (s nvarchar(4000) '$[0]', c nvarchar(4000) '$[1]');
            delete m from authz.memberships as m join #persons as p on p.subject = m.subject
            where not exists (select 1 from #rows as r where r.subject = m.subject and r.compartment = m.compartment);
            insert into authz.memberships (subject, compartment)
            select r.subject, r.compartment from #rows as r
            where not exists (select 1 from authz.memberships as m where m.subject = r.subject and m.compartment = r.compartment);
            """,
            connection, transaction());
        command.Parameters.Add("@persons", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(snapshots.Select(snapshot => snapshot.Subject));
        command.Parameters.Add("@rows", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(
            snapshots.SelectMany(snapshot => snapshot.Compartments.Select(compartment => new[] { snapshot.Subject, compartment.Value })));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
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

    /// <summary>Replaces the rights of several persons: what changed only is written, so that a snapshot already there writes nothing.</summary>
    public async Task ReplaceAsync(IReadOnlyCollection<UserGrantSnapshot> snapshots, CancellationToken cancellationToken)
    {
        await using var command = new SqlCommand(
            """
            create table #persons (subject nvarchar(128) collate Latin1_General_100_BIN2 not null, compartment nvarchar(63) collate Latin1_General_100_BIN2 not null, grants int not null, primary key (subject, compartment));
            create table #grants (grants int not null, application nvarchar(63) collate Latin1_General_100_BIN2 not null, operation nvarchar(127) collate Latin1_General_100_BIN2 not null, requires bit not null, primary key (grants, application, operation));
            insert into #persons (subject, compartment, grants) select s, c, g from openjson(@persons) with (s nvarchar(4000) '$[0]', c nvarchar(4000) '$[1]', g int '$[2]');
            insert into #grants (grants, application, operation, requires) select g, a, o, r from openjson(@grants) with (g int '$[0]', a nvarchar(4000) '$[1]', o nvarchar(4000) '$[2]', r bit '$[3]');
            delete u from authz.user_grants as u join #persons as p on p.subject = u.subject and p.compartment = u.compartment
            where not exists (select 1 from #grants as g where g.grants = p.grants and g.application = u.application and g.operation = u.operation);
            update u set requires_second_factor = g.requires
            from authz.user_grants as u join #persons as p on p.subject = u.subject and p.compartment = u.compartment
            join #grants as g on g.grants = p.grants and g.application = u.application and g.operation = u.operation
            where u.requires_second_factor <> g.requires;
            insert into authz.user_grants (subject, compartment, application, operation, requires_second_factor)
            select p.subject, p.compartment, g.application, g.operation, g.requires
            from #persons as p join #grants as g on g.grants = p.grants
            where not exists (select 1 from authz.user_grants as u where u.subject = p.subject and u.compartment = p.compartment and u.application = g.application and u.operation = g.operation);
            """,
            connection, transaction());
        var (persons, grants) = GrantSets.Of(snapshots);
        command.Parameters.Add("@persons", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(persons.Select(person => new object[] { person.Subject, person.Compartment, person.Set }));
        command.Parameters.Add("@grants", SqlDbType.NVarChar, -1).Value = JsonSerializer.Serialize(
            grants.Select(grant => new object[] { grant.Set, grant.Grant.Permission.Application, grant.Grant.Permission.Operation, grant.Grant.RequiresSecondFactor }));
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
            "select case when exists (select 1 from authz.client_grants where subject = @subject and space = @space) and not exists (select 1 from authz.suspended_compartments where compartment = @space) then cast(1 as bit) else cast(0 as bit) end",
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
