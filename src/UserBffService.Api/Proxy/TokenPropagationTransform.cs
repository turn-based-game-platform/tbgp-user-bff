using TurnBasedGame.UserBffService.Api.Auth;
using Yarp.ReverseProxy.Transforms;

namespace TurnBasedGame.UserBffService.Api.Proxy;

/// <summary>
/// YARP transform that attaches the Bearer access token (from the Redis session)
/// to downstream requests. The session id is read from the HttpOnly cookie; the
/// token is resolved (and silently refreshed if near expiry) via
/// <see cref="TokenService.GetFreshAccessTokenAsync"/>.
/// </summary>
public sealed class TokenPropagationTransform(ITokenService tokenService) : RequestTransform
{
    public override async ValueTask ApplyAsync(RequestTransformContext context)
    {
        var sessionId = context.HttpContext.Request.Cookies[AuthEndpoints.SessionCookieName];
        if (sessionId is null)
        {
            return;
        }

        var accessToken = await tokenService.GetFreshAccessTokenAsync(
            sessionId, context.HttpContext.RequestAborted);

        if (accessToken is not null)
        {
            context.ProxyRequest.Headers.Authorization = new("Bearer", accessToken);
        }
    }
}
