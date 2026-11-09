using Microsoft.Extensions.Options;

namespace TurnBasedGame.UserBffService.Api;

/// <summary>
/// Strongly-typed BFF configuration (downstream service addresses, auth, session).
/// Read from the "Bff" configuration section — no hardcoded URLs in code.
/// </summary>
public sealed class UserBffOptions
{
    public const string SectionName = "Bff";

    public required string IdentityUrl { get; init; }
    public required string ChatUrl { get; init; }
    public required string GameUrl { get; init; }
    public required string NotificationUrl { get; init; }
    public required string MediaUrl { get; init; }

    public required string Authority { get; init; }
    public required string ClientId { get; init; }
    public required string ClientSecret { get; init; }
    public required string RedirectUri { get; init; }

    /// <summary>Sliding expiration for the Redis session.</summary>
    public TimeSpan SessionSlidingExpiration { get; init; } = TimeSpan.FromHours(1);

    /// <summary>Refresh the access token when it is within this window of expiry.</summary>
    public TimeSpan RefreshWindow { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>
    /// Reads the section and stops the start on a missing or invalid value, naming its key. Checked here and not at
    /// host start: the proxy routes and the OpenIddict registration are built from these values while services are
    /// being registered.
    /// </summary>
    public static UserBffOptions Read(IConfiguration configuration)
    {
        var options = configuration.GetSection(SectionName).Get<UserBffOptions>();
        List<string> failures = options is null ? [$"The {SectionName} section is required."] : [.. FailuresOf(options)];

        return failures.Count == 0
            ? options!
            : throw new OptionsValidationException(SectionName, typeof(UserBffOptions), failures);
    }

    private static IEnumerable<string> FailuresOf(UserBffOptions options)
    {
        var addresses = new (string Key, string? Value)[]
        {
            (nameof(IdentityUrl), options.IdentityUrl),
            (nameof(ChatUrl), options.ChatUrl),
            (nameof(GameUrl), options.GameUrl),
            (nameof(NotificationUrl), options.NotificationUrl),
            (nameof(MediaUrl), options.MediaUrl),
            (nameof(Authority), options.Authority),
            (nameof(RedirectUri), options.RedirectUri)
        };

        foreach (var (key, _) in addresses.Where(address => !IsHttpAddress(address.Value)))
        {
            yield return $"{SectionName}:{key} must be an absolute http(s) address.";
        }

        if (string.IsNullOrWhiteSpace(options.ClientId))
        {
            yield return $"{SectionName}:{nameof(ClientId)} is required.";
        }

        if (string.IsNullOrWhiteSpace(options.ClientSecret))
        {
            yield return $"{SectionName}:{nameof(ClientSecret)} is required.";
        }

        if (options.SessionSlidingExpiration <= TimeSpan.Zero)
        {
            yield return $"{SectionName}:{nameof(SessionSlidingExpiration)} must be positive.";
        }

        if (options.RefreshWindow < TimeSpan.Zero)
        {
            yield return $"{SectionName}:{nameof(RefreshWindow)} must not be negative.";
        }
    }

    private static bool IsHttpAddress(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var url)
        && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps);
}
