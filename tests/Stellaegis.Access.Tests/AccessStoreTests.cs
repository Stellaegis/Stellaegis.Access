using System.Data.Common;
using Microsoft.Extensions.DependencyInjection;
using Stellaegis.Primitives;
using Stellaegis.Primitives.Data;
using static Stellaegis.Access.Tests.Fixtures;

namespace Stellaegis.Access.Tests;

/// <summary>A database of an engine for the store tests, installed by the installation of the module.</summary>
public interface IAccessDatabaseFixture : IAsyncLifetime
{
    /// <summary>What the update of a schema of 6.x that held memberships and rights left in it.</summary>
    DatabaseUpdate? Updated { get; }

    /// <summary>The connection string a host is configured with.</summary>
    string AppConnectionString { get; }

    /// <summary>Why the database cannot be used, or <see langword="null"/> when it can.</summary>
    string? Unavailable { get; }

    /// <summary>Skips the calling test when the database cannot be used.</summary>
    void SkipWhenUnavailable();

    /// <summary>Registers the stores of the engine, connecting under the application's role.</summary>
    void AddStores(IServiceCollection services);

    /// <summary>Opens a connection to the test database, under the application's role or the installer's.</summary>
    Task<DbConnection> OpenAsync(bool asApplication, CancellationToken cancellationToken);

    /// <summary>Empties the tables, under the application's role, so that each test starts from nothing.</summary>
    Task ClearAsync(CancellationToken cancellationToken);
}

/// <summary>What the schema refuses, whatever the engine says it with.</summary>
public enum Refusal
{
    /// <summary>A value its check refuses.</summary>
    Check,

    /// <summary>A key already taken.</summary>
    Duplicate,

    /// <summary>A right the role does not hold.</summary>
    PermissionDenied,
}

/// <summary>
/// The decision and the projection against a real engine, under the application's role: the steps replayed on the
/// tables, the snapshots, the removals, and what the schema itself guarantees. Every engine runs the same
/// scenarios; a derived class says how its engine refuses, and checks its own grammars.
/// </summary>
public abstract class AccessStoreTests(IAccessDatabaseFixture database) : IAsyncLifetime
{
    /// <summary>Asserts that <paramref name="write"/> fails as the engine says <paramref name="refusal"/>.</summary>
    protected abstract Task AssertRefusedAsync(Func<Task> write, Refusal refusal);

    /// <summary>The declaration of the database of the engine.</summary>
    protected abstract ModuleDatabase Declaration { get; }

    protected static CancellationToken Ct => TestContext.Current.CancellationToken;

    private ServiceProvider? _provider;
    private IServiceScope? _scope;

    private IServiceProvider Services
    {
        get
        {
            database.SkipWhenUnavailable();
            if (_scope is null)
            {
                var services = new ServiceCollection();
                services.AddLogging();
                services.AddSingleton<IEventPublisher>(Events);
                database.AddStores(services);
                _provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
                _scope = _provider.CreateScope();
            }
            return _scope.ServiceProvider;
        }
    }

    private CapturingEventPublisher Events { get; } = new();

    private IAccessDecision Decision => Services.GetRequiredService<IAccessDecision>();

    private IAccessProjection Projection => Services.GetRequiredService<IAccessProjection>();

    public async ValueTask InitializeAsync()
    {
        if (database.Unavailable is null)
            await database.ClearAsync(Ct);
    }

    public ValueTask DisposeAsync()
    {
        _scope?.Dispose();
        _provider?.Dispose();
        GC.SuppressFinalize(this);
        return ValueTask.CompletedTask;
    }

    private static void AssertRefused(Result result, string code)
    {
        Assert.True(result.IsFailure);
        Assert.Equal(code, result.Error!.Code);
    }

