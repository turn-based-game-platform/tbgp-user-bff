using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;

namespace TurnBasedGame.UserBffService.Tests;

/// <summary>
/// A deployment without its environment file does not start, in Production as anywhere: the file is read when it exists,
/// and the first key the settings' check then misses stops the start, named — the BFF never runs on its committed
/// settings alone.
/// </summary>
[TestFixture]
public sealed class EnvironmentFileTests
{
    [Test]
    public void Production_WithoutTheEnvironmentFile_ShouldNotStart_NamingAMissingKey()
    {
        using var factory = new WebApplicationFactory<Program>()
            .WithWebHostBuilder(builder => builder.UseEnvironment(Microsoft.Extensions.Hosting.Environments.Production));

        var start = () => factory.CreateClient();

        start.Should().Throw<Exception>().Which.ToString().Should().Contain("ConnectionStrings:redis is required");
    }
}
