using Microsoft.Extensions.Options;
using Platform.Shared.Bff;

namespace TurnBasedGame.UserBffService.Api.Versioning;

/// <summary>
/// The platform version for the player app: <c>GET /api/platform/version</c> returns the platform's release version
/// (the bundle of every component released together), for the app to show — not this BFF's own build version (that
/// stays at <c>/version</c>), nor a single service's (those are in the admin app's systems overview). Signed-in players
/// only, like every route here: an anonymous visitor learns nothing of the build.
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
