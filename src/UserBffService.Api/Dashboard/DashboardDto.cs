namespace TurnBasedGame.UserBffService.Api.Dashboard;

/// <summary>
/// Composite dashboard payload assembled by the BFF from parallel downstream calls
/// (spec §6.2). Includes a degraded flag and the list of unavailable services so
/// the frontend can render soft fallbacks (blueprint §16.3).
/// </summary>
public sealed record DashboardDto(
    object? OnlinePlayers,
    object? Conversations,
    object? Sessions,
    long OnlineCount,
    bool Degraded,
    IReadOnlyList<string> UnavailableServices);
