using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Platform.Shared.Testing;

namespace TurnBasedGame.UserBffService.Tests;

/// <summary>
/// The committed settings hold only the BFF's behaviour: the services behind it, the identity provider, its own public
/// address, its client secret, Redis, Seq and what it shows a developer (<c>Diagnostics</c>: the API document, an error's
/// stack) are the deployment's environment, which comes from its environment file, and the platform's version is the
/// release's, which its compose file gives.
/// </summary>
[TestFixture]
public sealed class SettingsTests
{
    [Test]
    public void TheCommittedSettings_ShouldHoldOnlyTheBffsBehaviour()
    {
        var settings = Path.Combine(TestContext.CurrentContext.TestDirectory, "appsettings.json");

        SettingsChecks.EnvironmentKeysIn(
                settings,
                "Logging",
                "AllowedHosts",
                "Messaging",
                "RateLimiting",
                "Bff:ClientId",
                "Bff:SessionSlidingExpiration",
                "Bff:RefreshWindow",
                "Serilog:WriteTo:Console")
            .ShouldBeNone();
    }

    [Test]
    public void OpenIddictsLines_ShouldStartAtWarning()
    {
        // OpenIddict's client writes a line at Information for every request of a sign-in or a refresh — the request it
        // sent with its parameters, the answer it read; the BFF's own lines tell a sign-in, so OpenIddict's categories
        // start at Warning.
        var settings = new ConfigurationBuilder()
            .AddJsonFile(Path.Combine(TestContext.CurrentContext.TestDirectory, "appsettings.json")).Build();
        using var logging = LoggerFactory.Create(builder => builder.AddConfiguration(settings.GetSection("Logging")).AddFakeLogging());

        logging.CreateLogger("OpenIddict.Client.OpenIddictClientDispatcher").IsEnabled(LogLevel.Information).Should().BeFalse();
    }
}
