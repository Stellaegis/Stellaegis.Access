using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Stellaegis.Access.AspNetCore;
using Stellaegis.Primitives;
using Stellaegis.Primitives.AspNetCore;
using static Stellaegis.Access.Tests.Fixtures;

namespace Stellaegis.Access.Tests;

/// <summary>Access as the rights system of a host: the policy per operation, answered from the request.</summary>
public sealed class PoliciesTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IAccessProjection ProjectionOf(WebApplication app, out IServiceScope scope)
    {
        scope = app.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IAccessProjection>();
    }

    [Fact]
    public async Task A_person_in_a_compartment_is_decided_by_membership_then_right()
    {
        await using var app = await WebTestHost.StartAsync(ct: Ct);
        var projection = ProjectionOf(app, out var scope);
        using (scope)
        {
            var jane = app.AsPerson(Jane);

            Assert.Equal(HttpStatusCode.Forbidden, (await jane.GetAsync("/api/orgs/acme/items", Ct)).StatusCode);

            await projection.ReplaceMembershipsAsync(Jane, [Acme], Ct);
            Assert.Equal(HttpStatusCode.Forbidden, (await jane.GetAsync("/api/orgs/acme/items", Ct)).StatusCode);

            await projection.ReplaceUserGrantsAsync(Jane, Acme, [new(ItemsRead.Here())], Ct);
            var seen = await jane.GetFromJsonAsync<WebTestHost.Seen>("/api/orgs/acme/items", Ct);
            Assert.Equal(new WebTestHost.Seen(Jane, null, "acme"), seen);

            Assert.Equal(HttpStatusCode.Forbidden, (await jane.PostAsync("/api/orgs/acme/items", null, Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await jane.GetAsync("/api/orgs/globex/items", Ct)).StatusCode);
        }
    }

    [Fact]
    public async Task A_client_is_decided_in_the_space_of_the_request_and_nowhere_else()
    {
        await using var app = await WebTestHost.StartAsync(ct: Ct);
        var projection = ProjectionOf(app, out var scope);
        using (scope)
        {
            await projection.ReplaceClientGrantsAsync(Desktop, Acme, [ItemsRead.Here()], Ct);
            var desktop = app.AsClient(Desktop);

            var seen = await desktop.GetFromJsonAsync<WebTestHost.Seen>("/api/orgs/acme/items", Ct);
            Assert.Equal(new WebTestHost.Seen(Desktop, null, "acme"), seen);
            Assert.Equal(HttpStatusCode.Forbidden, (await desktop.GetAsync("/api/orgs/globex/items", Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await desktop.PostAsync("/api/orgs/acme/items", null, Ct)).StatusCode);
        }
    }

    [Fact]
    public async Task A_person_acting_through_a_client_gets_the_intersection()
    {
        await using var app = await WebTestHost.StartAsync(ct: Ct);
        var projection = ProjectionOf(app, out var scope);
        using (scope)
        {
            await projection.ReplaceMembershipsAsync(Jane, [Acme], Ct);
            await projection.ReplaceUserGrantsAsync(Jane, Acme, [new(ItemsRead.Here()), new(ItemsWrite.Here())], Ct);
            await projection.ReplaceClientGrantsAsync(Desktop, Acme, [ItemsRead.Here()], Ct);
            var janeViaDesktop = app.AsPerson(Jane, via: Desktop);

            var seen = await janeViaDesktop.GetFromJsonAsync<WebTestHost.Seen>("/api/orgs/acme/items", Ct);
            Assert.Equal(new WebTestHost.Seen(Jane, Desktop, "acme"), seen);
            Assert.Equal(HttpStatusCode.Forbidden, (await janeViaDesktop.PostAsync("/api/orgs/acme/items", null, Ct)).StatusCode);

            // Jane alone writes; through a client that does not hold the write, she does not.
            Assert.Equal(HttpStatusCode.OK, (await app.AsPerson(Jane).PostAsync("/api/orgs/acme/items", null, Ct)).StatusCode);
        }
    }

    [Fact]
    public async Task A_route_without_a_request_context_is_decided_in_the_shared_space()
    {
        await using var app = await WebTestHost.StartAsync(ct: Ct);
        var projection = ProjectionOf(app, out var scope);
        using (scope)
        {
            var jane = app.AsPerson(Jane);
            Assert.Equal(HttpStatusCode.Forbidden, (await jane.GetAsync("/api/tools", Ct)).StatusCode);

            // A right in a compartment opens nothing in the shared space.
            await projection.ReplaceMembershipsAsync(Jane, [Acme], Ct);
            await projection.ReplaceUserGrantsAsync(Jane, Acme, [new(ToolsModule.Read.Here())], Ct);
            Assert.Equal(HttpStatusCode.Forbidden, (await jane.GetAsync("/api/tools", Ct)).StatusCode);

            await projection.ReplaceAdminGrantsAsync(Jane, [new(ToolsModule.Read.Here())], Ct);
            Assert.Equal(HttpStatusCode.OK, (await jane.GetAsync("/api/tools", Ct)).StatusCode);

            // A client of the platform, with its right in the shared space.
            Assert.Equal(HttpStatusCode.Forbidden, (await app.AsClient(Inventory).GetAsync("/api/tools", Ct)).StatusCode);
            await projection.ReplaceClientGrantsAsync(Inventory, Space.Shared, [ToolsModule.Read.Here()], Ct);
            Assert.Equal(HttpStatusCode.OK, (await app.AsClient(Inventory).GetAsync("/api/tools", Ct)).StatusCode);
        }
    }

    [Fact]
    public async Task A_token_naming_a_job_is_refused_on_a_route_without_a_request_context()
    {
        await using var app = await WebTestHost.StartAsync(ct: Ct);
        var projection = ProjectionOf(app, out var scope);
        using (scope)
        {
            // Only the code writes job:… — a token naming one is refused, whatever was projected for it.
            await projection.ReplaceAdminGrantsAsync("job:install", [new(ToolsModule.Read.Here())], Ct);
            await projection.ReplaceClientGrantsAsync("job:install", Space.Shared, [ToolsModule.Read.Here()], Ct);
            Assert.Equal(HttpStatusCode.Forbidden, (await app.AsPerson("job:install").GetAsync("/api/tools", Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await app.AsClient("job:install").GetAsync("/api/tools", Ct)).StatusCode);
        }
    }

    [Fact]
    public async Task A_route_acting_on_spaces_is_decided_in_the_shared_space_not_in_the_compartment_it_names()
    {
        await using var app = await WebTestHost.StartAsync(ct: Ct);
        var projection = ProjectionOf(app, out var scope);
        using (scope)
        {
            // A member of acme holding the purge in acme does not purge acme: the purge is an act of administration.
            await projection.ReplaceMembershipsAsync(Jane, [Acme], Ct);
            await projection.ReplaceUserGrantsAsync(Jane, Acme, [new(ItemsModule.Purge.Here())], Ct);
            Assert.Equal(HttpStatusCode.Forbidden, (await app.AsPerson(Jane).DeleteAsync("/api/admin/items/compartments/acme", Ct)).StatusCode);

            await projection.ReplaceAdminGrantsAsync(Jane, [new(ItemsModule.Purge.Here())], Ct);
            var seen = await (await app.AsPerson(Jane).DeleteAsync("/api/admin/items/compartments/acme", Ct)).Content.ReadFromJsonAsync<WebTestHost.Seen>(Ct);
            Assert.Equal(new WebTestHost.Seen(Jane, null, "acme"), seen);
        }
    }

    [Fact]
    public async Task An_anonymous_request_is_challenged_and_an_unresolved_compartment_is_refused()
    {
        await using var app = await WebTestHost.StartAsync(ct: Ct);
        var projection = ProjectionOf(app, out var scope);
        using (scope)
        {
            Assert.Equal(HttpStatusCode.Unauthorized, (await app.GetTestClient().GetAsync("/api/orgs/acme/items", Ct)).StatusCode);

            await projection.ReplaceAdminGrantsAsync(Jane, [new(ItemsRead.Here())], Ct);
            Assert.Equal(HttpStatusCode.Forbidden, (await app.AsPerson(Jane).GetAsync("/api/orgs/Not-A-Compartment/items", Ct)).StatusCode);
        }
    }

    [Fact]
    public async Task A_policy_that_is_not_an_operation_goes_to_the_default_provider()
    {
        await using var app = await WebTestHost.StartAsync(
            more: app => app.MapGet("/api/elsewhere", () => Results.Ok()).RequireAuthorization("elsewhere"),
            configure: builder => builder.Services.AddAuthorizationBuilder().AddPolicy("elsewhere", policy => policy.RequireClaim("client_id", Inventory)),
            ct: Ct);

        Assert.Equal(HttpStatusCode.OK, (await app.AsClient(Inventory).GetAsync("/api/elsewhere", Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await app.AsClient(Desktop).GetAsync("/api/elsewhere", Ct)).StatusCode);

        var provider = app.Services.GetRequiredService<IAuthorizationPolicyProvider>();
        Assert.Null(await provider.GetPolicyAsync("nowhere"));
        Assert.NotNull(await provider.GetPolicyAsync("warehouse:items.read"));
        Assert.Null(await provider.GetPolicyAsync("items.read"));   // an operation of no application names no policy: the startup refuses it
        Assert.Contains((await provider.GetPolicyAsync("warehouse:items.read"))!.Requirements, requirement => requirement is AccessRequirement asked && asked.Permission == ItemsRead.Here());
    }

    [Fact]
    public async Task A_policy_required_by_hand_is_decided_too()
    {
        await using var app = await WebTestHost.StartAsync(
            more: app => app.MapGet("/api/by-hand", () => Results.Ok()).RequireAuthorization("warehouse:tools.read"),
            ct: Ct);
        var projection = ProjectionOf(app, out var scope);
        using (scope)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await app.AsPerson(Jane).GetAsync("/api/by-hand", Ct)).StatusCode);
            await projection.ReplaceAdminGrantsAsync(Jane, [new(ToolsModule.Read.Here())], Ct);
            Assert.Equal(HttpStatusCode.OK, (await app.AsPerson(Jane).GetAsync("/api/by-hand", Ct)).StatusCode);
        }
    }

    [Fact]
    public void The_requirement_names_a_permission()
    {
        Assert.Throws<ArgumentNullException>(() => new AccessRequirement(null!));
        Assert.Equal("warehouse:items.read", new AccessRequirement(ItemsRead.Here()).ToString());
    }

    [Fact]
    public async Task Two_applications_of_one_host_mount_the_same_module_and_a_right_in_one_opens_nothing_in_the_other()
    {
        await using var app = await WebTestHost.StartAsync(
            app => app.MapGroup("/api/payroll").OfApplication(Payroll).BelongsTo<ToolsModule>().LoadsNoResource().RequireAuthorizationPerPermission()
                .MapGet("/tools", () => Results.Ok()).WithMetadata(ToolsModule.Read),
            ct: Ct);
        var projection = ProjectionOf(app, out var scope);
        using (scope)
        {
            await projection.ReplaceAdminGrantsAsync(Jane, [new(ToolsModule.Read.Here())], Ct);
            Assert.Equal(HttpStatusCode.OK, (await app.AsPerson(Jane).GetAsync("/api/tools", Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await app.AsPerson(Jane).GetAsync("/api/payroll/tools", Ct)).StatusCode);

            await projection.ReplaceAdminGrantsAsync(Jane, [new(Permission.Of(Payroll, ToolsModule.Read))], Ct);
            Assert.Equal(HttpStatusCode.Forbidden, (await app.AsPerson(Jane).GetAsync("/api/tools", Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await app.AsPerson(Jane).GetAsync("/api/payroll/tools", Ct)).StatusCode);
        }
    }

    [Fact]
    public async Task The_rights_are_read_on_a_route_of_an_application()
    {
        await using var app = await WebTestHost.StartAsync(
            app => app.MapGet("/api/nowhere/me", (HttpContext http, CancellationToken ct) => http.ReadAccessRightsAsync(ct)).RequireAuthorization(), ct: Ct);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => app.AsPerson(Jane).GetAsync("/api/nowhere/me", Ct));
        Assert.Contains("OfApplication", error.Message);
    }

    [Fact]
    public async Task A_right_that_requires_a_second_factor_opens_to_a_session_whose_amr_holds_mfa()
    {
        await using var app = await WebTestHost.StartAsync(ct: Ct);
        var projection = ProjectionOf(app, out var scope);
        using (scope)
        {
            await projection.ReplaceMembershipsAsync(Jane, [Acme], Ct);
            await projection.ReplaceUserGrantsAsync(Jane, Acme, [new(ItemsRead.Here(), RequiresSecondFactor: true)], Ct);

            Assert.Equal(HttpStatusCode.Forbidden, (await app.AsPerson(Jane).GetAsync("/api/orgs/acme/items", Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await app.AsPerson(Jane, amr: "pwd").GetAsync("/api/orgs/acme/items", Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await app.AsPerson(Jane, amr: "pwd,otp").GetAsync("/api/orgs/acme/items", Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await app.AsPerson(Jane, amr: "pwd,otp,mfa").GetAsync("/api/orgs/acme/items", Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await app.AsPerson(Jane, amr: "pwd,mfa", amrClaim: "http://schemas.microsoft.com/claims/authnmethodsreferences").GetAsync("/api/orgs/acme/items", Ct)).StatusCode);
        }
    }

    [Fact]
    public async Task A_refusal_of_a_policy_answers_problem_details_with_the_code_of_Access()
    {
        await using var app = await WebTestHost.StartAsync(ct: Ct);
        var projection = ProjectionOf(app, out var scope);
        using (scope)
        {
            var notMember = await app.AsPerson(Jane).GetAsync("/api/orgs/acme/items", Ct);
            Assert.Equal(HttpStatusCode.Forbidden, notMember.StatusCode);
            Assert.Equal(AccessErrors.NotMemberCode, await notMember.CodeOfAsync(Ct));

            await projection.ReplaceMembershipsAsync(Jane, [Acme], Ct);
            Assert.Equal(AccessErrors.DeniedCode, await (await app.AsPerson(Jane).GetAsync("/api/orgs/acme/items", Ct)).CodeOfAsync(Ct));

            await projection.ReplaceUserGrantsAsync(Jane, Acme, [new(ItemsRead.Here(), RequiresSecondFactor: true)], Ct);
            var secondFactor = await app.AsPerson(Jane, amr: "pwd").GetAsync("/api/orgs/acme/items", Ct);
            Assert.Equal(HttpStatusCode.Forbidden, secondFactor.StatusCode);
            Assert.Equal(AccessErrors.SecondFactorRequiredCode, await secondFactor.CodeOfAsync(Ct));

            // Nobody authenticated is still challenged, as ASP.NET Core does.
            Assert.Equal(HttpStatusCode.Unauthorized, (await app.GetTestClient().GetAsync("/api/orgs/acme/items", Ct)).StatusCode);
        }
    }

    private sealed class HostOutcomes : Microsoft.AspNetCore.Authorization.IAuthorizationMiddlewareResultHandler
    {
        public Task HandleAsync(RequestDelegate next, HttpContext context, AuthorizationPolicy policy, Microsoft.AspNetCore.Authorization.Policy.PolicyAuthorizationResult authorizeResult)
            => next(context);
    }

    [Fact]
    public void The_refusals_replace_the_answer_of_ASP_NET_Core_and_never_one_the_host_brought()
    {
        static Type? Outcomes(IServiceCollection services)
            => services.Last(descriptor => descriptor.ServiceType == typeof(Microsoft.AspNetCore.Authorization.IAuthorizationMiddlewareResultHandler)).ImplementationType;

        Assert.Equal("AccessRefusalResultHandler", Outcomes(new ServiceCollection().AddStellaegisAccessPolicies())!.Name);

        var host = new ServiceCollection();
        host.AddSingleton<Microsoft.AspNetCore.Authorization.IAuthorizationMiddlewareResultHandler, HostOutcomes>();
        Assert.Equal(typeof(HostOutcomes), Outcomes(host.AddStellaegisAccessPolicies()));
    }

    [Fact]
    public async Task A_route_answers_the_rights_of_its_caller_where_the_policies_would_decide_them()
    {
        await using var app = await WebTestHost.StartAsync(
            app =>
            {
                app.MapGroup("/api/orgs/{org}").OfApplication(Warehouse).BelongsTo<ItemsModule>().RequireRequestContext().LoadsNoResource()
                    .MapGet("/me", (HttpContext http, CancellationToken ct) => http.ReadAccessRightsAsync(ct)).RequireAuthorization();
                app.MapGet("/api/me", (HttpContext http, CancellationToken ct) => http.ReadAccessRightsAsync(ct)).OfApplication(Warehouse).RequireAuthorization();
                app.MapGet("/open/me", (HttpContext http, CancellationToken ct) => http.ReadAccessRightsAsync(ct)).OfApplication(Warehouse).AllowAnonymous();
            },
            ct: Ct);
        var projection = ProjectionOf(app, out var scope);
        using (scope)
        {
            await projection.ReplaceMembershipsAsync(Jane, [Acme], Ct);
            await projection.ReplaceUserGrantsAsync(Jane, Acme, [new(ItemsRead.Here()), AccessGrant.Of(Warehouse, PayrollPay)], Ct);
            await projection.ReplaceAdminGrantsAsync(Jane, [new(ToolsModule.Read.Here(), true)], Ct);
            await projection.ReplaceClientGrantsAsync(Desktop, Acme, [ItemsRead.Here()], Ct);

            async Task AssertRightsAsync(HttpClient caller, string route, string[] allowed, string[] awaiting)
            {
                var rights = (await caller.GetFromJsonAsync<AccessRights>(route, Ct))!;
                Assert.Equal(allowed, rights.Allowed);
                Assert.Equal(awaiting, rights.AwaitingSecondFactor);
            }

            // In the compartment of the route, in the shared space elsewhere, with what the session proved.
            await AssertRightsAsync(app.AsPerson(Jane), "/api/orgs/acme/me", ["items.read"], ["payroll.pay"]);
            await AssertRightsAsync(app.AsPerson(Jane, amr: "pwd,otp,mfa"), "/api/orgs/acme/me", ["items.read", "payroll.pay"], []);
            await AssertRightsAsync(app.AsPerson(Jane, via: Desktop), "/api/orgs/acme/me", ["items.read"], []);
            await AssertRightsAsync(app.AsPerson(Jane), "/api/orgs/globex/me", [], []);
            await AssertRightsAsync(app.AsPerson(Jane), "/api/me", [], ["tools.read"]);
            await AssertRightsAsync(app.AsPerson(Jane, amr: "mfa"), "/api/me", ["tools.read"], []);
            await AssertRightsAsync(app.AsClient(Desktop), "/api/orgs/acme/me", ["items.read"], []);

            // Holding nothing is an answer; naming a job, or nobody, is holding nothing; no session is no answer.
            await AssertRightsAsync(app.AsPerson(Guid.NewGuid().ToString("N")), "/api/me", [], []);
            await projection.ReplaceAdminGrantsAsync("job:install", [new(ToolsModule.Read.Here())], Ct);
            await AssertRightsAsync(app.AsPerson("job:install"), "/api/me", [], []);
            await AssertRightsAsync(app.GetTestClient(), "/open/me", [], []);
            Assert.Equal(HttpStatusCode.Unauthorized, (await app.GetTestClient().GetAsync("/api/me", Ct)).StatusCode);
        }
    }
}
