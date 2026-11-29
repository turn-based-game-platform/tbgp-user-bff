using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace TurnBasedGame.UserBffService.Tests;

/// <summary>
/// A stand-in for the services behind the proxy, on a real port: the Identity Service's <c>GET /players/me</c>, its
/// picker, its avatar read and the closing of one's own account (<c>DELETE /accounts/me</c>), and the Notification
/// Service's hub negotiation, each recording the Authorization header the proxy forwarded and the path it reached.
/// </summary>
public sealed class FakeComponents : IAsyncDisposable
{
    private readonly WebApplication _app;

    private FakeComponents(WebApplication app) => _app = app;

    /// <summary>The server's base address, e.g. <c>http://127.0.0.1:51234/</c>.</summary>
    public Uri BaseAddress { get; private set; } = null!;

    /// <summary>The Authorization headers of the proxied requests that reached the routes.</summary>
    public ConcurrentQueue<string> ProxiedAuthorizations { get; } = new();

    /// <summary>The paths, with their query, the proxied requests reached.</summary>
    public ConcurrentQueue<string> ProxiedPaths { get; } = new();

    /// <summary>The bytes the avatar read answers with.</summary>
    public static readonly byte[] Avatar = [0x52, 0x49, 0x46, 0x46];

    /// <summary>The caching the avatar read answers with, as the Identity Service does at an avatar's version.</summary>
    public const string AvatarCacheControl = "private, max-age=31536000, immutable";

    public static async Task<FakeComponents> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.WebHost.UseUrls("http://127.0.0.1:0");

        var app = builder.Build();
        var server = new FakeComponents(app);
        server.MapEndpoints();

        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features
            .GetRequiredFeature<IServerAddressesFeature>().Addresses.Single();
        server.BaseAddress = new Uri(address + "/");
        return server;
    }

    public void Reset()
    {
        ProxiedAuthorizations.Clear();
        ProxiedPaths.Clear();
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();

    private void MapEndpoints()
    {
        _app.MapGet("/players/me", (HttpRequest request) =>
        {
            var authorization = request.Headers.Authorization.ToString();
            ProxiedAuthorizations.Enqueue(authorization);
            return Results.Json(new { authorization });
        });

        _app.MapGet("/players", (HttpRequest request) =>
        {
            ProxiedAuthorizations.Enqueue(request.Headers.Authorization.ToString());
            ProxiedPaths.Enqueue($"{request.Path}{request.QueryString}");
            return Results.Json(new { items = Array.Empty<object>() });
        });

        _app.MapGet("/players/{id:guid}/avatar", (HttpRequest request, HttpResponse response) =>
        {
            ProxiedAuthorizations.Enqueue(request.Headers.Authorization.ToString());
            ProxiedPaths.Enqueue($"{request.Path}{request.QueryString}");
            response.Headers.CacheControl = AvatarCacheControl;
            return Results.Bytes(Avatar, "image/webp");
        });

        _app.MapDelete("/accounts/me", (HttpRequest request) =>
        {
            ProxiedAuthorizations.Enqueue(request.Headers.Authorization.ToString());
            ProxiedPaths.Enqueue($"{request.Path}{request.QueryString}");
            return Results.NoContent();
        });

        _app.MapPost("/hubs/notifications/negotiate", (HttpRequest request) =>
        {
            ProxiedAuthorizations.Enqueue(request.Headers.Authorization.ToString());
            return Results.Json(new { connectionId = "fake-connection" });
        });
    }
}
