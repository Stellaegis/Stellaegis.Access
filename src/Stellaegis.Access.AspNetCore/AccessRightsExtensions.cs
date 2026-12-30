using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Stellaegis.Primitives;

namespace Stellaegis.Access.AspNetCore;

/// <summary>Reads, from a route, what the caller may do.</summary>
public static class AccessRightsExtensions
{
    /// <summary>
    /// The rights of the caller in the space of the request: who, through which client, where, and whether the session
    /// proved a second factor are read as the policies of Access read them, so that what this answers is what the
    /// routes will. On a route that reads the request context, the space is the compartment of the request; on a route
    /// of a module without compartments, the shared space.
    /// </summary>
    /// <remarks>
    /// The route that answers it asks an authenticated caller and no operation: a person who holds nothing gets two empty
    /// lists, which a screen tells from a call refused. A principal not authenticated, a token naming an actor no token
    /// may name, a compartment that cannot be resolved: nothing held.
    /// <para>
    /// ⚠ The handler takes the <see cref="CancellationToken"/> beside the <see cref="HttpContext"/>, which is why this
    /// asks for one: a lambda of the context alone is a <see cref="RequestDelegate"/> to <c>MapGet</c>, what it returns
    /// is discarded, and the route answers 200 with nothing.
    /// </para>
    /// </remarks>
    /// <param name="http">The request.</param>
    /// <param name="cancellationToken">Cancels the reading, the request's own in a route.</param>
    /// <example>
    /// <code>
    /// app.MapGet("/api/me/operations", (HttpContext http, CancellationToken ct) => http.ReadAccessRightsAsync(ct)).RequireAuthorization();
    /// </code>
    /// </example>
    /// <exception cref="InvalidOperationException">The host does not hold Access in process: a host that asks its decisions over HTTP has no list to read.</exception>
    public static async Task<AccessRights> ReadAccessRightsAsync(this HttpContext http, CancellationToken cancellationToken)
    {
        Guard.NotNull(http);
        var rights = http.RequestServices.GetService<IAccessRights>() ?? throw new InvalidOperationException(
            $"No {nameof(IAccessRights)} is registered: the rights are read where Access is in process, not through Stellaegis.Access.Client.");
        if (http.User.Identity?.IsAuthenticated != true || Callers.Read(http) is not { } caller)
            return AccessRights.None;
        return await rights.ReadAsync(caller.Subject, caller.Via, caller.Space, caller.SecondFactor, cancellationToken).ConfigureAwait(false);
    }
}
