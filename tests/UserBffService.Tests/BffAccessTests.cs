using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Platform.Shared.Bff;
using Platform.Shared.Testing;
using Platform.Shared.Web;
using StackExchange.Redis;
using TurnBasedGame.UserBffService.Api;

namespace TurnBasedGame.UserBffService.Tests;

/// <summary>
/// What the User BFF adds to the platform's BFF package, over HTTP — the real host against a real Redis, its sign-in
/// against a protocol-level stand-in for the Identity Service (<see cref="FakeIdentityServer"/>), the services behind the
/// proxy played by <see cref="FakeComponents"/>: its routes and who may call them, its names in Redis and its cookie, the
/// platform's version, the avatars an <c>&lt;img&gt;</c> reads, the notification hub, its limits, and a query kept out
/// of its log. The package's own mechanics — the sign-in, the session, the refresh, the sign-out — are proven in the
/// package.
/// </summary>
[TestFixture]
public sealed class BffAccessTests
{
    private const string ClosedPort = "http://127.0.0.1:9";
    private const string PlatformVersion = "9.9.9";
    private const string SessionAccessToken = UserBff.SessionAccessToken;

    private FakeIdentityServer _identity = null!;
    private FakeComponents _components = null!;
    private WebApplicationFactory<Program> _bff = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _identity = await FakeIdentityServer.StartAsync();
        _components = await FakeComponents.StartAsync();
        _bff = CreateBff();
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        await _bff.DisposeAsync();
        await _components.DisposeAsync();
        await _identity.DisposeAsync();
    }

    [SetUp]
    public void SetUp()
    {
        _identity.Reset();
        _components.Reset();
    }

    // ── a session is required by default ─────────────────────────────────────────────────────────

    [TestCase("/api/players/me")]
    [TestCase("/api/platform/version")]
    [TestCase("/api/no-such-route")]
    [TestCase("/hubs/notifications")]
    [TestCase("/avatars/0190a1b2-c3d4-7e5f-8a6b-7c8d9e0f1a2b?size=128")]
    public async Task Anonymous_ShouldBe401_WithAProblemBody(string path)
    {
        using var client = Client();

        var response = await client.GetAsync(path);

        await response.ShouldBeProblemAsync(HttpStatusCode.Unauthorized, "General.Unauthorized");
        _components.ProxiedAuthorizations.Should().BeEmpty();
    }

    [TestCase("/health")]
    [TestCase("/ready")]
    [TestCase("/version")]
    public async Task ProcessEndpoints_ShouldStayAnonymous(string path)
    {
        using var client = Client();

        var response = await client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    // The test host publishes the API document, as a deployment that turns it on does.
    [Test]
    public void TheRoutesAnyoneMayCall_ShouldBeTheSignInFlowTheProbesAndTheApiDocument()
    {
        var open = RouteAccess.Of(_bff.Services).Where(route => route.Anonymous).Select(route => route.Route);

        open.Should().BeEquivalentTo(
            "GET /login", "GET /signin-oidc", "POST /logout", "GET /signout-callback-oidc", "GET /health", "GET /ready", "GET /version",
            "GET /openapi/{documentName}.json",
            "GET /scalar/{documentName?}", "GET /scalar/scalar.js", "GET /scalar/scalar.aspnetcore.js", "GET /scalar/favicon.svg");
    }

    // ── the names a deployment already holds ─────────────────────────────────────────────────────

    // The cookie and the key ring keep the names a deployment holds — its players' browsers the one, its Redis the other.
    // The sessions' keys are the package's (…:sessions:…).
    [Test]
    public async Task TheSessionsTheKeyRingAndTheCookie_ShouldKeepTheNamesADeploymentHolds()
    {
        TestLog.Arrange("a session, and a sign-in started — its state protected by the key ring");
        var secret = await SeedSessionAsync();
        using (var client = Client())
        {
            (await client.GetAsync("/login")).StatusCode.Should().Be(HttpStatusCode.Redirect);
        }

        TestLog.Act("the browser calls the API with the session's cookie");
        using var browser = Client(secret);
        var response = await browser.GetAsync("/api/platform/version");

        TestLog.Assert("the cookie tbgp.session opens it; the session and the key ring are under user-bff in Redis");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        UserBffApplication.Definition.SessionCookieName.Should().Be("tbgp.session");
        var redis = _bff.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase();
        (await redis.KeyExistsAsync($"user-bff:sessions:{SessionSecret.StoreKeyOf(secret)}")).Should().BeTrue();
        (await redis.ListRangeAsync("user-bff:data-protection:keys")).Should().NotBeEmpty();
    }

    // ── the BFF's own endpoints ──────────────────────────────────────────────────────────────────

    [Test]
    public async Task PlatformVersion_ForASignedInPlayer_ShouldBeTheConfiguredVersion()
    {
        using var client = Client(await SeedSessionAsync());

        var response = await client.GetAsync("/api/platform/version");

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("platformVersion").GetString()
            .Should().Be(PlatformVersion);
    }

    [Test]
    public async Task RemovedDashboardComposite_ShouldBe404()
    {
        using var client = Client(await SeedSessionAsync());

        var response = await client.GetAsync("/api/dashboard");

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "General.NotFound");
    }

    // The object storage is no destination of the proxy: an avatar is read through the Identity Service, which knows
    // whose it is, and no path reaches a bucket.
    [Test]
    public async Task TheObjectStorage_ShouldNotBeReachable_ThroughTheBff()
    {
        using var client = Client(await SeedSessionAsync());

        var response = await client.GetAsync("/media/identity-service/avatars/a/b/128.webp");

        await response.ShouldBeProblemAsync(HttpStatusCode.NotFound, "General.NotFound");
        _components.ProxiedAuthorizations.Should().BeEmpty();
    }

    // ── the API document ─────────────────────────────────────────────────────────────────────────

    // A client's types come from it, in the platform's one form: the BFF's own routes, and the proxied ones read from the
    // services' documents — so every service the proxy carries publishes one here.
    [Test]
    public async Task TheDocument_ShouldKeepThePlatformsForm()
    {
        var services = _components.BaseAddress.AbsoluteUri;
        await using var bff = CreateBff(("Bff:ChatUrl", services), ("Bff:GameUrl", services));
        using var client = Client(bff);

        var document = await ApiDocumentChecks.ReadAsync(client);

        ApiDocumentChecks.ProblemsOf(document).ShouldBeNone();
    }

    // ── the player's own account ─────────────────────────────────────────────────────────────────

    // The account lives apart from the player: closing one's own is the Identity Service's /accounts/me, not a player's
    // route.
    [Test]
    public async Task ClosingOnesOwnAccount_ShouldReachTheIdentityService_WithTheSessionsToken()
    {
        TestLog.Arrange("a signed-in player");
        using var client = Client(await SeedSessionAsync());

        TestLog.Act("the player closes their own account");
        var response = await client.DeleteAsync("/api/accounts/me");

        TestLog.Assert("the Identity Service's /accounts/me was reached with the session's token");
        response.StatusCode.Should().Be(HttpStatusCode.NoContent, await response.Content.ReadAsStringAsync());
        _components.ProxiedPaths.Should().Equal("/accounts/me");
        _components.ProxiedAuthorizations.Should().Equal($"Bearer {SessionAccessToken}");
    }

    // ── the avatar, read by an <img> ─────────────────────────────────────────────────────────────

    [Test]
    public async Task AnAvatar_ShouldBeRead_AsAnImgReadsIt_WithTheSessionsToken()
    {
        TestLog.Arrange("a signed-in player whose page shows another player's avatar: an <img> sends no X-CSRF header");
        using var client = Client(await SeedSessionAsync(), csrf: false);
        var player = Guid.CreateVersion7();

        TestLog.Act("the browser reads the avatar at its version");
        var response = await client.GetAsync($"/avatars/{player}?size=128&v=0a1b2c3d4e5f6a7b");

        TestLog.Assert("the Identity Service's read was reached with the session's token; its image and caching come back");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        response.Content.Headers.ContentType!.MediaType.Should().Be("image/webp");
        response.Headers.NonValidated["Cache-Control"].ToString().Should().Be(FakeComponents.AvatarCacheControl);
        (await response.Content.ReadAsByteArrayAsync()).Should().Equal(FakeComponents.Avatar);
        _components.ProxiedPaths.Should().Equal($"/players/{player}/avatar?size=128&v=0a1b2c3d4e5f6a7b");
        _components.ProxiedAuthorizations.Should().Equal($"Bearer {SessionAccessToken}");
    }

    // The avatar's route skips the CSRF header, so it must not take anything but a read.
    [Test]
    public async Task TheAvatarRoute_ShouldOnlyRead()
    {
        using var client = Client(await SeedSessionAsync(), csrf: false);

        var response = await client.PutAsync($"/avatars/{Guid.CreateVersion7()}", new ByteArrayContent([1, 2, 3]));

        response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed, await response.Content.ReadAsStringAsync());
        _components.ProxiedAuthorizations.Should().BeEmpty();
    }

    // ── the notification hub ─────────────────────────────────────────────────────────────────────

    [Test]
    public async Task HubNegotiation_ShouldReachTheNotificationService_WithTheSessionsToken()
    {
        TestLog.Arrange("a signed-in player");
        using var client = Client(await SeedSessionAsync());

        TestLog.Act("the SignalR client negotiates the notification hub, as it does before connecting");
        var response = await client.PostAsync("/hubs/notifications/negotiate?negotiateVersion=1", content: null);

        TestLog.Assert("the negotiation reached the Notification Service with the session's token");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _components.ProxiedAuthorizations.Should().Equal($"Bearer {SessionAccessToken}");
    }

    // ── the limit of reads ───────────────────────────────────────────────────────────────────────

    [Test]
    public async Task ReadsOverTheLimit_ShouldBe429_WithRetryAfter()
    {
        TestLog.Arrange("a BFF that allows two reads a minute, and a signed-in player");
        await using var bff = CreateBff(("RateLimiting:ReadPermitLimit", "2"));
        using var client = Client(bff, await SeedSessionAsync(bff));

        TestLog.Act("the player reads three times");
        var first = await client.GetAsync("/api/platform/version");
        var second = await client.GetAsync("/api/platform/version");
        var third = await client.GetAsync("/api/platform/version");

        TestLog.Assert("two pass, the third is refused and told when to come back");
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        await third.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "General.TooManyRequests");
        third.Headers.RetryAfter.Should().NotBeNull();
    }

    [Test]
    public async Task AvatarReadsOverTheLimit_ShouldBe429_WithoutEatingTheApisReads()
    {
        TestLog.Arrange("a BFF that allows two reads a minute, and a signed-in player");
        await using var bff = CreateBff(("RateLimiting:ReadPermitLimit", "2"));
        var secret = await SeedSessionAsync(bff);
        using var page = Client(bff, secret, csrf: false);
        using var api = Client(bff, secret);
        var avatar = $"/avatars/{Guid.CreateVersion7()}?size=64";

        TestLog.Act("the player's page reads avatars three times, then the same player calls the API");
        var first = await page.GetAsync(avatar);
        var second = await page.GetAsync(avatar);
        var third = await page.GetAsync(avatar);
        var read = await api.GetAsync("/api/platform/version");

        TestLog.Assert("two avatars pass, the third is refused and told when to come back; the API's reads are untouched");
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        await third.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "General.TooManyRequests");
        third.Headers.RetryAfter.Should().NotBeNull();
        read.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Test]
    public async Task AvatarReads_ShouldBeLimitedPerPlayer()
    {
        TestLog.Arrange("a BFF that allows two reads a minute, and two signed-in players");
        await using var bff = CreateBff(("RateLimiting:ReadPermitLimit", "2"));
        using var spender = Client(bff, await SeedSessionAsync(bff), csrf: false);
        using var other = Client(bff, await SeedSessionAsync(bff), csrf: false);
        var avatar = $"/avatars/{Guid.CreateVersion7()}?size=64";

        TestLog.Act("one player reads avatars three times, then the other reads one");
        await spender.GetAsync(avatar);
        await spender.GetAsync(avatar);
        var spent = await spender.GetAsync(avatar);
        var others = await other.GetAsync(avatar);

        TestLog.Assert("the first is refused its third, the other's budget is whole");
        await spent.ShouldBeProblemAsync(HttpStatusCode.TooManyRequests, "General.TooManyRequests");
        others.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ── a query stays out of the log ─────────────────────────────────────────────────────────────

    // A query is the player's: a search's text, an avatar's version, the hub's connection. The log names a request by
    // its path; the proxy's own lines ("Proxying to" the address with its query) start at Warning.
    [Test]
    public async Task AProxiedRequest_ShouldWriteNoLineCarryingItsQuery()
    {
        TestLog.Arrange("a signed-in player");
        using var client = Client(await SeedSessionAsync());
        var text = $"searched-{Guid.CreateVersion7():N}";

        TestLog.Act("the player searches the players by a text");
        var response = await client.GetAsync($"/api/players?q={text}");

        TestLog.Assert("the search reached the Identity Service with its text; no line of the log carries it");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _components.ProxiedPaths.Should().Equal($"/players?q={text}");
        var carrying = _bff.Services.GetFakeLogCollector().GetSnapshot()
            .Where(record => Carries(record, text))
            .Select(record => $"{record.Category}: {record.Message}");
        string.Join(Environment.NewLine, carrying).Should().BeEmpty("a query reaches the service, never the log");
    }

    // What a line ships to Seq: its message, its properties, its exception and the scopes around it.
    private static bool Carries(FakeLogRecord record, string text) =>
        new[] { record.Message, record.Exception?.ToString() }
            .Concat(record.StructuredState?.Select(property => property.Value) ?? [])
            .Concat(record.Scopes.SelectMany(Rendered))
            .Any(value => value?.Contains(text, StringComparison.Ordinal) == true);

    private static IEnumerable<string?> Rendered(object? scope) =>
        scope is IEnumerable<KeyValuePair<string, object?>> properties
            ? properties.Select(property => property.Value?.ToString())
            : [scope?.ToString()];

    // ── helpers ──────────────────────────────────────────────────────────────────────────────────

    // The BFF's environment, as its environment file would give it; the downstream stand-in plays the Identity
    // Service's player routes and the Notification Service's hub.
    private WebApplicationFactory<Program> CreateBff(params (string Key, string Value)[] settings)
        => new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:redis", TestEnvironment.Redis.GetConnectionString());
            builder.UseSetting("Bff:Authority", _identity.BaseAddress.AbsoluteUri);
            builder.UseSetting("Bff:ClientSecret", "a-test-secret");
            builder.UseSetting("Bff:IdentityUrl", _components.BaseAddress.AbsoluteUri);
            builder.UseSetting("Bff:ChatUrl", ClosedPort);
            builder.UseSetting("Bff:GameUrl", ClosedPort);
            builder.UseSetting("Bff:NotificationUrl", _components.BaseAddress.AbsoluteUri);
            builder.UseSetting("Bff:RedirectUri", "https://localhost/signin-oidc");
            builder.UseSetting("Bff:PostLogoutRedirectUri", "https://localhost/signout-callback-oidc");
            builder.UseSetting("RabbitMQ:Host", TestBroker.UnreachableHost);
            builder.UseSetting("Platform:Version", PlatformVersion);
            // Published as a deployment publishes it, for the test that reads it.
            builder.UseSetting($"{DiagnosticsOptions.SectionName}:{nameof(DiagnosticsOptions.ApiDocument)}", "true");
            foreach (var (key, value) in settings)
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureLogging(logging => logging.AddPlatformTestLogging());
            builder.ConfigureServices(services => services.AddLogging(logging => logging.AddFakeLogging()));
        });

    private HttpClient Client(string? secret = null, bool csrf = true) => Client(_bff, secret, csrf);

    /// <summary>
    /// A client of the BFF over HTTPS (the identity provider's client refuses the sign-in over plain HTTP on an https
    /// address), with the session cookie and the CSRF header the player SPA would send.
    /// </summary>
    private static HttpClient Client(WebApplicationFactory<Program> bff, string? secret = null, bool csrf = true)
    {
        var client = bff.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost")
        });

        if (secret is not null)
        {
            client.DefaultRequestHeaders.Add("Cookie", $"{UserBffApplication.Definition.SessionCookieName}={secret}");
        }

        if (csrf)
        {
            client.DefaultRequestHeaders.Add(CsrfHeaderMiddleware.HeaderName, CsrfHeaderMiddleware.HeaderValue);
        }

        return client;
    }

    private Task<string> SeedSessionAsync() => UserBff.SeedSessionAsync(_bff);

    private static Task<string> SeedSessionAsync(WebApplicationFactory<Program> bff) => UserBff.SeedSessionAsync(bff);
}
