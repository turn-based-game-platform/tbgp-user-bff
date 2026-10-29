using Yarp.ReverseProxy.Configuration;
using Yarp.ReverseProxy.Transforms;

namespace TurnBasedGame.UserBffService.Api.Proxy;

/// <summary>
/// Builds YARP route/cluster configuration for the User BFF (spec §6.2). Routes
/// proxy to the Identity/Chat/Game services and the Notification SignalR hub; the
/// /media route proxies to MinIO with the /media prefix stripped (spec §6.2). The
/// Bearer access token is attached downstream by the
/// <see cref="TokenPropagationTransform"/>.
/// </summary>
public static class ProxyConfig
{
    public static (IReadOnlyList<RouteConfig> Routes, IReadOnlyList<ClusterConfig> Clusters) Build(UserBffOptions options)
    {
        var routes = new List<RouteConfig>
        {
            Route("identity", "/api/players/{**catch-all}", "identity", stripPrefix: "/api"),
            Route("chat", "/api/conversations/{**catch-all}", "chat-conversations", stripPrefix: "/api"),
            Route("chat", "/api/invites/{**catch-all}", "chat-invites", stripPrefix: "/api"),
            Route("game", "/api/sessions/{**catch-all}", "game", stripPrefix: "/api"),
            // The whole hub path: a SignalR client negotiates (/hubs/notifications/negotiate) before it connects.
            Route("notification", "/hubs/notifications/{**catch-all}", "notification"),
            // Media passthrough: strip the /media prefix (spec §6.2).
            Route("media", "/media/{**catch-all}", "media", stripPrefix: "/media")
        };

        var clusters = new List<ClusterConfig>
        {
            Cluster("identity", options.IdentityUrl),
            Cluster("chat", options.ChatUrl),
            Cluster("game", options.GameUrl),
            Cluster("notification", options.NotificationUrl),
            Cluster("media", options.MediaUrl)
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
