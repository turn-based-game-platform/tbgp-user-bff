using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;
using NSubstitute;
using TurnBasedGame.UserBffService.Api;
using TurnBasedGame.UserBffService.Api.Auth;
using TurnBasedGame.UserBffService.Api.Dashboard;

namespace TurnBasedGame.UserBffService.Tests;

/// <summary>
/// Unit tests for the composite dashboard endpoint. Uses a stub HttpMessageHandler
/// to simulate downstream services, verifying graceful degradation when a service
/// is unavailable.
/// </summary>
[TestFixture]
public sealed class DashboardEndpointsTests
{
    private static UserBffOptions Options => new()
    {
        IdentityUrl = "http://identity",
        ChatUrl = "http://chat",
        GameUrl = "http://game",
        NotificationUrl = "http://notification",
        MediaUrl = "http://media",
        Authority = "http://localhost:5100",
        ClientId = "user-bff",
        ClientSecret = "secret",
        RedirectUri = "http://localhost:5200/signin-oidc"
    };

    [Test]
    public async Task Dashboard_should_degrade_when_a_service_is_down()
    {
        // Identity and Game respond OK; Chat returns 500.
        var handler = new StubHandler(request =>
        {
            if (request.RequestUri!.Host == "chat")
            {
                return new HttpResponseMessage(HttpStatusCode.InternalServerError);
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[]")
            };
        });

        var client = new HttpClient(handler);
        var factory = Substitute.For<IHttpClientFactory>();
        factory.CreateClient("dashboard").Returns(client);

        var tokenService = Substitute.For<ITokenService>();
        tokenService.GetFreshAccessTokenAsync("session-1", Arg.Any<CancellationToken>())
            .Returns("access-token");

        var presence = Substitute.For<IPresenceTracker>();
        presence.CountOnlineAsync(Arg.Any<CancellationToken>()).Returns(3L);
        // One online id so the dashboard resolves online players via identity (host "identity" → 200).
        presence.GetOnlineAsync(Arg.Any<CancellationToken>()).Returns(new List<string> { Guid.NewGuid().ToString() });

        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["Cookie"] = $"{AuthEndpoints.SessionCookieName}=session-1";

        var dto = await DashboardEndpoints.BuildDashboardAsync(
            httpContext, tokenService, presence, factory, Microsoft.Extensions.Options.Options.Create(Options), CancellationToken.None);

        dto.Degraded.Should().BeTrue();
        dto.UnavailableServices.Should().Contain("chat");
        dto.UnavailableServices.Should().NotContain("identity");
        dto.UnavailableServices.Should().NotContain("game");
        dto.OnlineCount.Should().Be(3);
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }
}
