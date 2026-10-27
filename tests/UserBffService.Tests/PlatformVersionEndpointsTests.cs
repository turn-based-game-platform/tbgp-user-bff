using TurnBasedGame.UserBffService.Api;
using TurnBasedGame.UserBffService.Api.Versioning;

namespace TurnBasedGame.UserBffService.Tests;

/// <summary>
/// Unit test for the public platform-version endpoint logic: it reports the configured platform
/// release version (the product bundle), independent of the BFF's own build version.
/// </summary>
[TestFixture]
public sealed class PlatformVersionEndpointsTests
{
    [Test]
    public void BuildPlatformVersion_returns_the_configured_platform_version()
    {
        var dto = PlatformVersionEndpoints.BuildPlatformVersion(new PlatformOptions { Version = "0.2.0" });

        dto.PlatformVersion.Should().Be("0.2.0");
    }
}
