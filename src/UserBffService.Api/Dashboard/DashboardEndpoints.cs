using System.Net.Http.Headers;
using Microsoft.Extensions.Options;
using TurnBasedGame.UserBffService.Api.Auth;
using TurnBasedGame.UserBffService.Api.Players;

namespace TurnBasedGame.UserBffService.Api.Dashboard;

/// <summary>
/// Composite dashboard endpoint: parallel calls for online players (presence ids resolved
/// via identity), Chat (/conversations) and Game (/sessions/mine), merged into a single
/// payload. Uses timeout + fallback — a failing downstream service degrades gracefully
/// instead of failing the whole dashboard (blueprint §16.3).
/// </summary>
public static class DashboardEndpoints
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    public static IEndpointRouteBuilder MapDashboardEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/dashboard", GetDashboard).RequireAuthorization();
        return app;
    }

    private static async Task<IResult> GetDashboard(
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

        var bff = options.Value;
        var onlineTask = OnlinePlayersEndpoints.ResolveOnlinePlayersAsync(presence, client, bff.IdentityUrl, ct);
        var conversationsTask = GetJsonAsync(client, $"{bff.ChatUrl}/conversations", ct);
        var sessionsTask = GetJsonAsync(client, $"{bff.GameUrl}/sessions/mine", ct);

        await Task.WhenAll(onlineTask, conversationsTask, sessionsTask);

        var onlineCount = await presence.CountOnlineAsync(ct);

        var unavailable = new List<string>();
        if (onlineTask.Result is null)
        {
            unavailable.Add("identity");
        }

        if (conversationsTask.Result is null)
        {
            unavailable.Add("chat");
        }

        if (sessionsTask.Result is null)
        {
            unavailable.Add("game");
        }

        var dto = new DashboardDto(
            onlineTask.Result,
            conversationsTask.Result,
            sessionsTask.Result,
            OnlineCount: onlineCount,
            Degraded: unavailable.Count > 0,
            UnavailableServices: unavailable);

        return Results.Ok(dto);
    }

    /// <summary>
    /// Test seam: exposes the dashboard aggregation logic for unit tests.
    /// </summary>
    public static async Task<DashboardDto> BuildDashboardAsync(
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
            throw new InvalidOperationException("No session cookie.");
        }

        var accessToken = await tokenService.GetFreshAccessTokenAsync(sessionId, ct)
            ?? throw new InvalidOperationException("No access token.");

        var client = httpClientFactory.CreateClient("dashboard");
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);

        var bff = options.Value;
        var onlineTask = OnlinePlayersEndpoints.ResolveOnlinePlayersAsync(presence, client, bff.IdentityUrl, ct);
        var conversationsTask = GetJsonAsync(client, $"{bff.ChatUrl}/conversations", ct);
        var sessionsTask = GetJsonAsync(client, $"{bff.GameUrl}/sessions/mine", ct);

        await Task.WhenAll(onlineTask, conversationsTask, sessionsTask);

        var onlineCount = await presence.CountOnlineAsync(ct);

        var unavailable = new List<string>();
        if (onlineTask.Result is null)
        {
            unavailable.Add("identity");
        }

        if (conversationsTask.Result is null)
        {
            unavailable.Add("chat");
        }

        if (sessionsTask.Result is null)
        {
            unavailable.Add("game");
        }

        return new DashboardDto(
            onlineTask.Result,
            conversationsTask.Result,
            sessionsTask.Result,
            OnlineCount: onlineCount,
            Degraded: unavailable.Count > 0,
            UnavailableServices: unavailable);
    }

    private static async Task<object?> GetJsonAsync(HttpClient client, string url, CancellationToken ct)
    {
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(Timeout);

            var response = await client.GetAsync(url, cts.Token);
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
