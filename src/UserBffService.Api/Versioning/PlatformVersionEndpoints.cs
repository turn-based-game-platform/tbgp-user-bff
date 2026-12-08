using Microsoft.AspNetCore.Http.HttpResults;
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
    /// <summary>The tag of the platform's release in the API document.</summary>
    public const string Tag = "Release";

    public static IEndpointRouteBuilder MapPlatformReleaseVersionEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/platform/version", GetPlatformRelease)
            .WithName(nameof(GetPlatformRelease))
            .WithTags(Tag);
        return app;
    }

    /// <summary>Read the platform's release the app runs on</summary>
    internal static Ok<PlatformReleaseDto> GetPlatformRelease(IOptions<PlatformReleaseOptions> options) =>
        TypedResults.Ok(new PlatformReleaseDto(options.Value.Version));
}

/// <summary>The platform's release the player app runs on.</summary>
/// <param name="PlatformVersion">The release's version (<c>0.4.5</c>), the same for every component shipped with it.</param>
public sealed record PlatformReleaseDto(string PlatformVersion);
