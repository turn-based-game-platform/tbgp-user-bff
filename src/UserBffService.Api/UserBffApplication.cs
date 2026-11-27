using Platform.Shared.Bff;

namespace TurnBasedGame.UserBffService.Api;

/// <summary>What the platform's BFF package knows this BFF by.</summary>
public static class UserBffApplication
{
    /// <summary>
    /// The name — its keys in Redis, <c>user-bff:session:…</c> and <c>user-bff:data-protection:keys</c> — and the session
    /// cookie, <c>tbgp.session</c>: what a deployment's Redis and its players' browsers already hold, so they are kept.
    /// </summary>
    public static readonly BffApplication Definition = new()
    {
        Name = "user-bff",
        SessionCookieName = "tbgp.session"
    };
}
