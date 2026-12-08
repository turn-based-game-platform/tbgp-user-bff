using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Platform.Shared.Testing;
using Platform.Shared.Web;

namespace TurnBasedGame.UserBffService.Tests;

/// <summary>
/// A stand-in for the services behind the proxy, on a real port: the Identity Service's <c>GET /players/me</c>, its
/// picker, its avatar read and the closing of one's own account (<c>DELETE /accounts/me</c>), and the Notification
/// Service's hub negotiation, each recording the Authorization header the proxy forwarded and the path it reached.
/// </summary>
public sealed class FakeComponents(WebApplication app) : FakeServer(app)
{
    /// <summary>The Authorization headers of the proxied requests that reached the routes.</summary>
    public ConcurrentQueue<string> ProxiedAuthorizations { get; } = new();

    /// <summary>The paths, with their query, the proxied requests reached.</summary>
    public ConcurrentQueue<string> ProxiedPaths { get; } = new();

    /// <summary>The bytes the avatar read answers with.</summary>
    public static readonly byte[] Avatar = [0x52, 0x49, 0x46, 0x46];

    /// <summary>The caching the avatar read answers with, as the Identity Service does at an avatar's version.</summary>
    public const string AvatarCacheControl = "private, max-age=31536000, immutable";

    public static Task<FakeComponents> StartAsync() => StartAsync(app => new FakeComponents(app));

    public void Reset()
    {
        ProxiedAuthorizations.Clear();
        ProxiedPaths.Clear();
    }

    protected override void MapEndpoints()
    {
        // The services' API documents, which the BFF's own reads: none names an operation — the BFF's document is checked
        // for its own routes here, the services' are proven to merge in the platform's package.
        App.MapGet(OpenApiExtensions.DocumentPath, () => Results.Text(
            """{ "openapi": "3.1.1", "info": { "title": "A service", "version": "1.0.0" }, "paths": { } }""",
            "application/json"));

        App.MapGet("/players/me", (HttpRequest request) =>
        {
            var authorization = request.Headers.Authorization.ToString();
            ProxiedAuthorizations.Enqueue(authorization);
            return Results.Json(new { authorization });
        });

        App.MapGet("/players", (HttpRequest request) =>
        {
            ProxiedAuthorizations.Enqueue(request.Headers.Authorization.ToString());
            ProxiedPaths.Enqueue($"{request.Path}{request.QueryString}");
            return Results.Json(new { items = Array.Empty<object>() });
        });

        App.MapGet("/players/{id:guid}/avatar", (HttpRequest request, HttpResponse response) =>
        {
            ProxiedAuthorizations.Enqueue(request.Headers.Authorization.ToString());
            ProxiedPaths.Enqueue($"{request.Path}{request.QueryString}");
            response.Headers.CacheControl = AvatarCacheControl;
            return Results.Bytes(Avatar, "image/webp");
        });

        App.MapDelete("/accounts/me", (HttpRequest request) =>
        {
            ProxiedAuthorizations.Enqueue(request.Headers.Authorization.ToString());
            ProxiedPaths.Enqueue($"{request.Path}{request.QueryString}");
            return Results.NoContent();
        });

        App.MapPost("/hubs/notifications/negotiate", (HttpRequest request) =>
        {
            ProxiedAuthorizations.Enqueue(request.Headers.Authorization.ToString());
            return Results.Json(new { connectionId = "fake-connection" });
        });
    }
}
