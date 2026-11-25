using FluentAssertions;
using Microsoft.AspNetCore.Http;
using NUnit.Framework;
using TurnBasedGame.UserBffService.Api;
using TurnBasedGame.UserBffService.Api.Proxy;
using Yarp.ReverseProxy.Configuration;

namespace TurnBasedGame.UserBffService.Tests;

/// <summary>
/// The one route that takes a body past the platform's default declares its own limit, and only it: an avatar's
/// upload, which the Identity Service takes up to its own limit. Kestrel enforces the value the proxy hands it for the
/// route; the test host is no Kestrel, so this reads what each route declares.
/// </summary>
[TestFixture]
public sealed class RequestBodyLimitTests
{
    private static readonly IReadOnlyList<RouteConfig> Routes = ProxyConfig.Build(new UserBffOptions
    {
        IdentityUrl = "http://identity",
        ChatUrl = "http://chat",
        GameUrl = "http://game",
        NotificationUrl = "http://notification",
        Authority = "http://identity",
        ClientId = "user-bff",
        ClientSecret = "secret",
        RedirectUri = "http://localhost/signin-oidc"
    }).Routes;

    [Test]
    public void AvatarUpload_ShouldTakeTheLargestPictureAndItsForm()
    {
        var upload = Routes.Should().ContainSingle(r => r.Match.Path == "/api/players/me/avatar").Which;

        upload.MaxRequestBodySize.Should().Be(ProxyConfig.AvatarUploadBytes);
        upload.Match.Methods.Should().BeEquivalentTo([HttpMethods.Put]);
    }

    [Test]
    public void EveryOtherRoute_ShouldKeepThePlatformsDefault() =>
        Routes.Where(r => r.MaxRequestBodySize is not null).Select(r => r.Match.Path)
            .Should().BeEquivalentTo(["/api/players/me/avatar"]);
}
