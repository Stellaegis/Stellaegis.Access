using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Stellaegis.Primitives;
using Stellaegis.Primitives.Hosting;

namespace Stellaegis.Access.Client;

/// <summary>
/// The options of a resource server reaching the host that holds Access, bound from <c>Stellaegis:Access:Client</c>:
/// the address under which the decision routes are mapped.
/// <code>
/// Stellaegis:Access:Client:BaseUrl = https://access.internal/api/access
/// </code>
/// </summary>
public sealed class AccessClientOptions : StellaegisClientOptions
{
    /// <summary>The configuration section of the options, <c>Stellaegis:Access:Client</c>.</summary>
    public const string SectionName = "Stellaegis:Access:Client";
}

/// <summary>
/// Gives the client the bearer token it presents to the decision routes — which Access itself decides, under
/// <c>decisions.read</c> granted to the client of the resource server in the application it asks about, in the shared space. The host implements it
/// over its own way of obtaining one, the client credentials of <c>Stellaegis.Issuer.Client</c> usually:
/// <code>
/// services.AddSingleton&lt;IAccessClientTokenProvider&gt;(provider => new M2MAccessToken(provider.GetRequiredService&lt;M2MTokenProvider&gt;()));
/// </code>
/// Without one registered, the client presents no token, for a host that authenticates otherwise.
/// </summary>
public interface IAccessClientTokenProvider
{
    /// <summary>The token to present, or <see langword="null"/> for none.</summary>
    ValueTask<string?> GetTokenAsync(CancellationToken cancellationToken = default);
}

/// <summary>
/// The decision asked over HTTP, under the same port as in process: a person in a compartment goes to
/// <c>users/decide</c>, a person in the shared space to <c>admins/decide</c>, a client to <c>clients/decide</c>.
/// A 204 is a yes; a 403 carrying a code of <see cref="AccessErrors"/> is the refusal, with that error; anything else
/// is no decision, and throws <see cref="HttpRequestException"/> — a 401 of the client's own token included, which is a
/// fault of the installation, never a refusal of the person, as is <see cref="AccessErrors.AskerDenied"/>, answered to a
/// service that does not hold <c>decisions.read</c> in the application it asks about. The question for a person carries
/// whether the session proved a second factor.
/// <para>
/// The rights read at once go to <c>users/rights</c>, <c>admins/rights</c> and <c>clients/rights</c>, under the port of
/// the core too, and are never cached: a 200 is the answer, empty lists included, and anything else throws.
/// </para>
/// </summary>
public sealed class HttpAccessDecision(HttpClient http, IServiceProvider services) : IAccessDecision, IAccessRights
{
    private readonly IAccessClientTokenProvider? _tokens = Guard.NotNull(services).GetService<IAccessClientTokenProvider>();

    /// <inheritdoc/>
    public ValueTask<Result> DecideAsync(Actor actor, Space space, Permission permission, bool secondFactor, CancellationToken cancellationToken = default)
    {
        Guard.NotNull(actor);
        return DecideAsync(AccessSubject.Of(actor), actor.Via is { } via ? AccessSubject.Of(via) : null, space, permission, secondFactor, cancellationToken);
    }

    /// <inheritdoc/>
    public async ValueTask<Result> DecideAsync(AccessSubject subject, AccessSubject? via, Space space, Permission permission, bool secondFactor, CancellationToken cancellationToken = default)
    {
        Guard.NotNull(subject);
        Guard.NotNull(space);
        Guard.NotNull(permission);

        var (route, body) = subject.Kind == SubjectKind.Client
            ? ("clients/decide", (object)new ClientQuestion(subject.Id, space.ToSegment(), permission.Application, permission.Operation, via?.Id))
            : space.Compartment is { } compartment
                ? ("users/decide", new UserQuestion(subject.Id, compartment.Value, permission.Application, permission.Operation, via?.Id, secondFactor))
                : ("admins/decide", new AdminQuestion(subject.Id, permission.Application, permission.Operation, via?.Id, secondFactor));

        using var response = await AskAsync(route, body, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NoContent)
            return Result.Success();
        var error = await response.ReadErrorAsync(cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.Forbidden && error is not null && Refusals.TryGetValue(error.Code, out var refusal))
            return Result.Failure(refusal);
        throw Unexpected(response, error, "which is no decision");
    }

    /// <inheritdoc/>
    public Task<AccessRights> ReadAsync(Actor actor, Space space, string application, bool secondFactor, CancellationToken cancellationToken = default)
    {
        Guard.NotNull(actor);
        return ReadAsync(AccessSubject.Of(actor), actor.Via is { } via ? AccessSubject.Of(via) : null, space, application, secondFactor, cancellationToken);
    }