    [Fact]
    public async Task Several_persons_are_projected_at_once_and_each_snapshot_replaces()
    {
        var memberships = Services.GetRequiredService<IMembershipStore>();
        var grants = Services.GetRequiredService<IUserGrantStore>();
        var persons = Enumerable.Range(0, 450).Select(number => $"person{number:D4}").ToList();
        await Projection.ReplaceMembershipsAsync(Jane, [Acme], Ct);
        await Projection.ReplaceUserGrantsAsync(Jane, Acme, [new(ItemsRead.Here())], Ct);
        Events.Events.Clear();

        await Projection.ReplaceMembershipsAsync([.. persons.Select(person => new MembershipSnapshot(person, [Acme, Globex]))], Ct);
        await Projection.ReplaceUserGrantsAsync(
            [.. persons.Select((person, index) => new UserGrantSnapshot(person, Acme, index % 2 == 0 ? [new(ItemsRead.Here())] : [new(ItemsRead.Here()), new(ItemsWrite.Here())])), new UserGrantSnapshot(persons[0], Globex, [new(ItemsWrite.Here())])], Ct);

        Assert.Equal([Acme, Globex], await memberships.ListAsync(persons[449], Ct));
        Assert.Equal([new AccessGrant(ItemsRead.Here())], await grants.ListAsync(persons[0], Acme, Ct));
        Assert.Equal([new AccessGrant(ItemsWrite.Here())], await grants.ListAsync(persons[0], Globex, Ct));
        Assert.Equal([new AccessGrant(ItemsRead.Here()), new AccessGrant(ItemsWrite.Here())], await grants.ListAsync(persons[449], Acme, Ct));

        // Every person is told, a bounded number to an event.
        var told = Events.Events.ToArray().Select(Assert.IsType<PersonsChangedEvent>).ToList();
        Assert.All(told, changed => Assert.InRange(changed.Subjects.Count, 1, PersonsChangedEvent.MaxSubjects));
        Assert.Equal(6, told.Count);
        Assert.Equal(persons, told.Take(3).SelectMany(changed => changed.Subjects));
        Assert.Equal(persons, told.Skip(3).SelectMany(changed => changed.Subjects));

        // What a snapshot no longer says is gone, a requirement follows, an empty one empties; the others keep theirs.
        await Projection.ReplaceMembershipsAsync([new MembershipSnapshot(persons[0], []), new MembershipSnapshot(persons[1], [Globex])], Ct);
        await Projection.ReplaceUserGrantsAsync(
            [new UserGrantSnapshot(persons[0], Acme, []), new UserGrantSnapshot(persons[1], Acme, [new(ItemsRead.Here()), new(ItemsRead.Here(), RequiresSecondFactor: true)])], Ct);
        Assert.Empty(await memberships.ListAsync(persons[0], Ct));
        Assert.Equal([Globex], await memberships.ListAsync(persons[1], Ct));
        Assert.Equal([Acme, Globex], await memberships.ListAsync(persons[2], Ct));
        Assert.Empty(await grants.ListAsync(persons[0], Acme, Ct));
        Assert.Equal([new AccessGrant(ItemsWrite.Here())], await grants.ListAsync(persons[0], Globex, Ct));
        Assert.Equal([new AccessGrant(ItemsRead.Here(), RequiresSecondFactor: true)], await grants.ListAsync(persons[1], Acme, Ct));
        Assert.Equal([Acme], await memberships.ListAsync(Jane, Ct));
        Assert.True((await Decision.DecideAsync(JaneActor, Acme, ItemsRead.Here(), secondFactor: false, Ct)).IsSuccess);
    }

