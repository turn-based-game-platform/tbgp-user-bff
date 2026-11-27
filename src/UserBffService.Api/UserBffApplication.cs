using Platform.Shared.Bff;

namespace TurnBasedGame.UserBffService.Api;

/// <summary>What the platform's BFF package knows this BFF by.</summary>
public static class UserBffApplication
{
    /// <summary>
    /// The name — the prefix of its keys in Redis: the sessions <c>user-bff:sessions:…</c> with an index per account
    /// <c>user-bff:account:{id}:sessions</c>, and the key ring <c>user-bff:data-protection:keys</c> — and the session
    /// cookie, <c>tbgp.session</c>: the name and the cookie are what a deployment's Redis and its players' browsers already
    /// hold, so they are kept.
    /// </summary>
    public static readonly BffApplication Definition = new()
    {
        Name = "user-bff",
        SessionCookieName = "tbgp.session"
    };
}
