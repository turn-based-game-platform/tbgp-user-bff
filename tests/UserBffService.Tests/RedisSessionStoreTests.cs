using Microsoft.Extensions.Caching.Distributed;
using Microsoft.Extensions.Caching.StackExchangeRedis;
using Microsoft.Extensions.Options;
using Platform.Shared.Kernel.Serialization;
using Platform.Shared.Testing;
using Testcontainers.Redis;
using TurnBasedGame.UserBffService.Api;
using TurnBasedGame.UserBffService.Api.Auth;

namespace TurnBasedGame.UserBffService.Tests;

/// <summary>
/// Integration tests for the Redis-backed session store using a real Redis
/// container (Testcontainers). Verifies round-trip serialization and that a
/// missing session returns null.
/// </summary>
[TestFixture]
public sealed class RedisSessionStoreTests
{
    private RedisContainer _redis = null!;
    private RedisSessionStore _store = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _redis = new RedisBuilder(TestImages.Redis).Build();
        await _redis.StartAsync();

        var cache = new RedisCache(new RedisCacheOptions
        {
            Configuration = _redis.GetConnectionString()
        });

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
            RedirectUri = "http://localhost:5200/signin-oidc"
        });

        _store = new RedisSessionStore(cache, options, PlatformJson.CreateDefault());
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        await _redis.DisposeAsync();
    }

    [Test]
    public async Task Save_then_get_should_round_trip()
    {
        var session = new BffSession
        {
            SessionId = Guid.CreateVersion7().ToString("N"),
            StoreKey = SessionSecret.StoreKeyOf(SessionSecret.Create()),
            AccessToken = "access-token",
            RefreshToken = "refresh-token",
            AccessTokenExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(5),
            RefreshTokenExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(14),
            UserId = Guid.CreateVersion7().ToString()
        };

        await _store.SaveAsync(session);

        var loaded = await _store.GetAsync(session.StoreKey);

        loaded.Should().NotBeNull();
        loaded!.AccessToken.Should().Be("access-token");
        loaded.RefreshToken.Should().Be("refresh-token");
        loaded.UserId.Should().Be(session.UserId);
    }

    [Test]
    public async Task Get_missing_session_should_return_null()
    {
        var loaded = await _store.GetAsync("nonexistent");
        loaded.Should().BeNull();
    }

    [Test]
    public async Task Delete_should_remove_session()
    {
        var session = new BffSession
        {
            SessionId = Guid.CreateVersion7().ToString("N"),
            StoreKey = SessionSecret.StoreKeyOf(SessionSecret.Create()),
            AccessToken = "access-token",
            RefreshToken = "refresh-token",
            AccessTokenExpiresAtUtc = DateTimeOffset.UtcNow.AddMinutes(5),
            RefreshTokenExpiresAtUtc = DateTimeOffset.UtcNow.AddDays(14),
            UserId = Guid.CreateVersion7().ToString()
        };

        await _store.SaveAsync(session);
        await _store.DeleteAsync(session.StoreKey);

        var loaded = await _store.GetAsync(session.StoreKey);
        loaded.Should().BeNull();
    }
}
