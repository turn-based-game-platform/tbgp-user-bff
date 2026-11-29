using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Transforms;

namespace TurnBasedGame.UserBffService.Api.Proxy;

/// <summary>
/// Builds YARP route/cluster configuration for the User BFF. Routes proxy to the
/// Identity/Chat/Game services and the Notification SignalR hub; nothing reaches the
/// object storage — an avatar is read through the Identity Service at <c>/avatars/{id}</c>.
/// The platform's BFF package attaches the session's access token to every proxied request.
/// </summary>
public static class ProxyConfig
{
    /// <summary>
    /// The largest body of an avatar's upload, in bytes: the Identity Service's own limit of that route — the largest
    /// picture (512 KB) and room for its form — so the BFF lets through what the service takes. Every other route keeps
    /// the platform's default.
    /// </summary>
    public const long AvatarUploadBytes = 528 * 1024;

    public static (IReadOnlyList<RouteConfig> Routes, IReadOnlyList<ClusterConfig> Clusters) Build(UserBffOptions options)
    {
        var routes = new List<RouteConfig>
        {
            Route("identity", "/api/players/{**catch-all}", "identity", stripPrefix: "/api"),
            // The caller's own account — closing it — apart from the player: the Identity Service's /accounts.
            Route("identity", "/api/accounts/{**catch-all}", "identity-accounts", stripPrefix: "/api"),
            // An avatar's upload is the one body past the platform's default: the literal path outranks the catch-all.
            new RouteConfig
            {
                RouteId = "identity-avatar-upload",
                ClusterId = "identity",
                Match = new RouteMatch { Path = "/api/players/me/avatar", Methods = [HttpMethods.Put] },
                MaxRequestBodySize = AvatarUploadBytes
            }.WithTransformPathRemovePrefix("/api"),
            Route("chat", "/api/conversations/{**catch-all}", "chat-conversations", stripPrefix: "/api"),
            Route("chat", "/api/invites/{**catch-all}", "chat-invites", stripPrefix: "/api"),
            Route("game", "/api/sessions/{**catch-all}", "game", stripPrefix: "/api"),
            // The whole hub path: a SignalR client negotiates (/hubs/notifications/negotiate) before it connects.
            Route("notification", "/hubs/notifications/{**catch-all}", "notification"),
            // An <img> sends the session cookie but no header of its own: the avatar's read lives outside /api (no
            // X-CSRF, a limit of its own instead of the API's), still needs a session, and only reads.
            new RouteConfig
            {
                RouteId = "avatars",
                ClusterId = "identity",
                Match = new RouteMatch { Path = "/avatars/{id:guid}", Methods = [HttpMethods.Get] },
                RateLimiterPolicy = AvatarReads.PolicyName
            }.WithTransformPathRouteValues(new PathString("/players/{id}/avatar"))
        };

        var clusters = new List<ClusterConfig>
        {
            Cluster("identity", options.IdentityUrl),
            Cluster("chat", options.ChatUrl),
            Cluster("game", options.GameUrl),
            Cluster("notification", options.NotificationUrl)
        };

        return (routes, clusters);
    }

    private static RouteConfig Route(string clusterId, string path, string routeId, string? stripPrefix = null)
    {
        var route = new RouteConfig
        {
            RouteId = routeId,
            ClusterId = clusterId,
            Match = new RouteMatch { Path = path }
        };

        return stripPrefix is null
            ? route
            : route.WithTransformPathRemovePrefix(stripPrefix);
    }

    private static ClusterConfig Cluster(string id, string destination) => new()
    {
        ClusterId = id,
        Destinations = new Dictionary<string, DestinationConfig>
        {
            [id] = new() { Address = destination }
        }
    };
}
