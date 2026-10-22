using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using NSubstitute;
using TurnBasedGame.UserBffService.Api;
using TurnBasedGame.UserBffService.Api.Auth;
using TurnBasedGame.UserBffService.Api.Proxy;
using Yarp.ReverseProxy.Transforms;

namespace TurnBasedGame.UserBffService.Tests;

/// <summary>
/// Unit tests for the Bearer token propagation transform. Uses a fake TokenService
/// (no real OAuth) to verify the Authorization header is attached from the session.
/// </summary>
[TestFixture]
public sealed class TokenPropagationTransformTests
{
    private static UserBffOptions Options => new()
    {
        IdentityUrl = "http://localhost:5100",
        ChatUrl = "http://localhost:5101",
        GameUrl = "http://localhost:5102",
        NotificationUrl = "http://localhost:5103",
        MediaUrl = "http://localhost:9000",
        Authority = "http://localhost:5100",
        ClientId = "user-bff",
        ClientSecret = "secret",
        RedirectUri = "http://localhost:5200/signin-oidc"
    };

    [Test]
    public async Task ApplyAsync_should_attach_bearer_token()
    {
        var tokenService = Substitute.For<ITokenService>();
        tokenService.GetFreshAccessTokenAsync("session-1", Arg.Any<CancellationToken>())
            .Returns("fresh-access-token");

        var transform = new TokenPropagationTransform(tokenService);

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["Cookie"] = $"{AuthEndpoints.SessionCookieName}=session-1";

        var context = new RequestTransformContext
        {
            HttpContext = httpContext,
            ProxyRequest = new HttpRequestMessage()
        };

        await transform.ApplyAsync(context);

        context.ProxyRequest.Headers.Authorization.Should().NotBeNull();
        context.ProxyRequest.Headers.Authorization!.Scheme.Should().Be("Bearer");
        context.ProxyRequest.Headers.Authorization.Parameter.Should().Be("fresh-access-token");
    }

    [Test]
    public async Task ApplyAsync_without_cookie_should_not_attach_header()
    {
        var tokenService = Substitute.For<ITokenService>();

        var transform = new TokenPropagationTransform(tokenService);

        var httpContext = new DefaultHttpContext();
        var context = new RequestTransformContext
        {
            HttpContext = httpContext,
            ProxyRequest = new HttpRequestMessage()
        };

        await transform.ApplyAsync(context);

        context.ProxyRequest.Headers.Authorization.Should().BeNull();
    }
}
