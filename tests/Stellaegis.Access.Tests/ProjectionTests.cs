using Microsoft.Extensions.DependencyInjection;
using Stellaegis.Primitives;
using Stellaegis.Primitives.Hosting;
using static Stellaegis.Access.Tests.Fixtures;

namespace Stellaegis.Access.Tests;

/// <summary>Snapshots in, flat rows out: what a projection writes, removes and publishes.</summary>
public sealed class ProjectionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_empty_snapshot_removes_everything_of_the_subject_in_the_space()
    {
        using var host = new TestHost();
        await host.Projection.ReplaceMembershipsAsync(Jane, [Acme, Globex], Ct);
        await host.Projection.ReplaceUserGrantsAsync(Jane, Acme, [new(ItemsRead.Here()), new(ItemsWrite.Here())], Ct);
        Assert.Equal([Acme, Globex], await host.Services.GetRequiredService<IMembershipStore>().ListAsync(Jane, Ct));
        Assert.Equal(["items.read", "items.write"], (await host.Services.GetRequiredService<IUserGrantStore>().ListAsync(Jane, Acme, Ct)).Select(grant => grant.Permission.Operation));

        await host.Projection.ReplaceUserGrantsAsync(Jane, Acme, [], Ct);
        await host.Projection.ReplaceMembershipsAsync(Jane, [], Ct);

        Assert.Empty((await host.Services.GetRequiredService<IUserGrantStore>().ListAsync(Jane, Acme, Ct)).Select(grant => grant.Permission.Operation));
        Assert.Empty(await host.Services.GetRequiredService<IMembershipStore>().ListAsync(Jane, Ct));
        Assert.Empty(host.Data.UserGrants);
        Assert.Empty(host.Data.Memberships);
    }

    [Fact]
    public async Task A_snapshot_replaces_rather_than_adds()
    {
        using var host = new TestHost();
        await host.Projection.ReplaceAdminGrantsAsync(Jane, [new(ItemsRead.Here()), new(ItemsWrite.Here())], Ct);
        await host.Projection.ReplaceAdminGrantsAsync(Jane, [new(UsersRead.Here())], Ct);

        Assert.Equal(["users.read"], (await host.Services.GetRequiredService<IAdminGrantStore>().ListAsync(Jane, Ct)).Select(grant => grant.Permission.Operation));
        Assert.Null(await host.Services.GetRequiredService<IAdminGrantStore>().FindAsync(Jane, ItemsRead.Here(), Ct));
    }

    [Fact]
    public async Task A_removed_compartment_takes_its_memberships_and_rights_with_it()
    {
        using var host = new TestHost();
        await host.Projection.ReplaceMembershipsAsync(Jane, [Acme, Globex], Ct);
        await host.Projection.ReplaceUserGrantsAsync(Jane, Acme, [new(ItemsRead.Here())], Ct);
        await host.Projection.ReplaceUserGrantsAsync(Jane, Globex, [new(ItemsRead.Here())], Ct);
        await host.Projection.ReplaceClientGrantsAsync(Desktop, Acme, [ItemsRead.Here()], Ct);
        await host.Projection.ReplaceClientGrantsAsync(Inventory, Space.Shared, [UsersRead.Here()], Ct);

        await host.Projection.RemoveCompartmentAsync(Acme, Ct);

        Assert.Equal([Globex], await host.Services.GetRequiredService<IMembershipStore>().ListAsync(Jane, Ct));
        Assert.Empty((await host.Services.GetRequiredService<IUserGrantStore>().ListAsync(Jane, Acme, Ct)).Select(grant => grant.Permission.Operation));
        Assert.Equal(["items.read"], (await host.Services.GetRequiredService<IUserGrantStore>().ListAsync(Jane, Globex, Ct)).Select(grant => grant.Permission.Operation));
        Assert.False(await host.Services.GetRequiredService<IClientGrantStore>().HasAnyAsync(Desktop, Acme, Ct));
        Assert.True(await host.Services.GetRequiredService<IClientGrantStore>().HasAnyAsync(Inventory, Space.Shared, Ct));
        Assert.True((await host.Decision.DecideAsync(JaneActor, Globex, ItemsRead.Here(), secondFactor: false, Ct)).IsSuccess);
        Assert.True((await host.Decision.DecideAsync(JaneActor, Acme, ItemsRead.Here(), secondFactor: false, Ct)).IsFailure);
    }

    [Fact]
    public async Task A_removed_subject_loses_everything_in_every_space()
    {
        using var host = new TestHost();
        await host.Projection.ReplaceMembershipsAsync(Jane, [Acme], Ct);
        await host.Projection.ReplaceUserGrantsAsync(Jane, Acme, [new(ItemsRead.Here())], Ct);
        await host.Projection.ReplaceAdminGrantsAsync(Jane, [new(UsersRead.Here())], Ct);
        await host.Projection.ReplaceClientGrantsAsync(Desktop, Acme, [ItemsRead.Here()], Ct);
        await host.Projection.ReplaceClientGrantsAsync(Desktop, Space.Shared, [ItemsRead.Here()], Ct);

        await host.Projection.RemoveSubjectAsync(AccessSubject.Person(Jane), Ct);
        await host.Projection.RemoveSubjectAsync(AccessSubject.Client(Desktop), Ct);

        Assert.Empty(host.Data.Memberships);
        Assert.Empty(host.Data.UserGrants);
        Assert.Empty(host.Data.AdminGrants);
        Assert.Empty(host.Data.ClientGrants);
    }

    [Fact]
    public async Task Every_projection_publishes_its_event()
    {
        using var host = new TestHost();
        await host.Projection.ReplaceMembershipsAsync(Jane, [Acme], Ct);
        await host.Projection.ReplaceUserGrantsAsync(Jane, Acme, [new(ItemsRead.Here())], Ct);
        await host.Projection.ReplaceAdminGrantsAsync(Jane, [new(UsersRead.Here())], Ct);
        await host.Projection.ReplaceClientGrantsAsync(Desktop, Acme, [ItemsRead.Here()], Ct);
        await host.Projection.RemoveCompartmentAsync(Globex, Ct);
        await host.Projection.RemoveSubjectAsync(AccessSubject.Client(Desktop), Ct);

        var events = host.Events.Events.ToArray();
        Assert.Equal(6, events.Length);
        Assert.Equal(Jane, Assert.IsType<MembershipsChangedEvent>(events[0]).Subject);
        var userGrants = Assert.IsType<GrantsChangedEvent>(events[1]);
        Assert.Equal(AccessSubject.Person(Jane), userGrants.Subject);
        Assert.Equal(Acme, userGrants.Compartment);
        var adminGrants = Assert.IsType<GrantsChangedEvent>(events[2]);
        Assert.Equal(AccessSubject.Person(Jane), adminGrants.Subject);
        Assert.Null(adminGrants.Compartment);
        var clientGrants = Assert.IsType<GrantsChangedEvent>(events[3]);
        Assert.Equal(AccessSubject.Client(Desktop), clientGrants.Subject);
        Assert.Equal(Acme, clientGrants.Compartment);
        Assert.Equal(Globex, Assert.IsType<CompartmentRemovedEvent>(events[4]).Compartment);
        Assert.Equal(AccessSubject.Client(Desktop), Assert.IsType<SubjectRemovedEvent>(events[5]).Subject);
        Assert.All(events, e => Assert.NotEqual(default, e.OccurredAt));
    }

    [Fact]
    public async Task Several_persons_projected_at_once_take_one_event_and_each_comes_once()
    {
        using var host = new TestHost();
        await host.Projection.ReplaceMembershipsAsync([new(Jane, [Acme]), new("john", [Acme, Globex])], Ct);
        await host.Projection.ReplaceUserGrantsAsync([new(Jane, Acme, [new(ItemsRead.Here())]), new("john", Acme, []), new("john", Globex, [new(ItemsRead.Here())])], Ct);
        await host.Projection.ReplaceMembershipsAsync([], Ct);
        await host.Projection.ReplaceUserGrantsAsync([], Ct);

        Assert.Equal([Acme, Globex], await host.Services.GetRequiredService<IMembershipStore>().ListAsync("john", Ct));
        Assert.True((await host.Decision.DecideAsync(JaneActor, Acme, ItemsRead.Here(), secondFactor: false, Ct)).IsSuccess);
        var events = host.Events.Events.ToArray();
        Assert.Equal(2, events.Length);
        Assert.All(events, changed => Assert.Equal([Jane, "john"], Assert.IsType<PersonsChangedEvent>(changed).Subjects));

        await Assert.ThrowsAsync<ArgumentException>(() => host.Projection.ReplaceMembershipsAsync([new(Jane, [Acme]), new(Jane, [Globex])], Ct));
        await Assert.ThrowsAsync<ArgumentException>(() => host.Projection.ReplaceUserGrantsAsync([new(Jane, Acme, []), new(Jane, Acme, [new(ItemsRead.Here())])], Ct));
        Assert.Equal(2, host.Events.Events.Count);
    }

    [Fact]
    public async Task A_suspended_compartment_admits_no_one_until_it_resumes()
    {
        using var host = new TestHost();
        var memberships = host.Services.GetRequiredService<IMembershipStore>();
        async Task<(bool Jane, bool Desktop)> Decided() => (
            (await host.Decision.DecideAsync(JaneActor, Acme, ItemsRead.Here(), secondFactor: false, Ct)).IsSuccess,
            (await host.Decision.DecideAsync(AccessSubject.Client(Desktop), null, Acme, ItemsRead.Here(), secondFactor: false, Ct)).IsSuccess);
        await host.Projection.ReplaceMembershipsAsync(Jane, [Acme, Globex], Ct);
        await host.Projection.ReplaceUserGrantsAsync(Jane, Acme, [new(ItemsRead.Here())], Ct);
        await host.Projection.ReplaceClientGrantsAsync(Desktop, Acme, [ItemsRead.Here()], Ct);
        host.Events.Events.Clear();

        await host.Projection.SuspendCompartmentAsync(Acme, Ct);
        Assert.True(await host.Projection.IsCompartmentSuspendedAsync(Acme, Ct));
        Assert.Equal((false, false), await Decided());
        Assert.Equal([Globex], await memberships.ListAsync(Jane, Ct));
        Assert.Equal(Acme, Assert.IsType<CompartmentRemovedEvent>(Assert.Single(host.Events.Events)).Compartment);

        await host.Projection.ResumeCompartmentAsync(Acme, Ct);
        Assert.Equal((true, true), await Decided());
        Assert.Equal([Acme, Globex], await memberships.ListAsync(Jane, Ct));

        await host.Projection.SuspendCompartmentAsync(Acme, Ct);
        await host.Projection.RemoveCompartmentAsync(Acme, Ct);
        Assert.False(await host.Projection.IsCompartmentSuspendedAsync(Acme, Ct));
        Assert.Equal((false, false), await Decided());
    }

    [Fact]
    public async Task A_right_is_kept_in_the_application_it_names()
    {
        using var host = new TestHost();
        var elsewhere = Permission.Of(Payroll, ItemsRead);
        await host.Projection.ReplaceMembershipsAsync(Jane, [Acme], Ct);
        await host.Projection.ReplaceUserGrantsAsync(Jane, Acme, [new(elsewhere, RequiresSecondFactor: true), new(ItemsRead.Here())], Ct);

        // Two rights, of the same operation in two applications: each keeps its own requirement.
        Assert.Equal([new AccessGrant(elsewhere, true), new AccessGrant(ItemsRead.Here())], await host.Services.GetRequiredService<IUserGrantStore>().ListAsync(Jane, Acme, Ct));
        Assert.True((await host.Decision.DecideAsync(JaneActor, Acme, ItemsRead.Here(), secondFactor: false, Ct)).IsSuccess);
        Assert.Equal(AccessErrors.SecondFactorRequired, (await host.Decision.DecideAsync(JaneActor, Acme, elsewhere, secondFactor: false, Ct)).Error);
        Assert.Equal(AccessErrors.Denied, (await host.Decision.DecideAsync(JaneActor, Acme, Permission.Of("craftnorma", ItemsRead), secondFactor: false, Ct)).Error);
    }

    [Fact]
    public async Task An_operation_projected_twice_requires_a_second_factor_when_either_says_so()
    {
        using var host = new TestHost();

        await host.Projection.ReplaceUserGrantsAsync(Jane, Acme, [new(ItemsRead.Here()), new(ItemsRead.Here(), RequiresSecondFactor: true), new(ItemsWrite.Here())], Ct);

        Assert.Equal([new AccessGrant(ItemsRead.Here(), true), new AccessGrant(ItemsWrite.Here(), false)],
            await host.Services.GetRequiredService<IUserGrantStore>().ListAsync(Jane, Acme, Ct));
    }
}

