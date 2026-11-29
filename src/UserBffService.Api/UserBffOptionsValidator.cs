using Microsoft.Extensions.Options;

namespace TurnBasedGame.UserBffService.Api;

/// <summary>
/// Checks the addresses of the services behind the proxy: a missing or invalid one stops the start, and the error names
/// its key. They are reached inside the deployment's network, over whatever it uses.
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
            (nameof(UserBffOptions.NotificationUrl), options.NotificationUrl)
        };

        foreach (var (key, _) in addresses.Where(address => !IsHttpAddress(address.Value)))
        {
            yield return $"{Section}:{key} must be an absolute http(s) address.";
        }
    }

    private static bool IsHttpAddress(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var url)
        && (url.Scheme == Uri.UriSchemeHttp || url.Scheme == Uri.UriSchemeHttps);
}
