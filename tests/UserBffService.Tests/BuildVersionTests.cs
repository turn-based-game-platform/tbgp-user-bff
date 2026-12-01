using System.Reflection;
using Platform.Shared.Web;

namespace TurnBasedGame.UserBffService.Tests;

/// <summary>
/// The build stamps the commit it was built from into the BFF's informational version (<c>&lt;version&gt;+&lt;commit&gt;</c>),
/// which <c>GET /version</c> reports: the SDK reads it from the repository, an image's build passes it. Read from the
/// assembly itself — a test host's <c>/version</c> describes the test runner.
/// </summary>
[TestFixture]
public sealed class BuildVersionTests
{
    [Test]
    public void TheBuild_ShouldStampTheCommitItWasBuiltFrom()
    {
        var informational = typeof(Program).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

        VersionExtensions.ParseInformationalVersion(informational).Commit
            .Should().MatchRegex("^[0-9a-f]{40}$", "the informational version {0} carries it", informational);
    }
}
