using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Stellaegis.Access.AspNetCore;
using Stellaegis.Primitives;
using static Stellaegis.Access.Tests.Fixtures;

namespace Stellaegis.Access.Tests;

/// <summary>The decision and projection routes, under the operations Access itself decides.</summary>
public sealed class EndpointsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private const string Registry = "registry";

    /// <summary>A host where the inventory may ask decisions and the registry may project, both in the shared space.</summary>
    private static async Task<WebApplication> StartAsync()
    {
        var app = await WebTestHost.StartAsync(ct: Ct);
        using var scope = app.Services.CreateScope();
        var projection = scope.ServiceProvider.GetRequiredService<IAccessProjection>();
        await projection.ReplaceClientGrantsAsync(Inventory, Space.Shared, [AccessOperations.DecisionsRead.Here(), AccessOperations.DecisionsRead.OfBase()], Ct);
        await projection.ReplaceClientGrantsAsync(Registry, Space.Shared, [AccessOperations.GrantsWrite.OfBase(), AccessOperations.GrantsRead.OfBase()], Ct);
        return app;
    }

    [Fact]
    public async Task The_registry_projects_and_the_inventory_asks_the_three_decisions()
    {
        await using var app = await StartAsync();
        var registry = app.AsClient(Registry);
        var inventory = app.AsClient(Inventory);

        // Projected over HTTP, read back over HTTP.
        Assert.Equal(HttpStatusCode.NoContent, (await registry.PutAsJsonAsync($"/api/access/memberships/{Jane}", new[] { "acme" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await registry.PutAsJsonAsync($"/api/access/user-grants/{Jane}/acme", new[] { new ProjectedGrant(Warehouse, ItemsRead.Identity), new ProjectedGrant(Warehouse, PayrollPay.Identity, true) }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await registry.PutAsJsonAsync($"/api/access/admin-grants/{Jane}", new[] { new ProjectedGrant(Warehouse, UsersRead.Identity) }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await registry.PutAsJsonAsync($"/api/access/client-grants/{Desktop}/acme", new[] { new ProjectedPermission(Warehouse, ItemsRead.Identity) }, Ct)).StatusCode);
        Assert.Equal(["acme"], (await registry.GetFromJsonAsync<string[]>($"/api/access/memberships/{Jane}", Ct))!);
        Assert.Equal([new ProjectedGrant(Warehouse, ItemsRead.Identity), new ProjectedGrant(Warehouse, PayrollPay.Identity, true)], (await registry.GetFromJsonAsync<ProjectedGrant[]>($"/api/access/user-grants/{Jane}/acme", Ct))!);
        Assert.Equal([new ProjectedGrant(Warehouse, UsersRead.Identity)], (await registry.GetFromJsonAsync<ProjectedGrant[]>($"/api/access/admin-grants/{Jane}", Ct))!);
        Assert.Equal([new ProjectedPermission(Warehouse, ItemsRead.Identity)], (await registry.GetFromJsonAsync<ProjectedPermission[]>($"/api/access/client-grants/{Desktop}/acme", Ct))!);

        // The three decisions.
        Assert.Equal(HttpStatusCode.NoContent, (await inventory.PostAsJsonAsync("/api/access/users/decide", new UserDecisionRequest(Jane, "acme", Warehouse, ItemsRead.Identity), Ct)).StatusCode);
        var denied = await inventory.PostAsJsonAsync("/api/access/users/decide", new UserDecisionRequest(Jane, "acme", Warehouse, ItemsWrite.Identity), Ct);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal(AccessErrors.DeniedCode, await denied.CodeOfAsync(Ct));
        var notMember = await inventory.PostAsJsonAsync("/api/access/users/decide", new UserDecisionRequest(Jane, "globex", Warehouse, ItemsRead.Identity), Ct);
        Assert.Equal(AccessErrors.NotMemberCode, await notMember.CodeOfAsync(Ct));
        var viaDenied = await inventory.PostAsJsonAsync("/api/access/users/decide", new UserDecisionRequest(Jane, "acme", Warehouse, ItemsRead.Identity, Via: Inventory), Ct);
        Assert.Equal(AccessErrors.ViaDeniedCode, await viaDenied.CodeOfAsync(Ct));
        Assert.Equal(HttpStatusCode.NoContent, (await inventory.PostAsJsonAsync("/api/access/users/decide", new UserDecisionRequest(Jane, "acme", Warehouse, ItemsRead.Identity, Via: Desktop), Ct)).StatusCode);
        var withoutSecondFactor = await inventory.PostAsJsonAsync("/api/access/users/decide", new UserDecisionRequest(Jane, "acme", Warehouse, PayrollPay.Identity), Ct);
        Assert.Equal(AccessErrors.SecondFactorRequiredCode, await withoutSecondFactor.CodeOfAsync(Ct));
        Assert.Equal(HttpStatusCode.NoContent, (await inventory.PostAsJsonAsync("/api/access/users/decide", new UserDecisionRequest(Jane, "acme", Warehouse, PayrollPay.Identity, SecondFactor: true), Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await inventory.PostAsJsonAsync("/api/access/admins/decide", new AdminDecisionRequest(Jane, Warehouse, UsersRead.Identity), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await inventory.PostAsJsonAsync("/api/access/admins/decide", new AdminDecisionRequest(Jane, Warehouse, ItemsRead.Identity), Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await inventory.PostAsJsonAsync("/api/access/clients/decide", new ClientDecisionRequest(Desktop, "acme", Warehouse, ItemsRead.Identity), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await inventory.PostAsJsonAsync("/api/access/clients/decide", new ClientDecisionRequest(Desktop, "_shared", Warehouse, ItemsRead.Identity), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await inventory.PostAsJsonAsync("/api/access/clients/decide", new ClientDecisionRequest(Inventory, "_shared", Base, AccessOperations.DecisionsRead.Identity), Ct)).StatusCode);

        // The same three, without an operation: what the subject may do, read at once.
        Assert.Equal(["items.read"], (await RightsAsync("users", new UserRightsRequest(Jane, "acme", Warehouse))).Allowed);
        Assert.Equal([PayrollPay.Identity], (await RightsAsync("users", new UserRightsRequest(Jane, "acme", Warehouse))).AwaitingSecondFactor);
        Assert.Equal([ItemsRead.Identity], (await RightsAsync("users", new UserRightsRequest(Jane, "acme", Warehouse, Via: Desktop, SecondFactor: true))).Allowed);
        Assert.Equal([UsersRead.Identity], (await RightsAsync("admins", new AdminRightsRequest(Jane, Warehouse))).Allowed);
        Assert.Equal([ItemsRead.Identity], (await RightsAsync("clients", new ClientRightsRequest(Desktop, "acme", Warehouse))).Allowed);
        Assert.Empty((await RightsAsync("clients", new ClientRightsRequest(Desktop, "_shared", Warehouse))).Allowed);
        async Task<AccessRights> RightsAsync(string domain, object question)
            => (await (await inventory.PostAsJsonAsync($"/api/access/{domain}/rights", question, Ct)).EnsureSuccessStatusCode().Content.ReadFromJsonAsync<AccessRights>(Ct))!;

        // Removals.
        Assert.Equal(HttpStatusCode.NoContent, (await registry.DeleteAsync("/api/access/compartments/acme", Ct)).StatusCode);
        Assert.Empty((await registry.GetFromJsonAsync<string[]>($"/api/access/memberships/{Jane}", Ct))!);
        Assert.Equal(HttpStatusCode.NoContent, (await registry.DeleteAsync($"/api/access/subjects/persons/{Jane}", Ct)).StatusCode);
        Assert.Empty((await registry.GetFromJsonAsync<ProjectedGrant[]>($"/api/access/admin-grants/{Jane}", Ct))!);
        Assert.Equal(HttpStatusCode.NoContent, (await registry.DeleteAsync($"/api/access/subjects/clients/{Desktop}", Ct)).StatusCode);
    }

    [Fact]
    public async Task The_routes_are_decided_by_Access_itself()
    {
        await using var app = await StartAsync();

        // The inventory asks decisions and projects nothing; the registry projects and asks nothing; a stranger does nothing.
        Assert.Equal(HttpStatusCode.Forbidden, (await app.AsClient(Inventory).PutAsJsonAsync($"/api/access/admin-grants/{Jane}", new[] { new ProjectedGrant(Warehouse, UsersRead.Identity) }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.AsClient(Registry).PostAsJsonAsync("/api/access/admins/decide", new AdminDecisionRequest(Jane, Warehouse, UsersRead.Identity), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.AsClient(Desktop).PostAsJsonAsync("/api/access/admins/decide", new AdminDecisionRequest(Jane, Warehouse, UsersRead.Identity), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.AsClient(Registry).PostAsJsonAsync("/api/access/admins/rights", new AdminRightsRequest(Jane, Warehouse), Ct)).StatusCode);
        var asker = await app.AsClient(Inventory).PostAsJsonAsync("/api/access/admins/decide", new AdminDecisionRequest(Jane, Payroll, UsersRead.Identity), Ct);
        Assert.Equal(HttpStatusCode.Forbidden, asker.StatusCode);
        Assert.Equal(AccessErrors.AskerDeniedCode, await asker.CodeOfAsync(Ct));
        Assert.Equal(HttpStatusCode.Forbidden, (await app.AsClient(Inventory).PostAsJsonAsync("/api/access/admins/rights", new AdminRightsRequest(Jane, Payroll), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await app.GetTestClient().PostAsJsonAsync("/api/access/admins/decide", new AdminDecisionRequest(Jane, Warehouse, UsersRead.Identity), Ct)).StatusCode);
    }

    [Fact]
    public async Task An_ill_formed_question_or_snapshot_answers_400_with_its_code()
    {
        await using var app = await StartAsync();
        var registry = app.AsClient(Registry);
        var inventory = app.AsClient(Inventory);

        var badCompartment = await inventory.PostAsJsonAsync("/api/access/users/decide", new UserDecisionRequest(Jane, "Not-A-Compartment", Warehouse, ItemsRead.Identity), Ct);
        Assert.Equal(HttpStatusCode.BadRequest, badCompartment.StatusCode);
        Assert.Equal("Decision.Invalid", await badCompartment.CodeOfAsync(Ct));
        Assert.Equal(HttpStatusCode.BadRequest, (await inventory.PostAsJsonAsync("/api/access/admins/decide", new AdminDecisionRequest(Jane, Warehouse, "Items.Read"), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await inventory.PostAsJsonAsync("/api/access/clients/decide", new ClientDecisionRequest(Desktop, "shared space", Warehouse, ItemsRead.Identity), Ct)).StatusCode);

        Assert.Equal(HttpStatusCode.BadRequest, (await inventory.PostAsJsonAsync("/api/access/users/rights", new UserRightsRequest(Jane, "Not-A-Compartment", Warehouse), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await inventory.PostAsJsonAsync("/api/access/admins/rights", new AdminRightsRequest(" ", Warehouse), Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await inventory.PostAsJsonAsync("/api/access/clients/rights", new ClientRightsRequest(Desktop, "shared space", Warehouse), Ct)).StatusCode);

        var badSnapshot = await registry.PutAsJsonAsync($"/api/access/user-grants/{Jane}/acme", new[] { new ProjectedGrant(Warehouse, "items read") }, Ct);
        Assert.Equal(HttpStatusCode.BadRequest, badSnapshot.StatusCode);
        Assert.Equal("Projection.Invalid", await badSnapshot.CodeOfAsync(Ct));
        // The rights are named with their application: a bare operation, the form of earlier versions, is refused.
        Assert.Equal(HttpStatusCode.BadRequest, (await registry.PutAsJsonAsync($"/api/access/admin-grants/{Jane}", new[] { UsersRead.Identity }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await registry.PutAsJsonAsync($"/api/access/admin-grants/{Jane}", new[] { new { operation = "users.read" } }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await registry.PutAsJsonAsync($"/api/access/client-grants/{Desktop}/acme", new[] { new ProjectedPermission("admin", "users.read") }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await inventory.PostAsJsonAsync("/api/access/admins/decide", new { subject = Jane, operation = "users.read" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await inventory.PostAsJsonAsync("/api/access/admins/rights", new { subject = Jane }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await registry.PutAsJsonAsync($"/api/access/memberships/{Jane}", new[] { "Acme" }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await registry.DeleteAsync("/api/access/compartments/Acme", Ct)).StatusCode);
    }

    [Fact]
    public async Task Several_persons_are_projected_in_one_call()
    {
        await using var app = await StartAsync();
        var registry = app.AsClient(Registry);
        var read = new ProjectedGrant(Warehouse, ItemsRead.Identity);

        Assert.Equal(HttpStatusCode.NoContent, (await registry.PutAsJsonAsync("/api/access/memberships", new[] { new ProjectedMemberships(Jane, ["acme"]), new ProjectedMemberships("john", ["acme", "globex"]) }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await registry.PutAsJsonAsync("/api/access/user-grants", new[] { new ProjectedUserGrants(Jane, "acme", [read]), new ProjectedUserGrants("john", "globex", [read]) }, Ct)).StatusCode);
        Assert.Equal(["acme", "globex"], (await registry.GetFromJsonAsync<string[]>("/api/access/memberships/john", Ct))!);
        Assert.Equal([read], (await registry.GetFromJsonAsync<ProjectedGrant[]>($"/api/access/user-grants/{Jane}/acme", Ct))!);
        Assert.Empty((await registry.GetFromJsonAsync<ProjectedGrant[]>("/api/access/user-grants/john/acme", Ct))!);

        // One faulty snapshot, a person twice, too many: nothing is written. And the write is the registry's.
        object[] refused =
        [
            new[] { new ProjectedMemberships(Jane, []), new ProjectedMemberships("john", ["Acme"]) },
            new[] { new ProjectedMemberships(Jane, []), new ProjectedMemberships(Jane, ["acme"]) },
            new[] { new ProjectedMemberships(Jane, []), new ProjectedMemberships(" ", ["acme"]) },
            new[] { new { subject = Jane } },
            Enumerable.Range(0, AccessProjectionEndpoints.MaxSnapshots + 1).Select(number => new ProjectedMemberships($"person{number}", [])).ToArray(),
        ];
        foreach (var body in refused)
            Assert.Equal(HttpStatusCode.BadRequest, (await registry.PutAsJsonAsync("/api/access/memberships", body, Ct)).StatusCode);
        object[] refusedGrants =
        [
            new[] { new ProjectedUserGrants(Jane, "acme", []), new ProjectedUserGrants("john", "acme", [new ProjectedGrant(Warehouse, "items read")]) },
            new[] { new ProjectedUserGrants(Jane, "acme", []), new ProjectedUserGrants(Jane, "acme", [read]) },
            new[] { new { subject = Jane, compartment = "acme" } },
            Enumerable.Range(0, AccessProjectionEndpoints.MaxSnapshots + 1).Select(number => new ProjectedUserGrants($"person{number}", "acme", [])).ToArray(),
        ];
        foreach (var body in refusedGrants)
            Assert.Equal(HttpStatusCode.BadRequest, (await registry.PutAsJsonAsync("/api/access/user-grants", body, Ct)).StatusCode);
        Assert.Equal(["acme"], (await registry.GetFromJsonAsync<string[]>($"/api/access/memberships/{Jane}", Ct))!);
        Assert.Equal([read], (await registry.GetFromJsonAsync<ProjectedGrant[]>($"/api/access/user-grants/{Jane}/acme", Ct))!);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.AsClient(Inventory).PutAsJsonAsync("/api/access/memberships", new[] { new ProjectedMemberships(Jane, []) }, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.AsClient(Inventory).PutAsJsonAsync("/api/access/user-grants", new[] { new ProjectedUserGrants(Jane, "acme", []) }, Ct)).StatusCode);
    }

    [Fact]
    public async Task A_compartment_is_suspended_and_resumed_over_HTTP()
    {
        await using var app = await StartAsync();
        var registry = app.AsClient(Registry);
        const string suspension = "/api/access/compartments/acme/suspension";
        await registry.PutAsJsonAsync($"/api/access/memberships/{Jane}", new[] { "acme" }, Ct);

        Assert.False(await registry.GetFromJsonAsync<bool>(suspension, Ct));
        Assert.Equal(HttpStatusCode.NoContent, (await registry.PutAsync(suspension, null, Ct)).StatusCode);
        Assert.True(await registry.GetFromJsonAsync<bool>(suspension, Ct));
        Assert.Empty((await registry.GetFromJsonAsync<string[]>($"/api/access/memberships/{Jane}", Ct))!);
        Assert.Equal(HttpStatusCode.NoContent, (await registry.DeleteAsync(suspension, Ct)).StatusCode);
        Assert.Equal(["acme"], (await registry.GetFromJsonAsync<string[]>($"/api/access/memberships/{Jane}", Ct))!);

        Assert.Equal(HttpStatusCode.BadRequest, (await registry.PutAsync("/api/access/compartments/Acme/suspension", null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await registry.DeleteAsync("/api/access/compartments/Acme/suspension", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await registry.GetAsync("/api/access/compartments/Acme/suspension", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.AsClient(Inventory).PutAsync(suspension, null, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.AsClient(Inventory).DeleteAsync(suspension, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.AsClient(Inventory).GetAsync(suspension, Ct)).StatusCode);
    }

    [Fact]
    public async Task A_projection_over_HTTP_publishes_the_event_of_the_module()
    {
        var events = new CapturingEventPublisher();
        await using var app = await WebTestHost.StartAsync(configure: builder => builder.Services.AddSingleton<IEventPublisher>(events), ct: Ct);
        using (var scope = app.Services.CreateScope())
            await scope.ServiceProvider.GetRequiredService<IAccessProjection>().ReplaceClientGrantsAsync(Registry, Space.Shared, [AccessOperations.GrantsWrite.OfBase()], Ct);
        events.Events.Clear();

        Assert.Equal(HttpStatusCode.NoContent, (await app.AsClient(Registry).PutAsJsonAsync($"/api/access/user-grants/{Jane}/acme", new[] { new ProjectedGrant(Warehouse, ItemsRead.Identity) }, Ct)).StatusCode);

        var changed = Assert.IsType<GrantsChangedEvent>(Assert.Single(events.Events));
        Assert.Equal(AccessSubject.Person(Jane), changed.Subject);
        Assert.Equal(Acme, changed.Compartment);
    }

    [Fact]
    public async Task A_host_that_opens_the_questions_on_its_private_network_asks_nobody_who_they_are()
    {
        await using var app = await WebTestHost.StartAsync(app => app.MapGroup("/private").MapAccessDecisionEndpoints().AllowAnonymous(), ct: Ct);

        var answer = await app.GetTestClient().PostAsJsonAsync("/private/access/admins/decide", new AdminDecisionRequest(Jane, Warehouse, UsersRead.Identity), Ct);
        Assert.Equal(AccessErrors.NotMemberCode, await answer.CodeOfAsync(Ct));
    }
}
