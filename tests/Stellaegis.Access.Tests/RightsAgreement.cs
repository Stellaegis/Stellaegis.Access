using Stellaegis.Primitives;
using static Stellaegis.Access.Tests.Fixtures;

namespace Stellaegis.Access.Tests;

/// <summary>
/// The rights read at once say what the decision answers one operation at a time, for every subject, client, space
/// and session of a set where each step of the decision refuses somebody.
/// </summary>
internal static class RightsAgreement
{
    private static readonly Operation[] Operations = [ItemsRead, ItemsWrite, UsersRead, PayrollPay];

    public static async Task AssertAsync(IAccessProjection projection, IAccessDecision decision, IAccessRights rights, CancellationToken ct)
    {
        var john = Guid.Parse("8d1f7c52-0b3e-4c6a-9f27-5e4d3c2b1a09").ToString("N");
        await projection.ReplaceMembershipsAsync(Jane, [Acme], ct);
        await projection.ReplaceUserGrantsAsync(Jane, Acme, [new(ItemsRead.Here()), new(UsersRead.Here(), true), AccessGrant.Of(Warehouse, PayrollPay), new(Permission.Of(Payroll, ItemsWrite))], ct);
        await projection.ReplaceUserGrantsAsync(Jane, Globex, [new(ItemsRead.Here())], ct);        // without a membership: nothing
        await projection.ReplaceMembershipsAsync(john, [Globex], ct);                                 // a member who holds nothing
        await projection.ReplaceAdminGrantsAsync(Jane, [new(UsersRead.Here(), true), new(ItemsWrite.Here())], ct);
        await projection.ReplaceClientGrantsAsync(Desktop, Acme, [ItemsRead.Here(), PayrollPay.Here(), ItemsWrite.Here()], ct);
        await projection.ReplaceClientGrantsAsync(Desktop, Space.Shared, [UsersRead.Here()], ct);

        var (allowed, awaiting) = (0, 0);
        foreach (var subject in new[] { AccessSubject.Person(Jane), AccessSubject.Person(john), AccessSubject.Client(Desktop), AccessSubject.Client(Inventory) })
        foreach (var via in new[] { null, AccessSubject.Client(Desktop), AccessSubject.Client(Inventory) })
        foreach (var space in new Space[] { Acme, Globex, Space.Shared })
        foreach (var secondFactor in new[] { false, true })
        {
            var read = await rights.ReadAsync(subject, via, space, Warehouse, secondFactor, ct);
            foreach (var operation in Operations)
            {
                var where = $"{subject} via {via} in {space}, second factor {secondFactor}, {operation.Identity}";
                var alone = await decision.DecideAsync(subject, via, space, operation.Here(), secondFactor, ct);
                var proven = await decision.DecideAsync(subject, via, space, operation.Here(), secondFactor: true, ct);
                Assert.True(alone.IsSuccess == read.Allowed.Contains(operation.Identity), where);
                // Awaiting: refused as the session stands, allowed once it proves a second factor.
                Assert.True((alone.IsFailure && proven.IsSuccess) == read.AwaitingSecondFactor.Contains(operation.Identity), where);
            }
            Assert.Equal(read.Allowed.Order(StringComparer.Ordinal), read.Allowed);
            allowed += read.Allowed.Count;
            awaiting += read.AwaitingSecondFactor.Count;
        }
        Assert.True(allowed > 0 && awaiting > 0);   // the set exercises both lists
    }
}
