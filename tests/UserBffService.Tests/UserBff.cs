using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Platform.Shared.Bff;

namespace TurnBasedGame.UserBffService.Tests;

/// <summary>The User BFF host for the tests: seeding sessions as the sign-in flow would store them.</summary>
public static class UserBff
{
    public const string SessionAccessToken = "access-of-the-session";
    public const string SessionRefreshToken = "refresh-of-the-session";

    /// <summary>
    /// Stores a session as the sign-in flow would — of <paramref name="account"/> (a new one unless named), signed in now
    /// by the BFF's own clock, which its token's expiry is counted by — and returns the secret its cookie would hold.
    /// </summary>
    public static async Task<string> SeedSessionAsync(WebApplicationFactory<Program> bff, Guid? account = null)
    {
        var secret = SessionSecret.Create();
        var now = bff.Services.GetRequiredService<TimeProvider>().GetUtcNow();
        var session = new BffSession
        {
            SessionId = Guid.CreateVersion7().ToString("N"),
            StoreKey = SessionSecret.StoreKeyOf(secret),
            AccessToken = SessionAccessToken,
            RefreshToken = SessionRefreshToken,
            AccessTokenExpiresAtUtc = now.AddHours(1),
            UserId = (account ?? Guid.CreateVersion7()).ToString(),
            SignedInAtUtc = now
        };

        using var scope = bff.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ISessionStore>().SaveAsync(session);
        return secret;
    }
}