    [Fact]
    public async Task A_suspended_compartment_admits_no_one_and_keeps_what_is_projected_in_it()
    {
        var memberships = Services.GetRequiredService<IMembershipStore>();
        var clients = Services.GetRequiredService<IClientGrantStore>();
        var rights = Services.GetRequiredService<IAccessRights>();
        async Task<bool> Decides(AccessSubject subject, Compartment compartment, AccessSubject? via = null)
            => (await Decision.DecideAsync(subject, via, compartment, ItemsRead.Here(), secondFactor: false, Ct)).IsSuccess;
        async Task<int> Reads(AccessSubject subject) => (await rights.ReadAsync(subject, null, Acme, Warehouse, secondFactor: false, Ct)).Allowed.Count;
        var (jane, john, desktop) = (AccessSubject.Person(Jane), AccessSubject.Person("john"), AccessSubject.Client(Desktop));
        await Projection.ReplaceMembershipsAsync([new(Jane, [Acme, Globex]), new("john", [Acme])], Ct);
        await Projection.ReplaceUserGrantsAsync([new(Jane, Acme, [new(ItemsRead.Here())]), new(Jane, Globex, [new(ItemsRead.Here())]), new("john", Acme, [new(ItemsRead.Here())])], Ct);
        await Projection.ReplaceClientGrantsAsync(Desktop, Acme, [ItemsRead.Here()], Ct);
        await Projection.ReplaceClientGrantsAsync(Desktop, Space.Shared, [ItemsRead.Here()], Ct);
        Events.Events.Clear();

        // Twice, as once: no one there any more, person, client or both; elsewhere nothing changes.
        await Projection.SuspendCompartmentAsync(Acme, Ct);
        await Projection.SuspendCompartmentAsync(Acme, Ct);
        Assert.True(await Projection.IsCompartmentSuspendedAsync(Acme, Ct));
        Assert.False(await Projection.IsCompartmentSuspendedAsync(Globex, Ct));
        AssertRefused(await Decision.DecideAsync(JaneActor, Acme, ItemsRead.Here(), secondFactor: false, Ct), AccessErrors.NotMemberCode);
        Assert.False(await Decides(desktop, Acme));
        Assert.False(await Decides(jane, Acme, desktop));
        Assert.Equal((0, 0), (await Reads(jane), await Reads(desktop)));
        Assert.True(await Decides(jane, Globex));
        Assert.True((await Decision.DecideAsync(desktop, null, Space.Shared, ItemsRead.Here(), secondFactor: false, Ct)).IsSuccess);
        Assert.Equal([Globex], await memberships.ListAsync(Jane, Ct));
        Assert.All(Events.Events, e => Assert.Equal(Acme, Assert.IsType<CompartmentRemovedEvent>(e).Compartment));

        // What is projected meanwhile opens nothing, and counts once the compartment resumes.
        await Projection.ReplaceMembershipsAsync("john", [], Ct);
        await Projection.ReplaceMembershipsAsync("mary", [Acme], Ct);
        await Projection.ReplaceUserGrantsAsync("mary", Acme, [new(ItemsRead.Here())], Ct);
        Assert.False(await Decides(AccessSubject.Person("mary"), Acme));

        await Projection.ResumeCompartmentAsync(Acme, Ct);
        await Projection.ResumeCompartmentAsync(Acme, Ct);
        Assert.False(await Projection.IsCompartmentSuspendedAsync(Acme, Ct));
        Assert.True(await Decides(jane, Acme));
        Assert.True(await Decides(desktop, Acme));
        Assert.True(await Decides(jane, Acme, desktop));
        Assert.True(await Decides(AccessSubject.Person("mary"), Acme));
        Assert.False(await Decides(john, Acme));
        Assert.Equal((1, 1), (await Reads(jane), await Reads(desktop)));
        Assert.Equal([Acme, Globex], await memberships.ListAsync(Jane, Ct));

        // Terminated while suspended: nothing left, the suspension neither.
        await Projection.SuspendCompartmentAsync(Acme, Ct);
        await Projection.RemoveCompartmentAsync(Acme, Ct);
        Assert.False(await Projection.IsCompartmentSuspendedAsync(Acme, Ct));
        Assert.False(await Decides(jane, Acme));
        Assert.False(await clients.HasAnyAsync(Desktop, Acme, Ct));
    }

