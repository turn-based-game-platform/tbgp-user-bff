using Microsoft.Extensions.Options;
using StackExchange.Redis;
using Testcontainers.Redis;
using TurnBasedGame.UserBffService.Api;
using TurnBasedGame.UserBffService.Api.Auth;

namespace TurnBasedGame.UserBffService.Tests;

/// <summary>
/// Integration tests for the Redis sorted-set presence tracker against a real Redis
/// container. Uses a 1-second activity window so the "falls offline" path is fast.
/// Assertions are per-id (membership), never exact totals, since the fixture shares
/// one Redis across tests.
/// </summary>
[TestFixture]
public sealed class PresenceTrackerTests
{
    private RedisContainer _redis = null!;
    private IConnectionMultiplexer _mux = null!;
    private PresenceTracker _tracker = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _redis = new RedisBuilder("redis:7-alpine").Build();
        await _redis.StartAsync();
        _mux = await ConnectionMultiplexer.ConnectAsync(_redis.GetConnectionString());

        var options = Options.Create(new UserBffOptions
        {
            IdentityUrl = "http://localhost:5100",
            ChatUrl = "http://localhost:5101",
            GameUrl = "http://localhost:5102",
            NotificationUrl = "http://localhost:5103",
            MediaUrl = "http://localhost:9000",
            Authority = "http://localhost:5100",
            ClientId = "user-bff",
            ClientSecret = "secret",
            RedirectUri = "http://localhost:5200/signin-oidc",
            PresenceWindow = TimeSpan.FromSeconds(1)
        });

        _tracker = new PresenceTracker(_mux, options);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        await _mux.DisposeAsync();
        await _redis.DisposeAsync();
    }

    [Test]
    public async Task SetOnline_marks_player_online_and_listed()
    {
        var userId = Guid.CreateVersion7().ToString();

        await _tracker.SetOnlineAsync(userId);

        (await _tracker.IsOnlineAsync(userId)).Should().BeTrue();
        (await _tracker.GetOnlineAsync()).Should().Contain(userId);
    }

    [Test]
    public async Task Player_falls_offline_after_the_window()
    {
        var userId = Guid.CreateVersion7().ToString();
        await _tracker.SetOnlineAsync(userId);
        (await _tracker.IsOnlineAsync(userId)).Should().BeTrue();

        await Task.Delay(1300); // activity window is 1s

        (await _tracker.IsOnlineAsync(userId)).Should().BeFalse();
        (await _tracker.GetOnlineAsync()).Should().NotContain(userId);
    }

    [Test]
    public async Task Same_player_marked_twice_is_listed_once()
    {
        var userId = Guid.CreateVersion7().ToString();

        await _tracker.SetOnlineAsync(userId);
        await _tracker.SetOnlineAsync(userId); // second device / refresh

        (await _tracker.GetOnlineAsync()).Count(id => id == userId).Should().Be(1);
    }

    [Test]
    public async Task Empty_user_id_is_a_noop()
    {
        var act = async () => await _tracker.SetOnlineAsync(string.Empty);

        await act.Should().NotThrowAsync();
        (await _tracker.IsOnlineAsync(string.Empty)).Should().BeFalse();
    }
}
