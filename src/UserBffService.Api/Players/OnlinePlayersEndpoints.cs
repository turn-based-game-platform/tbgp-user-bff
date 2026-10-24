using System.Net.Http.Headers;
using Microsoft.Extensions.Options;
using TurnBasedGame.UserBffService.Api.Auth;

namespace TurnBasedGame.UserBffService.Api.Players;

/// <summary>
/// The online-players list. The BFF owns presence (it sees login + every authenticated
/// request), so it holds the online ids; it resolves them to displayable profiles via
/// identity's <c>/players/by-ids</c>. This first-party route is more specific than the
/// YARP <c>/api/players/{**catch-all}</c>, so it wins — identity has no "online" stub.
/// </summary>
public static class OnlinePlayersEndpoints
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    public static IEndpointRouteBuilder MapOnlinePlayersEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/players/online", GetOnlinePlayers).RequireAuthorization();
        return app;
    }

    private static async Task<IResult> GetOnlinePlayers(
        HttpContext httpContext,
        ITokenService tokenService,
        IPresenceTracker presence,
        IHttpClientFactory httpClientFactory,
        IOptions<UserBffOptions> options,
        CancellationToken ct)
    {
        var sessionId = httpContext.Request.Cookies[AuthEndpoints.SessionCookieName];
        if (sessionId is null)
        {
            return Results.Unauthorized();
        }

        var accessToken = await tokenService.GetFreshAccessTokenAsync(sessionId, ct);
        if (accessToken is null)
        {
            return Results.Unauthorized();
        }

        var client = httpClientFactory.CreateClient("dashboard");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        var players = await ResolveOnlinePlayersAsync(presence, client, options.Value.IdentityUrl, ct);
        return Results.Ok(players ?? Array.Empty<object>());
    }

    /// <summary>
    /// Online ids (from the presence set) resolved to profiles via identity. Returns an empty
    /// array when nobody is online (no downstream call), or <c>null</c> when identity is
    /// unavailable so the caller (e.g. the dashboard) can degrade gracefully.
    /// </summary>
    public static async Task<object?> ResolveOnlinePlayersAsync(
        IPresenceTracker presence, HttpClient client, string identityUrl, CancellationToken ct)
    {
        var onlineIds = await presence.GetOnlineAsync(ct);
        if (onlineIds.Count == 0)
        {
            return Array.Empty<object>();
        }

        var query = string.Join("&", onlineIds.Select(id => $"userIds={Uri.EscapeDataString(id)}"));

        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Timeout);

            var response = await client.GetAsync($"{identityUrl}/players/by-ids?{query}", cts.Token);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            return await response.Content.ReadFromJsonAsync<object>(cancellationToken: cts.Token);
        }
        catch (Exception)
        {
            return null;
        }
    }
}