    [Fact]
    public async Task Several_snapshots_are_written_all_or_none()
    {
        var tooLong = new string('x', 200);
        await Projection.ReplaceMembershipsAsync("person0001", [Acme], Ct);
        await Projection.ReplaceUserGrantsAsync("person0001", Acme, [new(ItemsRead.Here())], Ct);
        Events.Events.Clear();

        await Assert.ThrowsAnyAsync<DbException>(() => Projection.ReplaceMembershipsAsync([new MembershipSnapshot("person0001", [Globex]), new MembershipSnapshot(tooLong, [Acme])], Ct));
        await Assert.ThrowsAnyAsync<DbException>(() => Projection.ReplaceUserGrantsAsync([new UserGrantSnapshot("person0001", Acme, []), new UserGrantSnapshot(tooLong, Acme, [new(ItemsRead.Here())])], Ct));

        Assert.Equal([Acme], await Services.GetRequiredService<IMembershipStore>().ListAsync("person0001", Ct));
        Assert.Single(await Services.GetRequiredService<IUserGrantStore>().ListAsync("person0001", Acme, Ct));
        Assert.Empty(Events.Events);
    }

    [Fact]
    public async Task A_person_in_a_compartment_needs_a_membership_then_the_right()
    {
        AssertRefused(await Decision.DecideAsync(JaneActor, Acme, ItemsRead.Here(), secondFactor: false, Ct), AccessErrors.NotMemberCode);

        await Projection.ReplaceMembershipsAsync(Jane, [Acme], Ct);
        AssertRefused(await Decision.DecideAsync(JaneActor, Acme, ItemsRead.Here(), secondFactor: false, Ct), AccessErrors.DeniedCode);

        await Projection.ReplaceUserGrantsAsync(Jane, Acme, [new(ItemsRead.Here())], Ct);
        Assert.True((await Decision.DecideAsync(JaneActor, Acme, ItemsRead.Here(), secondFactor: false, Ct)).IsSuccess);
        AssertRefused(await Decision.DecideAsync(JaneActor, Acme, ItemsWrite.Here(), secondFactor: false, Ct), AccessErrors.DeniedCode);
        AssertRefused(await Decision.DecideAsync(JaneActor, Globex, ItemsRead.Here(), secondFactor: false, Ct), AccessErrors.NotMemberCode);

        Assert.Equal([Acme], await Services.GetRequiredService<IMembershipStore>().ListAsync(Jane, Ct));
        Assert.Equal(["items.read"], (await Services.GetRequiredService<IUserGrantStore>().ListAsync(Jane, Acme, Ct)).Select(grant => grant.Permission.Operation));
    }

    [Fact]
    public async Task A_person_in_the_shared_space_is_an_operator_by_any_admin_right()
    {
        AssertRefused(await Decision.DecideAsync(JaneActor, Space.Shared, UsersRead.Here(), secondFactor: false, Ct), AccessErrors.NotMemberCode);

        await Projection.ReplaceAdminGrantsAsync(Jane, [new(ItemsRead.Here())], Ct);
        AssertRefused(await Decision.DecideAsync(JaneActor, Space.Shared, UsersRead.Here(), secondFactor: false, Ct), AccessErrors.DeniedCode);

        await Projection.ReplaceAdminGrantsAsync(Jane, [new(ItemsRead.Here()), new(UsersRead.Here())], Ct);
        Assert.True((await Decision.DecideAsync(JaneActor, Space.Shared, UsersRead.Here(), secondFactor: false, Ct)).IsSuccess);
        AssertRefused(await Decision.DecideAsync(JaneActor, Acme, UsersRead.Here(), secondFactor: false, Ct), AccessErrors.NotMemberCode);
        Assert.Equal(["items.read", "users.read"], (await Services.GetRequiredService<IAdminGrantStore>().ListAsync(Jane, Ct)).Select(grant => grant.Permission.Operation));
    }

