using MassTransit;
using MassTransit.Testing;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Platform.Shared.Bff;
using Platform.Shared.Testing;
using TurnBasedGame.Contracts.IdentityService;
using TurnBasedGame.UserBffService.Api.Sessions;

namespace TurnBasedGame.UserBffService.Tests;

/// <summary>
/// The Identity Service's events that take an account's access away end every session the account holds here, and no
/// other account's — the real host against a real Redis, its bus in memory (MassTransit's test harness). Nothing here
/// calls the identity provider or the services behind the proxy, so their addresses lead nowhere.
/// </summary>
[TestFixture]
public sealed class AccountSessionsEndTests
{
    private const string ClosedPort = "http://127.0.0.1:9";

    private WebApplicationFactory<Program> _bff = null!;
    private ITestHarness _harness = null!;

    [OneTimeSetUp]
    public void OneTimeSetUp()
    {
        _bff = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:redis", TestEnvironment.Redis.GetConnectionString());
            builder.UseSetting("Bff:Authority", ClosedPort);
            builder.UseSetting("Bff:ClientSecret", "a-test-secret");
            builder.UseSetting("Bff:IdentityUrl", ClosedPort);
            builder.UseSetting("Bff:ChatUrl", ClosedPort);
            builder.UseSetting("Bff:GameUrl", ClosedPort);
            builder.UseSetting("Bff:NotificationUrl", ClosedPort);
            builder.UseSetting("Bff:RedirectUri", "https://localhost/signin-oidc");
            builder.UseSetting("Bff:PostLogoutRedirectUri", "https://localhost/signout-callback-oidc");
            builder.UseSetting("RabbitMQ:Host", TestBroker.UnreachableHost);
            builder.UseSetting("Platform:Version", "9.9.9");

            builder.ConfigureLogging(logging => logging.AddPlatformTestLogging());
            // The bus in memory, built anew by the harness — so it is given the consumer itself; the host's start waits
            // for it, so the first event published finds it ready.
            builder.ConfigureTestServices(services => services
                .AddMassTransitTestHarness(bus => bus.AddConsumer<AccountAccessEndedConsumer>())
                .Configure<MassTransitHostOptions>(options => options.WaitUntilStarted = true));
        });
        _harness = _bff.Services.GetRequiredService<ITestHarness>();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown() => await _bff.DisposeAsync();

    [Test]
    public async Task ABan_ShouldEndEverySessionOfTheAccount_AndNoOther()
    {
        TestLog.Arrange("an account signed in on two browsers, another account on a third");
        var account = Guid.CreateVersion7();
        var first = await SeedSessionAsync(account);
        var second = await SeedSessionAsync(account);
        var stranger = await SeedSessionAsync(Guid.CreateVersion7());

        TestLog.Act("the Identity Service bans the account");
        await _harness.Bus.Publish(new UserBannedEvent
        {
            PlayerId = account,
            Reason = "x",
            BannedByAdminId = Guid.CreateVersion7()
        });

        TestLog.Assert("both of its sessions are gone, the other account's is kept");
        (await Eventually.TrueAsync(async () => await SessionOfAsync(first) is null)).Should().BeTrue();
        (await SessionOfAsync(second)).Should().BeNull();
        (await SessionOfAsync(stranger)).Should().NotBeNull();
    }

    [Test]
    public async Task AClosedAccount_ShouldEndItsSessions()
    {
        TestLog.Arrange("an account signed in on two browsers, another account on a third");
        var account = Guid.CreateVersion7();
        var first = await SeedSessionAsync(account);
        var second = await SeedSessionAsync(account);
        var stranger = await SeedSessionAsync(Guid.CreateVersion7());

        TestLog.Act("the Identity Service closes the account");
        await _harness.Bus.Publish(new AccountDeactivatedEvent { AccountId = account });

        TestLog.Assert("both of its sessions are gone, the other account's is kept");
        (await Eventually.TrueAsync(async () => await SessionOfAsync(first) is null)).Should().BeTrue();
        (await SessionOfAsync(second)).Should().BeNull();
        (await SessionOfAsync(stranger)).Should().NotBeNull();
    }

    [Test]
    public async Task ChangedSignInCredentials_ShouldEndEverySessionOfTheAccount_AndNoOther()
    {
        TestLog.Arrange("an account signed in on two browsers, another account on a third");
        var account = Guid.CreateVersion7();
        var first = await SeedSessionAsync(account);
        var second = await SeedSessionAsync(account);
        var stranger = await SeedSessionAsync(Guid.CreateVersion7());

        TestLog.Act("the account's password changes at the Identity Service");
        await _harness.Bus.Publish(new AccountCredentialsChangedEvent { AccountId = account });

        TestLog.Assert("both of its sessions are gone, the other account's is kept");
        (await Eventually.TrueAsync(async () => await SessionOfAsync(first) is null)).Should().BeTrue();
        (await SessionOfAsync(second)).Should().BeNull();
        (await SessionOfAsync(stranger)).Should().NotBeNull();
    }

    /// <summary>A session of <paramref name="account"/>, put straight into the BFF's store as the sign-in would; its secret.</summary>
    private async Task<string> SeedSessionAsync(Guid account)
    {
        var secret = SessionSecret.Create();
        using var scope = _bff.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ISessionStore>().SaveAsync(new BffSession
        {
            SessionId = Guid.CreateVersion7().ToString("N"),
            StoreKey = SessionSecret.StoreKeyOf(secret),
            AccessToken = "access-of-the-session",
            RefreshToken = "refresh-of-the-session",
            AccessTokenExpiresAtUtc = DateTimeOffset.UtcNow.AddHours(1),
            UserId = account.ToString(),
            SignedInAtUtc = DateTimeOffset.UtcNow
        });
        return secret;
    }

    private async Task<BffSession?> SessionOfAsync(string secret)
    {
        using var scope = _bff.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISessionStore>().GetAsync(SessionSecret.StoreKeyOf(secret));
    }
}
