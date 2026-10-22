using Microsoft.Extensions.Options;
using Platform.Shared.Caching;
using StackExchange.Redis;

namespace TurnBasedGame.UserBffService.Api.Auth;

/// <summary>
/// Redis sorted-set presence tracker. One key (<c>presence:online</c>) holds each
/// player's id with the last-seen time (unix ms) as the score. A player is online when
/// last seen within <see cref="UserBffOptions.PresenceWindow"/>; count/list/is-online are
/// all O(log N) score-range queries. The heartbeat is refreshed on login and on every
/// authenticated request, and entries expire by the window — no explicit "went offline"
/// signal, which also dedups multiple devices (one id = one member).
/// </summary>
public sealed class PresenceTracker(
    IConnectionMultiplexer redis,
    IOptions<UserBffOptions> options) : IPresenceTracker
{
    // Built via CacheKey.Of (colon-joined, no product root) -> "presence:online".
    private static readonly string Key = CacheKey.Of("presence", "online");

    private IDatabase Db => redis.GetDatabase();

    public Task SetOnlineAsync(string userId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return Task.CompletedTask;
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        return Db.SortedSetAddAsync(Key, userId, now);
    }

    public async Task<bool> IsOnlineAsync(string userId, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(userId))
        {
            return false;
        }

        var score = await Db.SortedSetScoreAsync(Key, userId);
        return score is not null && score.Value >= Cutoff();
    }

    public async Task<long> CountOnlineAsync(CancellationToken ct = default)
    {
        await PruneAsync();
        return await Db.SortedSetLengthAsync(Key, Cutoff(), double.PositiveInfinity);
    }

    public async Task<IReadOnlyList<string>> GetOnlineAsync(CancellationToken ct = default)
    {
        await PruneAsync();
        var members = await Db.SortedSetRangeByScoreAsync(Key, Cutoff(), double.PositiveInfinity);
        return members.Select(m => m.ToString()).ToList();
    }

    // Drop entries older than the window so the set stays bounded by active users.
    private Task PruneAsync() =>
        Db.SortedSetRemoveRangeByScoreAsync(Key, double.NegativeInfinity, Cutoff(), Exclude.Stop);

    private double Cutoff() => DateTimeOffset.UtcNow.Add(-options.Value.PresenceWindow).ToUnixTimeMilliseconds();
}