    [Fact]
    public async Task A_client_is_admitted_in_a_space_by_any_right_there_and_nowhere_else()
    {
        var desktop = Actor.Parse(Desktop);
        var inventory = Actor.Parse(Inventory);

        AssertRefused(await Decision.DecideAsync(desktop, Acme, ItemsRead.Here(), secondFactor: false, Ct), AccessErrors.NotMemberCode);

        await Projection.ReplaceClientGrantsAsync(Desktop, Acme, [ItemsRead.Here()], Ct);
        await Projection.ReplaceClientGrantsAsync(Inventory, Space.Shared, [UsersRead.Here()], Ct);
        Assert.True((await Decision.DecideAsync(desktop, Acme, ItemsRead.Here(), secondFactor: false, Ct)).IsSuccess);
        AssertRefused(await Decision.DecideAsync(desktop, Acme, ItemsWrite.Here(), secondFactor: false, Ct), AccessErrors.DeniedCode);
        AssertRefused(await Decision.DecideAsync(desktop, Globex, ItemsRead.Here(), secondFactor: false, Ct), AccessErrors.NotMemberCode);
        AssertRefused(await Decision.DecideAsync(desktop, Space.Shared, ItemsRead.Here(), secondFactor: false, Ct), AccessErrors.NotMemberCode);
        Assert.True((await Decision.DecideAsync(inventory, Space.Shared, UsersRead.Here(), secondFactor: false, Ct)).IsSuccess);
        AssertRefused(await Decision.DecideAsync(inventory, Acme, UsersRead.Here(), secondFactor: false, Ct), AccessErrors.NotMemberCode);
        Assert.Equal([UsersRead.Here()], await Services.GetRequiredService<IClientGrantStore>().ListAsync(Inventory, Space.Shared, Ct));
    }

    [Fact]
    public async Task A_client_acting_for_a_person_needs_the_right_too()
    {
        await Projection.ReplaceMembershipsAsync(Jane, [Acme], Ct);
        await Projection.ReplaceUserGrantsAsync(Jane, Acme, [new(ItemsRead.Here()), new(ItemsWrite.Here())], Ct);
        var viaDesktop = JaneActor.Through(Actor.Parse(Desktop));

        AssertRefused(await Decision.DecideAsync(viaDesktop, Acme, ItemsRead.Here(), secondFactor: false, Ct), AccessErrors.ViaDeniedCode);

        await Projection.ReplaceClientGrantsAsync(Desktop, Acme, [ItemsRead.Here()], Ct);
        Assert.True((await Decision.DecideAsync(viaDesktop, Acme, ItemsRead.Here(), secondFactor: false, Ct)).IsSuccess);
        AssertRefused(await Decision.DecideAsync(viaDesktop, Acme, ItemsWrite.Here(), secondFactor: false, Ct), AccessErrors.ViaDeniedCode);
        Assert.True((await Decision.DecideAsync(JaneActor, Acme, ItemsWrite.Here(), secondFactor: false, Ct)).IsSuccess);
    }

    [Fact]
    public Task The_rights_read_at_once_say_what_the_decision_answers_one_by_one()
        => RightsAgreement.AssertAsync(Projection, Decision, Services.GetRequiredService<IAccessRights>(), Ct);

    [Fact]
    public async Task A_snapshot_replaces_rather_than_adds_and_an_empty_one_removes_everything()
    {
        await Projection.ReplaceMembershipsAsync(Jane, [Acme, Globex], Ct);
        await Projection.ReplaceUserGrantsAsync(Jane, Acme, [new(ItemsRead.Here()), new(ItemsWrite.Here())], Ct);
        await Projection.ReplaceUserGrantsAsync(Jane, Acme, [new(UsersRead.Here())], Ct);
        Assert.Equal(["users.read"], (await Services.GetRequiredService<IUserGrantStore>().ListAsync(Jane, Acme, Ct)).Select(grant => grant.Permission.Operation));
        Assert.Null(await Services.GetRequiredService<IUserGrantStore>().FindAsync(Jane, Acme, ItemsRead.Here(), Ct));

        await Projection.ReplaceUserGrantsAsync(Jane, Acme, [], Ct);
        await Projection.ReplaceMembershipsAsync(Jane, [], Ct);

        Assert.Empty((await Services.GetRequiredService<IUserGrantStore>().ListAsync(Jane, Acme, Ct)).Select(grant => grant.Permission.Operation));
        Assert.Empty(await Services.GetRequiredService<IMembershipStore>().ListAsync(Jane, Ct));
        Assert.Equal(0, await CountAsync("authz.memberships"));
        Assert.Equal(0, await CountAsync("authz.user_grants"));
    }

