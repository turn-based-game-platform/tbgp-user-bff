using Platform.Shared.Testing;
using Testcontainers.Redis;

// The fixtures share one Redis: they run one at a time, whatever a fixture may declare.
[assembly: LevelOfParallelism(1)]

namespace TurnBasedGame.UserBffService.Tests;

/// <summary>
/// The Redis every test here runs against (the session store), started once per test run; a fixture keeps its sessions
/// under keys of its own, so none needs cleaning after another.
/// </summary>
[SetUpFixture]
public sealed class TestEnvironment
{
    public static RedisContainer Redis { get; private set; } = null!;

    [OneTimeSetUp]
    public async Task StartAsync()
    {
        Redis = new RedisBuilder(TestImages.Redis).Build();
        await Redis.StartAsync();
    }

    [OneTimeTearDown]
    public async Task StopAsync() => await Redis.DisposeAsync();
}