/// <summary>What the module declares, and how it is registered.</summary>
public sealed class ModuleTests
{
    [Fact]
    public void The_module_has_no_compartments_and_fits_every_frame()
    {
        ApplicationFrame.WithoutCompartments.Validate([AccessModule.Declaration]);
        ApplicationFrame.SingleCompartment("acme").Validate([AccessModule.Declaration]);
        ApplicationFrame.ManyCompartments().WithSharedSpace().Validate([AccessModule.Declaration]);

        Assert.Equal("access", AccessModule.Name);
        Assert.Equal(ModuleCompartments.None, AccessModule.Declaration.Compartments);
        Assert.False(AccessModule.Declaration.AcceptsSharedSpace);
        Assert.Equal(["decisions.read", "grants.read", "grants.write"], AccessModule.Declaration.Operations.Select(o => o.Identity));
        Assert.Equal(AccessModule.Declaration.Operations, AccessOperations.All);
    }

    [Fact]
    public void The_registration_is_idempotent_and_resolves_the_decision_and_the_projection()
    {
        var services = new ServiceCollection().AddLogging().AddStellaegisAccessInMemory().AddStellaegisAccessInMemory().AddStellaegisAccess();
        using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
        using var scope = provider.CreateScope();

        Assert.Single(provider.GetStellaegisModules());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IAccessDecision>());
        Assert.NotNull(scope.ServiceProvider.GetRequiredService<IAccessProjection>());
        Assert.IsType<NullEventPublisher>(provider.GetRequiredService<IEventPublisher>());
    }

}
