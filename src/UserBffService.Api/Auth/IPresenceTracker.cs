namespace TurnBasedGame.UserBffService.Api.Auth;

/// <summary>
/// Records and queries player online-presence in the shared Redis instance. The BFF
/// owns presence (it is the single choke point that sees login and every authenticated
/// request); "online" means active within the configured activity window.
/// </summary>
public interface IPresenceTracker
{
    /// <summary>Marks the player active now (heartbeat).</summary>
    Task SetOnlineAsync(string userId, CancellationToken ct = default);

    /// <summary>True if the player was active within the activity window.</summary>
    Task<bool> IsOnlineAsync(string userId, CancellationToken ct = default);

    /// <summary>Number of players active within the activity window.</summary>
    Task<long> CountOnlineAsync(CancellationToken ct = default);

    /// <summary>Ids of players active within the activity window.</summary>
    Task<IReadOnlyList<string>> GetOnlineAsync(CancellationToken ct = default);
}
