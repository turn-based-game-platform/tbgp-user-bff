using Microsoft.Extensions.Options;

namespace TurnBasedGame.UserBffService.Api.Versioning;

/// <summary>
/// Public platform-version endpoint for the player SPA: <c>GET /api/platform/version</c> returns the
/// turn-based-game-platform release version (the product "bundle"), which the SPA shows in its corner.
/// This is NOT the BFF's own build version (that stays at <c>/version</c>) and NOT any single service's
/// version (those are in the admin matrix at <c>/api/admin/version</c>). Anonymous: the platform
/// version is public operational metadata, shown before sign-in too.
/// </summary>
public static class PlatformVersionEndpoints
{
    public static IEndpointRouteBuilder MapPlatformReleaseVersionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/platform/version", (IOptions<PlatformOptions> options) =>
                Results.Ok(BuildPlatformVersion(options.Value)))
            .AllowAnonymous()
            .WithTags("Version");
        return app;
    }

    /// <summary>Builds the response from the configured platform version (unit-testable).</summary>
    public static PlatformReleaseDto BuildPlatformVersion(PlatformOptions options)
        => new(options.Version);
}

/// <summary>The platform release version served to the player SPA.</summary>
public sealed record PlatformReleaseDto(string PlatformVersion);
