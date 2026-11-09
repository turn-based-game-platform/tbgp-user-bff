using Microsoft.Extensions.Options;

namespace TurnBasedGame.UserBffService.Api;

/// <summary>
/// Checks the <c>Bff</c> section: a missing or invalid value stops the start, and the error names its key.
/// </summary>
public sealed class UserBffOptionsValidator : IValidateOptions<UserBffOptions>
{
    private const string Section = UserBffOptions.SectionName;

    public ValidateOptionsResult Validate(string? name, UserBffOptions options)
    {
        List<string> failures = [.. FailuresOf(options)];
        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static IEnumerable<string> FailuresOf(UserBffOptions options)
    {
        var addresses = new (string Key, string? Value)[]
        {
            (nameof(UserBffOptions.IdentityUrl), options.IdentityUrl),
            (nameof(UserBffOptions.ChatUrl), options.ChatUrl),
            (nameof(UserBffOptions.GameUrl), options.GameUrl),
            (nameof(UserBffOptions.NotificationUrl), options.NotificationUrl),
            (nameof(UserBffOptions.MediaUrl), options.MediaUrl),
            (nameof(UserBffOptions.Authority), options.Authority),
            (nameof(UserBffOptions.RedirectUri), options.RedirectUri)
        };

        foreach (var (key, _) in addresses.Where(address => !IsHttpAddress(address.Value)))
        {
            yield return $"{Section}:{key} must be an absolute http(s) address.";
        }

        if (string.IsNullOrWhiteSpace(options.ClientId))
        {
            yield return $"{Section}:{nameof(UserBffOptions.ClientId)} is required.";
        }

        if (string.IsNullOrWhiteSpace(options.ClientSecret))
        {
            yield return $"{Section}:{nameof(UserBffOptions.ClientSecret)} is required.";
        }

        if (options.SessionSlidingExpiration <= TimeSpan.Zero)
        {
            yield return $"{Section}:{nameof(UserBffOptions.SessionSlidingExpiration)} must be positive.";
        }

        if (options.RefreshWindow < TimeSpan.Zero)
        {
            yield return $"{Section}:{nameof(UserBffOptions.RefreshWindow)} must not be negative.";
        }
    }

    private static bool IsHttpAddress(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var url)
        && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps);
}
