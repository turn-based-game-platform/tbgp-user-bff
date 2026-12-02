using Microsoft.Extensions.Options;
using Platform.Shared.Bff;

namespace TurnBasedGame.UserBffService.Api.Versioning;

/// <summary>
/// The platform version for the player SPA: <c>GET /api/platform/version</c> returns the
/// turn-based-game-platform release version (the product "bundle"), which the SPA shows in its corner. This
/// is NOT the BFF's own build version (that stays at <c>/version</c>) and NOT any single service's version
/// (those are in the admin systems overview). Signed-in players only, like every BFF route by default: an
/// anonymous visitor sees the sign-in or landing screen, not the build.
/// </summary>
public static class PlatformVersionEndpoints
{
    public static IEndpointRouteBuilder MapPlatformReleaseVersionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/platform/version", (IOptions<PlatformReleaseOptions> options) =>
                TypedResults.Ok(new PlatformReleaseDto(options.Value.Version)))
            .WithTags("Version");
        return app;
    }
}

/// <summary>The platform release version served to the player SPA.</summary>
public sealed record PlatformReleaseDto(string PlatformVersion);