    /// <inheritdoc/>
    public async Task<AccessRights> ReadAsync(AccessSubject subject, AccessSubject? via, Space space, string application, bool secondFactor, CancellationToken cancellationToken = default)
    {
        Guard.NotNull(subject);
        Guard.NotNull(space);

        var (route, body) = subject.Kind == SubjectKind.Client
            ? ("clients/rights", (object)new ClientRights(subject.Id, space.ToSegment(), application, via?.Id))
            : space.Compartment is { } compartment
                ? ("users/rights", new UserRights(subject.Id, compartment.Value, application, via?.Id, secondFactor))
                : ("admins/rights", new AdminRights(subject.Id, application, via?.Id, secondFactor));

        using var response = await AskAsync(route, body, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode != HttpStatusCode.OK)
            throw Unexpected(response, await response.ReadErrorAsync(cancellationToken).ConfigureAwait(false), "where the rights were asked");
        // A body without the two lists is not an answer of Access: read as nothing held, it would empty every menu in silence.
        return await response.Content.ReadFromJsonAsync<AccessRights>(cancellationToken).ConfigureAwait(false) is { Allowed: not null, AwaitingSecondFactor: not null } rights
            ? rights
            : throw Unexpected(response, null, "without the two lists of the rights");
    }

    private async Task<HttpResponseMessage> AskAsync(string route, object body, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, route) { Content = JsonContent.Create(body, body.GetType()) };
        if (_tokens is not null && await _tokens.GetTokenAsync(cancellationToken).ConfigureAwait(false) is { } token)
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return await http.SendAsync(request, cancellationToken).ConfigureAwait(false);
    }

    private static HttpRequestException Unexpected(HttpResponseMessage response, Error? error, string what)
        => new($"Access answered {(int)response.StatusCode}{(error is null ? "" : $" {error.Code}: {error.Message}")}, {what}.", null, response.StatusCode);

    // What the decision routes answer by design: a 204 is a yes, a 403 carrying one of these codes is a refusal of
    // the person, given back as the error of Access itself. Anything else is not a decision — a 401 of the client's
    // own token, a question Access found malformed, a success that is not the 204 — and fails the request rather than
    // reach the person as a refusal.
    private static readonly Dictionary<string, Error> Refusals = new[]
    {
        AccessErrors.NotMember, AccessErrors.Denied, AccessErrors.ViaDenied, AccessErrors.SecondFactorRequired,
    }.ToDictionary(refusal => refusal.Code, StringComparer.Ordinal);

    private sealed record UserQuestion(string Subject, string Compartment, string Application, string Operation, string? Via, bool SecondFactor);

    private sealed record AdminQuestion(string Subject, string Application, string Operation, string? Via, bool SecondFactor);

    private sealed record ClientQuestion(string Subject, string Space, string Application, string Operation, string? Via);

    private sealed record UserRights(string Subject, string Compartment, string Application, string? Via, bool SecondFactor);

    private sealed record AdminRights(string Subject, string Application, string? Via, bool SecondFactor);

    private sealed record ClientRights(string Subject, string Space, string Application, string? Via);
}

/// <summary>Registers the decision over HTTP, with its cache.</summary>
public static class AccessClientServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="IAccessDecision"/> and <see cref="IAccessRights"/> over HTTP, their options bound from <paramref name="sectionName"/> and
    /// validated at startup, the decision behind its cache (<see cref="AccessDecisionCache"/>, options under
    /// <c>Stellaegis:Access:Cache</c>). For a resource server that has no Access in process:
    /// <code>
    /// builder.Services.AddStellaegisAccessClient(builder.Configuration).AddStellaegisAccessPolicies();
    /// </code>
    /// Register an <see cref="IAccessClientTokenProvider"/> before when the routes ask a token. The host connects its
    /// subscriptions to the events of Access on <see cref="AccessDecisionCache"/>, so that a changed right is seen
    /// before the entries expire.
    /// </summary>
    /// <returns>The builder of the underlying HTTP client, to add handlers to.</returns>
    public static IHttpClientBuilder AddStellaegisAccessClient(this IServiceCollection services, IConfiguration configuration, string sectionName = AccessClientOptions.SectionName)
    {
        Guard.NotNull(services);
        Guard.NotNull(configuration);
        services.AddStellaegisOptions<AccessCacheOptions>(configuration, AccessCacheOptions.SectionName);
        var builder = services.AddStellaegisHttpClient<HttpAccessDecision, HttpAccessDecision, AccessClientOptions>(configuration, sectionName);
        Cached(services);
        return builder;
    }

    /// <summary>
    /// Registers the decision over HTTP as <see cref="AddStellaegisAccessClient(IServiceCollection, IConfiguration, string)"/>
    /// does, with its options configured in code.
    /// </summary>
    public static IHttpClientBuilder AddStellaegisAccessClient(this IServiceCollection services, Action<AccessClientOptions> configure, Action<AccessCacheOptions>? configureCache = null)
    {
        Guard.NotNull(services);
        Guard.NotNull(configure);
        services.AddStellaegisOptions<AccessCacheOptions>(configureCache ?? (_ => { }));
        var builder = services.AddStellaegisHttpClient<HttpAccessDecision, HttpAccessDecision, AccessClientOptions>(configure);
        Cached(services);
        return builder;
    }

    private static void Cached(IServiceCollection services)
    {
        services.TryAddSingleton<AccessDecisionCache>();
        services.AddScoped<IAccessDecision>(provider => new CachedAccessDecision(
            provider.GetRequiredService<HttpAccessDecision>(),
            provider.GetRequiredService<AccessDecisionCache>()));
        services.AddScoped<IAccessRights>(provider => provider.GetRequiredService<HttpAccessDecision>());
    }
}
