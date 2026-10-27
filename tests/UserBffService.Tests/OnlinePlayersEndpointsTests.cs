using System.Net;
using NSubstitute;
using TurnBasedGame.UserBffService.Api.Auth;
using TurnBasedGame.UserBffService.Api.Players;

namespace TurnBasedGame.UserBffService.Tests;

/// <summary>
/// Unit tests for the online-players resolver: presence ids → identity /players/by-ids,
/// with an empty-fast-path (no downstream call) and graceful degradation (null) when
/// identity is unavailable.
/// </summary>
[TestFixture]
public sealed class OnlinePlayersEndpointsTests
{
    [Test]
    public async Task Resolve_with_no_online_ids_returns_empty_without_calling_identity()
    {
        var called = false;
        var handler = new StubHandler(_ =>
        {
            called = true;
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("[]") };
        });
        var presence = Substitute.For<IPresenceTracker>();
        presence.GetOnlineAsync(Arg.Any<CancellationToken>()).Returns(new List<string>());

        var result = await OnlinePlayersEndpoints.ResolveOnlinePlayersAsync(
            presence, new HttpClient(handler), "http://identity", CancellationToken.None);

        called.Should().BeFalse("no online ids means no downstream call");
        result.Should().NotBeNull();
    }

    [Test]
    public async Task Resolve_with_online_ids_calls_identity_by_ids()
    {
        HttpRequestMessage? seen = null;
        var handler = new StubHandler(req =>
        {
            seen = req;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("[{\"displayName\":\"Alice\"}]")
            };
        });
        var presence = Substitute.For<IPresenceTracker>();
        var id = Guid.NewGuid().ToString();
        presence.GetOnlineAsync(Arg.Any<CancellationToken>()).Returns(new List<string> { id });

        var result = await OnlinePlayersEndpoints.ResolveOnlinePlayersAsync(
            presence, new HttpClient(handler), "http://identity", CancellationToken.None);

        result.Should().NotBeNull();
        seen.Should().NotBeNull();
        seen!.RequestUri!.ToString().Should().Contain("/players/by-ids").And.Contain($"userIds={id}");
    }

    [Test]
    public async Task Resolve_when_identity_unavailable_returns_null()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        var presence = Substitute.For<IPresenceTracker>();
        presence.GetOnlineAsync(Arg.Any<CancellationToken>()).Returns(new List<string> { Guid.NewGuid().ToString() });

        var result = await OnlinePlayersEndpoints.ResolveOnlinePlayersAsync(
            presence, new HttpClient(handler), "http://identity", CancellationToken.None);

        result.Should().BeNull("identity unavailable → caller degrades");
    }

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(responder(request));
    }
}
