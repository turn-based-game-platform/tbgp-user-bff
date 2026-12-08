using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using Platform.Shared.Kernel.Abstractions;
using Platform.Shared.Web;

namespace TurnBasedGame.UserBffService.Api.Proxy;

/// <summary>
/// The limit of avatar reads. The avatar's route lives outside <c>/api</c>, so the API's limits do not count it: it gets
/// a budget of its own per player, as large as the API's reads (<c>RateLimiting:ReadPermitLimit</c> per
/// <c>RateLimiting:ReadWindowSeconds</c>). A browser keeps an avatar for good, so only a script comes near it.
/// </summary>
public static class AvatarReads
{
    public const string PolicyName = "avatars";

    public static IServiceCollection AddAvatarReadLimit(this IServiceCollection services)
    {
        services.AddOptions<RateLimiterOptions>().Configure<IOptions<RateLimitingOptions>>((options, settings) =>
            options.AddPolicy(PolicyName, context => RateLimitPartition.GetFixedWindowLimiter(
                "avatar:" + TokenSubject.Of(context.User),
                _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = settings.Value.ReadPermitLimit,
                    Window = TimeSpan.FromSeconds(settings.Value.ReadWindowSeconds),
                    QueueLimit = 0
                })));

        return services;
    }
}
