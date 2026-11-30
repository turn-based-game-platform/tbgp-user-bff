namespace TurnBasedGame.UserBffService.Api;

/// <summary>
/// The addresses of the services behind the proxy, inside the deployment's network — the <c>Bff</c> section, whose sign-in
/// and session keys the platform's BFF package reads itself; checked at start by <see cref="UserBffOptionsValidator"/>.
/// </summary>
public sealed class UserBffOptions
{
    public const string SectionName = "Bff";

    public required string IdentityUrl { get; init; }
    public required string ChatUrl { get; init; }
    public required string GameUrl { get; init; }
    public required string NotificationUrl { get; init; }
}