    [Fact]
    public async Task A_snapshot_naming_an_operation_twice_writes_it_once()
    {
        await Projection.ReplaceAdminGrantsAsync(Jane, [new(ItemsRead.Here()), new(ItemsRead.Here())], Ct);

        Assert.Equal(["items.read"], (await Services.GetRequiredService<IAdminGrantStore>().ListAsync(Jane, Ct)).Select(grant => grant.Permission.Operation));
    }

    [Fact]
    public async Task A_removed_compartment_takes_its_memberships_and_rights_with_it()
    {
        await Projection.ReplaceMembershipsAsync(Jane, [Acme, Globex], Ct);
        await Projection.ReplaceUserGrantsAsync(Jane, Acme, [new(ItemsRead.Here())], Ct);
        await Projection.ReplaceUserGrantsAsync(Jane, Globex, [new(ItemsRead.Here())], Ct);
        await Projection.ReplaceClientGrantsAsync(Desktop, Acme, [ItemsRead.Here()], Ct);
        await Projection.ReplaceClientGrantsAsync(Inventory, Space.Shared, [UsersRead.Here()], Ct);

        await Projection.RemoveCompartmentAsync(Acme, Ct);

        Assert.Equal([Globex], await Services.GetRequiredService<IMembershipStore>().ListAsync(Jane, Ct));
        Assert.Empty((await Services.GetRequiredService<IUserGrantStore>().ListAsync(Jane, Acme, Ct)).Select(grant => grant.Permission.Operation));
        Assert.Equal(["items.read"], (await Services.GetRequiredService<IUserGrantStore>().ListAsync(Jane, Globex, Ct)).Select(grant => grant.Permission.Operation));
        Assert.False(await Services.GetRequiredService<IClientGrantStore>().HasAnyAsync(Desktop, Acme, Ct));
        Assert.True(await Services.GetRequiredService<IClientGrantStore>().HasAnyAsync(Inventory, Space.Shared, Ct));
        Assert.True((await Decision.DecideAsync(JaneActor, Globex, ItemsRead.Here(), secondFactor: false, Ct)).IsSuccess);
        AssertRefused(await Decision.DecideAsync(JaneActor, Acme, ItemsRead.Here(), secondFactor: false, Ct), AccessErrors.NotMemberCode);
    }

    [Fact]
    public async Task A_removed_subject_loses_everything_in_every_space()
    {
        await Projection.ReplaceMembershipsAsync(Jane, [Acme], Ct);
        await Projection.ReplaceUserGrantsAsync(Jane, Acme, [new(ItemsRead.Here())], Ct);
        await Projection.ReplaceAdminGrantsAsync(Jane, [new(UsersRead.Here())], Ct);
        await Projection.ReplaceClientGrantsAsync(Desktop, Acme, [ItemsRead.Here()], Ct);
        await Projection.ReplaceClientGrantsAsync(Desktop, Space.Shared, [ItemsRead.Here()], Ct);

        await Projection.RemoveSubjectAsync(AccessSubject.Person(Jane), Ct);
        await Projection.RemoveSubjectAsync(AccessSubject.Client(Desktop), Ct);

        Assert.Equal(0, await CountAsync("authz.memberships"));
        Assert.Equal(0, await CountAsync("authz.user_grants"));
        Assert.Equal(0, await CountAsync("authz.admin_grants"));
        Assert.Equal(0, await CountAsync("authz.client_grants"));
        Assert.Equal(7, Events.Events.Count);
    }

    [Fact]
    public async Task A_replacement_is_one_transaction_so_that_nothing_half_projected_is_ever_read()
    {
        await Projection.ReplaceUserGrantsAsync(Jane, Acme, [new(ItemsRead.Here())], Ct);

        // A snapshot the schema refuses — here by a check the test adds, since a permission is well formed by construction —
        // leaves the previous rights in place: the delete rolled back.
        var store = Services.GetRequiredService<IUserGrantStore>();
        await ExecuteAsInstallerAsync("alter table authz.user_grants add constraint ck_user_grants_test check (operation <> 'items.write')");
        try
        {
            await AssertRefusedAsync(() => store.ReplaceAsync(Jane, Acme, [new(UsersRead.Here()), new(ItemsWrite.Here())], Ct), Refusal.Check);
        }
        finally
        {
            await ExecuteAsInstallerAsync("alter table authz.user_grants drop constraint ck_user_grants_test");
        }

        Assert.Equal([new AccessGrant(ItemsRead.Here())], await store.ListAsync(Jane, Acme, Ct));
    }

