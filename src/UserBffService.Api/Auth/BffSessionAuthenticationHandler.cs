using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;

namespace TurnBasedGame.UserBffService.Api.Auth;

/// <summary>
/// The BFF's own authentication scheme and the default one: the secret in the session cookie finds a server-side
/// session in Redis (<see cref="SessionSecret"/>), and a live session becomes the request's principal (subject = the player id). No cookie or no
/// session → no result, so the default authorization policy answers 401 before any endpoint or proxy route
/// runs. A failing session store is not swallowed: it surfaces through the platform error middleware as a
/// typed error. The loaded session rides on the request (<see cref="BffSessionHttpContextExtensions"/>), so
/// the proxy does not read it from Redis a second time.
/// </summary>
public sealed class BffSessionAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    ISessionStore sessionStore)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    public const string SchemeName = "BffSession";

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var secret = Request.Cookies[AuthEndpoints.SessionCookieName];
        if (string.IsNullOrEmpty(secret))
        {
            return AuthenticateResult.NoResult();
        }

        var session = await sessionStore.GetAsync(SessionSecret.StoreKeyOf(secret), Context.RequestAborted);
        if (session is null)
        {
            return AuthenticateResult.NoResult();
        }

        Context.SetBffSession(session);

        var identity = new ClaimsIdentity(
            [new Claim(OpenIddictConstants.Claims.Subject, session.UserId)],
            SchemeName,
            OpenIddictConstants.Claims.Subject,
            OpenIddictConstants.Claims.Role);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }
}