    [Fact]
    public async Task The_schema_accepts_the_shared_segment_and_refuses_a_duplicate_key()
    {
        database.SkipWhenUnavailable();
        await using var connection = await database.OpenAsync(asApplication: true, Ct);
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "insert into authz.client_grants (subject, space, application, operation) values ('inventory', '_shared', 'warehouse', 'fiscal_years.validate')";
            await command.ExecuteNonQueryAsync(Ct);
        }
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = "insert into authz.client_grants (subject, space, application, operation) values ('inventory', '_shared', 'warehouse', 'fiscal_years.validate')";
            await AssertRefusedAsync(() => command.ExecuteNonQueryAsync(Ct), Refusal.Duplicate);
        }

        Assert.True(await Services.GetRequiredService<IClientGrantStore>().HoldsAsync("inventory", Space.Shared, Permission.Parse("warehouse:fiscal_years.validate"), Ct));
    }

    [Fact]
    public async Task The_application_role_has_no_right_on_the_record_of_the_installation()
    {
        database.SkipWhenUnavailable();
        await using var connection = await database.OpenAsync(asApplication: true, Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = $"insert into {Declaration.MigrationsTable} (version, script_name, checksum, applied_by) values (9, 'x', 'x', 'x')";

        await AssertRefusedAsync(() => command.ExecuteNonQueryAsync(Ct), Refusal.PermissionDenied);
    }

    private async Task ExecuteAsInstallerAsync(string sql)
    {
        await using var connection = await database.OpenAsync(asApplication: false, Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync(Ct);
    }

    // A right of 6.x names no application, and nothing tells which: it goes, and the registry projects it again.
    [Fact]
    public void The_update_keeps_the_memberships_and_removes_the_rights()
    {
        database.SkipWhenUnavailable();
        Assert.Equal(new DatabaseUpdate(Memberships: 1, Rights: 0), database.Updated);
    }

    [Fact]
    public async Task The_same_operation_is_a_right_of_its_own_in_each_application()
    {
        var elsewhere = Permission.Of(Payroll, ItemsRead);
        await Projection.ReplaceMembershipsAsync(Jane, [Acme], Ct);
        await Projection.ReplaceUserGrantsAsync(Jane, Acme, [new(ItemsRead.Here()), new(elsewhere, true)], Ct);
        await Projection.ReplaceAdminGrantsAsync(Jane, [new(elsewhere)], Ct);
        await Projection.ReplaceClientGrantsAsync(Desktop, Acme, [elsewhere], Ct);

        Assert.Equal([new AccessGrant(elsewhere, true), new AccessGrant(ItemsRead.Here())], await Services.GetRequiredService<IUserGrantStore>().ListAsync(Jane, Acme, Ct));
        Assert.True((await Decision.DecideAsync(JaneActor, Acme, ItemsRead.Here(), secondFactor: false, Ct)).IsSuccess);
        AssertRefused(await Decision.DecideAsync(JaneActor, Acme, elsewhere, secondFactor: false, Ct), AccessErrors.SecondFactorRequiredCode);
        AssertRefused(await Decision.DecideAsync(JaneActor, Space.Shared, ItemsRead.Here(), secondFactor: false, Ct), AccessErrors.DeniedCode);
        AssertRefused(await Decision.DecideAsync(JaneActor.Through(Actor.Parse(Desktop)), Acme, ItemsRead.Here(), secondFactor: false, Ct), AccessErrors.ViaDeniedCode);
    }

    [Fact]
    public async Task The_longest_right_is_kept_and_found()
    {
        var longest = Permission.Parse($"{new string('a', 63)}:{new string('b', 63)}.{new string('c', 63)}");
        var subject = new string('d', 128);
        var compartment = Compartment.Parse(new string('e', 63));
        await Projection.ReplaceUserGrantsAsync(subject, compartment, [new(longest)], Ct);
        await Projection.ReplaceClientGrantsAsync(subject, compartment, [longest], Ct);

        Assert.Equal(new AccessGrant(longest), await Services.GetRequiredService<IUserGrantStore>().FindAsync(subject, compartment, longest, Ct));
        Assert.True(await Services.GetRequiredService<IClientGrantStore>().HoldsAsync(subject, compartment, longest, Ct));
    }

    private async Task<long> CountAsync(string table)
    {
        await using var connection = await database.OpenAsync(asApplication: true, Ct);
        await using var command = connection.CreateCommand();
        command.CommandText = $"select count(*) from {table}";
        return Convert.ToInt64(await command.ExecuteScalarAsync(Ct), System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact]
    public async Task The_requirement_of_a_second_factor_is_kept_beside_each_right_and_read_back_by_the_decision()
    {
        await Projection.ReplaceMembershipsAsync(Jane, [Acme], Ct);
        await Projection.ReplaceUserGrantsAsync(Jane, Acme, [AccessGrant.Of(Warehouse, PayrollPay), new(ItemsRead.Here()), new(ItemsRead.Here(), true)], Ct);
        await Projection.ReplaceAdminGrantsAsync(Jane, [new(UsersRead.Here(), true)], Ct);

        Assert.Equal([new AccessGrant(ItemsRead.Here(), true), new AccessGrant(PayrollPay.Here(), true)],
            await Services.GetRequiredService<IUserGrantStore>().ListAsync(Jane, Acme, Ct));
        Assert.Equal(new AccessGrant(UsersRead.Here(), true), await Services.GetRequiredService<IAdminGrantStore>().FindAsync(Jane, UsersRead.Here(), Ct));
        var decision = Services.GetRequiredService<IAccessDecision>();
        Assert.Equal(AccessErrors.SecondFactorRequiredCode, (await decision.DecideAsync(JaneActor, Acme, PayrollPay.Here(), secondFactor: false, Ct)).Error!.Code);
        Assert.True((await decision.DecideAsync(JaneActor, Acme, PayrollPay.Here(), secondFactor: true, Ct)).IsSuccess);
    }
}

/// <summary>What a schema holds once updated.</summary>
/// <param name="Memberships">The memberships.</param>
/// <param name="Rights">The rights of persons, of operators and of clients.</param>
public sealed record DatabaseUpdate(long Memberships, long Rights)
{
    /// <summary>Writes a membership and a right of each domain, as 6.x wrote them.</summary>
    public static async Task FillAsync(DbConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            insert into authz.memberships (subject, compartment) values ('jane', 'acme');
            insert into authz.user_grants (subject, compartment, operation, requires_second_factor) values ('jane', 'acme', 'items.read', @required);
            insert into authz.admin_grants (subject, operation, requires_second_factor) values ('jane', 'users.read', @required);
            insert into authz.client_grants (subject, space, operation) values ('inventory', '_shared', 'decisions.read');
            """;
        var required = command.CreateParameter();
        (required.ParameterName, required.Value) = ("@required", false);
        command.Parameters.Add(required);
        Assert.Equal(4, await command.ExecuteNonQueryAsync());
    }

    /// <summary>Counts what the update left.</summary>
    public static async Task<DatabaseUpdate> ReadAsync(DbConnection connection)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            select (select count(*) from authz.memberships),
                   (select count(*) from authz.user_grants) + (select count(*) from authz.admin_grants) + (select count(*) from authz.client_grants)
            """;
        await using var reader = await command.ExecuteReaderAsync();
        Assert.True(await reader.ReadAsync());
        return new(Convert.ToInt64(reader.GetValue(0), System.Globalization.CultureInfo.InvariantCulture), Convert.ToInt64(reader.GetValue(1), System.Globalization.CultureInfo.InvariantCulture));
    }
}
