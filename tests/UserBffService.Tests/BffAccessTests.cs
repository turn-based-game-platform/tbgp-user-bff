using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Testing;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Client;
using Platform.Shared.Caching;
using Platform.Shared.Kernel.Serialization;
using Platform.Shared.Testing;
using Platform.Shared.Web;
using StackExchange.Redis;
using TurnBasedGame.UserBffService.Api.Auth;

namespace TurnBasedGame.UserBffService.Tests;

/// <summary>
/// Access to the User BFF over HTTP — the real host against a real Redis, its OpenIddict client against a
/// protocol-level stand-in for the Identity Service (<see cref="FakeIdentityServer"/>), the services behind the
/// proxy played by <see cref="FakeComponents"/>. A session is required by default, the CSRF header on
/// every API call; the session's token reaches the service, is refreshed near expiry, and a rejected refresh
/// ends the session.
/// </summary>
[TestFixture]
public sealed class BffAccessTests
{
    private const string ClosedPort = "http://127.0.0.1:9";
    private const string PlatformVersion = "9.9.9";
    private const string SessionAccessToken = "access-of-the-session";
    private const string SessionRefreshToken = "refresh-of-the-session";

    // The edge proxy every request comes from when the BFF sits behind it, as behind nginx.
    private static readonly IPAddress EdgeProxyAddress = IPAddress.Parse("10.0.0.5");

    private FakeIdentityServer _identity = null!;
    private FakeComponents _components = null!;
    private WebApplicationFactory<Program> _bff = null!;
    private WebApplicationFactory<Program> _bffWithIdentityDown = null!;
    private WebApplicationFactory<Program> _bffWithRedisDown = null!;

    [OneTimeSetUp]
    public async Task OneTimeSetUp()
    {
        _identity = await FakeIdentityServer.StartAsync();
        _components = await FakeComponents.StartAsync();

        var identityUrl = _identity.BaseAddress.AbsoluteUri;
        var componentsUrl = _components.BaseAddress.AbsoluteUri;
        var redis = TestEnvironment.Redis.GetConnectionString();
        _bff = CreateBff(redis, identityUrl, componentsUrl);
        _bffWithIdentityDown = CreateBff(redis, ClosedPort, ClosedPort);
        _bffWithRedisDown = CreateBff("127.0.0.1:9,connectTimeout=500", identityUrl, componentsUrl);
    }

    [OneTimeTearDown]
    public async Task OneTimeTearDown()
    {
        await _bffWithRedisDown.DisposeAsync();
        await _bffWithIdentityDown.DisposeAsync();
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
        using var client = Client(_bff);

        var response = await client.GetAsync(path);

        await ShouldBeProblem(response, HttpStatusCode.Unauthorized, "General.Unauthorized");
        _components.ProxiedAuthorizations.Should().BeEmpty();
    }

    [TestCase("/health")]
    [TestCase("/ready")]
    [TestCase("/version")]
    public async Task ProcessEndpoints_ShouldStayAnonymous(string path)
    {
        using var client = Client(_bff);

        var response = await client.GetAsync(path);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    [Test]
    public void TheRoutesAnyoneMayCall_ShouldBeTheSignInFlowAndTheProbes()
    {
        var open = RouteAccess.Of(_bff.Services).Where(route => route.Anonymous).Select(route => route.Route);

        open.Should().BeEquivalentTo("GET /login", "GET /signin-oidc", "POST /logout", "GET /health", "GET /ready", "GET /version");
    }

    [Test]
    public async Task Ready_ShouldCheckTheSessionStore()
    {
        using var client = Client(_bff);

        var response = await client.GetAsync("/ready");

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var report = await response.Content.ReadFromJsonAsync<ReadinessReport>(PlatformJson.CreateDefault());
        report!.Checks.Should().Equal(new ReadinessCheck(RedisReadinessCheck.Name, HealthStatus.Healthy));
    }

    [Test]
    public async Task Login_ShouldStayAnonymous_AndRedirectToTheIdentityService()
    {
        using var client = Client(_bff);

        var response = await client.GetAsync("/login");

        response.StatusCode.Should().Be(HttpStatusCode.Redirect, await response.Content.ReadAsStringAsync());
        response.Headers.Location!.AbsoluteUri.Should().StartWith(new Uri(_identity.BaseAddress, "connect/authorize").AbsoluteUri);
    }

    [Test]
    public async Task SignIn_ShouldKeepTheAccessTokensOwnExpiry()
    {
        TestLog.Arrange("the Identity Service issues access tokens for five minutes, as the platform does");
        _identity.AccessTokenLifetime = TimeSpan.FromMinutes(5);

        TestLog.Act("the player goes through the whole sign-in flow");
        var (browser, secret) = await SignInAsync();
        browser.Dispose();

        TestLog.Assert("a session with the tokens of the exchange, expiring when the access token does");
        var session = await GetSessionAsync(_bff, secret);
        session!.AccessToken.Should().Be(FakeIdentityServer.SignedInAccessToken);
        session.RefreshToken.Should().Be(FakeIdentityServer.SignedInRefreshToken);
        session.UserId.Should().Be(_identity.Subject);
        session.AccessTokenExpiresAtUtc.Should().BeCloseTo(DateTimeOffset.UtcNow.AddMinutes(5), TimeSpan.FromSeconds(30));
    }

    [Test]
    public async Task TheCookie_ShouldHoldASecret_ThatOpensTheSession_AndTheServerDoesNotKeep()
    {
        TestLog.Arrange("a player who has signed in");
        var (browser, secret) = await SignInAsync();
        using (browser)
        {
            browser.DefaultRequestHeaders.Add(CsrfHeaderMiddleware.HeaderName, CsrfHeaderMiddleware.HeaderValue);

            TestLog.Act("the browser calls the API with nothing but its cookie");
            var response = await browser.GetAsync("/api/platform/version");

            TestLog.Assert("the session opens; its id is a UUIDv7 of its own, its key the hash, the secret stored nowhere");
            response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            var session = await GetSessionAsync(_bff, secret);
            Guid.Parse(session!.SessionId).Version.Should().Be(7);
            session.StoreKey.Should().Be(SessionSecret.StoreKeyOf(secret));
            JsonSerializer.Serialize(session).Should().NotContain(secret);
        }
    }

    [Test]
    public async Task AnUnknownCookie_ShouldBe401()
    {
        using var client = Client(_bff, SessionSecret.Create());

        var response = await client.GetAsync("/api/platform/version");

        await ShouldBeProblem(response, HttpStatusCode.Unauthorized, "General.Unauthorized");
    }

    // ── https by the BFF's public address ────────────────────────────────────────────────────────

    [Test]
    public async Task OnAnHttpsAddress_TheSessionCookie_ShouldBeSecure()
    {
        var (browser, sessionCookie) = await SignInThroughAsync(_bff, "https://localhost");
        browser.Dispose();

        IsSecure(sessionCookie).Should().BeTrue(sessionCookie);
    }

    // OpenIddict throws here: an https deployment reached over plain http is a misconfiguration (an edge proxy the BFF
    // does not trust), so it is the deployment's error — a 500 the operator sees in the logs, not the browser's 4xx.
    [Test]
    public async Task OnAnHttpsAddress_ASignInOverPlainHttp_ShouldNotStart()
    {
        using var client = _bff.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("http://localhost")
        });

        var response = await client.GetAsync("/login");

        await ShouldBeProblem(response, HttpStatusCode.InternalServerError, "General.Internal");
        response.Headers.Location.Should().BeNull("the browser is not sent on to the identity provider");
    }

    [Test]
    public async Task OnALocalHttpAddress_TheSignIn_ShouldRunOverHttp_WithACookieThatIsNotSecure()
    {
        TestLog.Arrange("a BFF whose public address is local and plain http, as on the local stack");
        await using var bff = CreateBff(
            TestEnvironment.Redis.GetConnectionString(), _identity.BaseAddress.AbsoluteUri, _components.BaseAddress.AbsoluteUri,
            ("Bff:RedirectUri", "http://localhost/signin-oidc"));

        TestLog.Act("a player goes through the whole sign-in flow over http");
        var (browser, sessionCookie) = await SignInThroughAsync(bff, "http://localhost");
        browser.Dispose();

        TestLog.Assert("signed in; the session cookie is not Secure — a browser would not send it back over http");
        IsSecure(sessionCookie).Should().BeFalse(sessionCookie);
    }

    // A browser drops a SameSite=None cookie that is not Secure, so over plain http the sign-in could never come back
    // (ID2129); a test client keeps it anyway, which is how the flow above passed while a browser failed.
    [TestCase("https://localhost/signin-oidc", "https://localhost")]
    [TestCase("http://localhost/signin-oidc", "http://localhost")]
    public async Task TheSignInsCorrelationCookie_ShouldBeLax_SoABrowserKeepsIt(string redirectUri, string baseAddress)
    {
        await using var bff = CreateBff(
            TestEnvironment.Redis.GetConnectionString(), _identity.BaseAddress.AbsoluteUri, _components.BaseAddress.AbsoluteUri,
            ("Bff:RedirectUri", redirectUri));
        using var client = bff.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri(baseAddress)
        });

        var login = await client.GetAsync("/login");

        login.StatusCode.Should().Be(HttpStatusCode.Redirect, await login.Content.ReadAsStringAsync());
        login.Headers.GetValues("Set-Cookie").Single(cookie => cookie.StartsWith("OpenIddict.Client.State", StringComparison.Ordinal))
            .Should().ContainEquivalentOf("samesite=lax");
    }

    [Test]
    public async Task BehindATrustedProxy_ASignInForwardedAsHttps_ShouldStart()
    {
        TestLog.Arrange("a BFF on an https address behind the edge proxy it trusts, which takes TLS off");
        await using var bff = CreateBff(
                TestEnvironment.Redis.GetConnectionString(), _identity.BaseAddress.AbsoluteUri, _components.BaseAddress.AbsoluteUri,
                ("ForwardedHeaders:KnownProxies:0", EdgeProxyAddress.ToString()))
            .WithWebHostBuilder(builder => builder.ConfigureServices(services => services.AddPlatformTestRemoteAddress(EdgeProxyAddress)));
        using var client = bff.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("http://localhost")
        });
        client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");

        TestLog.Act("the proxy forwards a browser's sign-in over http, naming https as the browser's scheme");
        var response = await client.GetAsync("/login");

        TestLog.Assert("the sign-in starts: the browser is sent on to the identity provider");
        response.StatusCode.Should().Be(HttpStatusCode.Redirect, await response.Content.ReadAsStringAsync());
        response.Headers.Location!.AbsoluteUri.Should().StartWith(new Uri(_identity.BaseAddress, "connect/authorize").AbsoluteUri);
    }

    // ── the key ring of the sign-in ──────────────────────────────────────────────────────────────

    [Test]
    public async Task TheKeyRing_ShouldLiveInRedis_UnderThisBffsKey()
    {
        TestLog.Arrange("a BFF that has protected the state of a sign-in");
        using (var client = Client(_bff))
        {
            (await client.GetAsync("/login")).StatusCode.Should().Be(HttpStatusCode.Redirect);
        }

        TestLog.Assert("its keys are in Redis, under the BFF's own key, one XML element each");
        var keys = await _bff.Services.GetRequiredService<IConnectionMultiplexer>().GetDatabase().ListRangeAsync(KeyRing.RedisKey);
        keys.Should().NotBeEmpty();
        keys.Should().OnlyContain(key => key.ToString().StartsWith("<key ", StringComparison.Ordinal));
    }

    [Test]
    public void TheOpenIddictClient_ShouldHoldItsKeysInMemory_WithNoCertificate()
    {
        var client = _bff.Services.GetRequiredService<IOptionsMonitor<OpenIddictClientOptions>>().CurrentValue;

        client.EncryptionCredentials.Should().NotBeEmpty().And.OnlyContain(credentials => credentials.Key is RsaSecurityKey);
        client.SigningCredentials.Should().NotBeEmpty().And.OnlyContain(credentials => credentials.Key is RsaSecurityKey);
    }

    [Test]
    public async Task ASignInStartedOnOneInstance_ShouldCompleteOnAnother()
    {
        TestLog.Arrange("a second instance of the BFF on the same Redis, its OpenIddict client with keys of its own");
        await using var second = CreateBff(
            TestEnvironment.Redis.GetConnectionString(), _identity.BaseAddress.AbsoluteUri, _components.BaseAddress.AbsoluteUri);
        using var onFirst = _bff.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost")
        });
        using var onSecond = second.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri("https://localhost"),
            HandleCookies = false
        });
        using var identityPage = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });

        TestLog.Act("the browser starts the sign-in on the first instance and comes back to the second, with its cookies");
        var login = await onFirst.GetAsync("/login");
        var authorized = await identityPage.GetAsync(login.Headers.Location);
        using var callback = new HttpRequestMessage(HttpMethod.Get, authorized.Headers.Location);
        callback.Headers.Add("Cookie", string.Join("; ", login.Headers.GetValues("Set-Cookie").Select(cookie => cookie.Split(';')[0])));
        var response = await onSecond.SendAsync(callback);

        TestLog.Assert("the second instance completes it: the state reads, a session opens, its cookie is set");
        response.StatusCode.Should().Be(HttpStatusCode.Redirect, await response.Content.ReadAsStringAsync());
        response.Headers.GetValues("Set-Cookie").Should().Contain(cookie => cookie.StartsWith($"{AuthEndpoints.SessionCookieName}=", StringComparison.Ordinal));
    }

    // ── CSRF header ──────────────────────────────────────────────────────────────────────────────

    [Test]
    public async Task ApiCall_WithoutTheCsrfHeader_ShouldBe403_AndNotReachTheService()
    {
        TestLog.Arrange("a signed-in player whose request lacks the X-CSRF header");
        using var client = Client(_bff, await SeedSessionAsync(_bff), csrf: false);

        TestLog.Act("the player calls a proxied API route");
        var response = await client.GetAsync("/api/players/me");

        TestLog.Assert("refused in the BFF with the CSRF error code; nothing reached the service");
        await ShouldBeProblem(response, HttpStatusCode.Forbidden, CsrfHeaderMiddleware.ErrorCode);
        _components.ProxiedAuthorizations.Should().BeEmpty();
    }

    // ── the BFF's own endpoints ──────────────────────────────────────────────────────────────────

    [Test]
    public async Task PlatformVersion_ForASignedInPlayer_ShouldBeTheConfiguredVersion()
    {
        using var client = Client(_bff, await SeedSessionAsync(_bff));

        var response = await client.GetAsync("/api/platform/version");

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("platformVersion").GetString()
            .Should().Be(PlatformVersion);
    }

    [Test]
    public async Task RemovedDashboardComposite_ShouldBe404()
    {
        using var client = Client(_bff, await SeedSessionAsync(_bff));

        var response = await client.GetAsync("/api/dashboard");

        await ShouldBeProblem(response, HttpStatusCode.NotFound, "General.NotFound");
    }

    // The object storage is no destination of the proxy: an avatar is read through the Identity Service, which knows
    // whose it is, and no path reaches a bucket.
    [Test]
    public async Task TheObjectStorage_ShouldNotBeReachable_ThroughTheBff()
    {
        using var client = Client(_bff, await SeedSessionAsync(_bff));

        var response = await client.GetAsync("/media/identity-service/avatars/a/b/128.webp");

        await ShouldBeProblem(response, HttpStatusCode.NotFound, "General.NotFound");
        _components.ProxiedAuthorizations.Should().BeEmpty();
    }

    // ── the avatar, read by an <img> ─────────────────────────────────────────────────────────────

    [Test]
    public async Task AnAvatar_ShouldBeRead_AsAnImgReadsIt_WithTheSessionsToken()
    {
        TestLog.Arrange("a signed-in player whose page shows another player's avatar: an <img> sends no X-CSRF header");
        using var client = Client(_bff, await SeedSessionAsync(_bff), csrf: false);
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
        using var client = Client(_bff, await SeedSessionAsync(_bff), csrf: false);

        var response = await client.PutAsync($"/avatars/{Guid.CreateVersion7()}", new ByteArrayContent([1, 2, 3]));

        response.StatusCode.Should().Be(HttpStatusCode.MethodNotAllowed, await response.Content.ReadAsStringAsync());
        _components.ProxiedAuthorizations.Should().BeEmpty();
    }

    // ── the proxy carries the session's token ────────────────────────────────────────────────────

    [Test]
    public async Task ProxiedCall_ShouldCarryTheSessionsAccessToken()
    {
        TestLog.Arrange("a signed-in player with a fresh access token");
        using var client = Client(_bff, await SeedSessionAsync(_bff));

        TestLog.Act("the player calls a proxied API route");
        var response = await client.GetAsync("/api/players/me");

        TestLog.Assert("the service received the session's token; no refresh happened");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _components.ProxiedAuthorizations.Should().Equal($"Bearer {SessionAccessToken}");
        _identity.RefreshRequests.Should().BeEmpty();
    }

    [Test]
    public async Task HubNegotiation_ShouldReachTheNotificationService_WithTheSessionsToken()
    {
        TestLog.Arrange("a signed-in player");
        using var client = Client(_bff, await SeedSessionAsync(_bff));

        TestLog.Act("the SignalR client negotiates the notification hub, as it does before connecting");
        var response = await client.PostAsync("/hubs/notifications/negotiate?negotiateVersion=1", content: null);

        TestLog.Assert("the negotiation reached the Notification Service with the session's token");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _components.ProxiedAuthorizations.Should().Equal($"Bearer {SessionAccessToken}");
    }

    [Test]
    public async Task ProxiedCall_NearExpiry_ShouldRefreshTheTokenFirst()
    {
        TestLog.Arrange("a signed-in player whose access token expires within the refresh window");
        var secret = await SeedSessionAsync(_bff, accessTokenExpiresIn: TimeSpan.FromSeconds(10));
        using var client = Client(_bff, secret);

        TestLog.Act("the player calls a proxied API route");
        var response = await client.GetAsync("/api/players/me");

        TestLog.Assert("refreshed with the session's refresh token; the service got the new token; the rotated tokens are stored");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _identity.RefreshRequests.Should().Equal(SessionRefreshToken);
        _components.ProxiedAuthorizations.Should().Equal($"Bearer {FakeIdentityServer.RefreshedAccessToken}");
        var stored = await GetSessionAsync(_bff, secret);
        stored!.AccessToken.Should().Be(FakeIdentityServer.RefreshedAccessToken);
        stored.RefreshToken.Should().Be(FakeIdentityServer.RotatedRefreshToken);
    }

    [Test]
    public async Task TheTokensExpiry_ShouldBeJudgedByTheBffsClock()
    {
        TestLog.Arrange("a BFF whose clock reads two hours ago, and a session whose access token expires in ten seconds of real time");
        var clock = new FakeTimeProvider(TimeProvider.System.GetUtcNow().AddHours(-2));
        await using var bff = CreateBff(
                TestEnvironment.Redis.GetConnectionString(), _identity.BaseAddress.AbsoluteUri, _components.BaseAddress.AbsoluteUri)
            .WithWebHostBuilder(builder => builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(clock)));
        var secret = await SeedSessionAsync(bff, accessTokenExpiresIn: TimeSpan.FromSeconds(10));
        using var client = Client(bff, secret);

        TestLog.Act("the player calls a proxied API route");
        var response = await client.GetAsync("/api/players/me");

        TestLog.Assert("by the BFF's clock the token has two hours left: no refresh, the service gets the session's own token");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        _identity.RefreshRequests.Should().BeEmpty();
        _components.ProxiedAuthorizations.Should().Equal($"Bearer {SessionAccessToken}");
    }

    [Test]
    public async Task ProxiedCall_WhenTheRefreshTokenIsRejected_ShouldBe401_AndEndTheSession()
    {
        TestLog.Arrange("a signed-in player near expiry whose refresh token the Identity Service rejects");
        _identity.RejectRefreshTokens = true;
        var secret = await SeedSessionAsync(_bff, accessTokenExpiresIn: TimeSpan.FromSeconds(10));
        using var client = Client(_bff, secret);

        TestLog.Act("the player calls a proxied API route");
        var response = await client.GetAsync("/api/players/me");

        TestLog.Assert("401 in the BFF, the session deleted and the cookie cleared; nothing proxied");
        await ShouldBeProblem(response, HttpStatusCode.Unauthorized, "General.Unauthorized");
        (await GetSessionAsync(_bff, secret)).Should().BeNull();
        response.Headers.GetValues("Set-Cookie").Should().Contain(c => c.StartsWith($"{AuthEndpoints.SessionCookieName}=;", StringComparison.Ordinal));
        _components.ProxiedAuthorizations.Should().BeEmpty();
    }

    [Test]
    public async Task ProxiedCall_WhenTheIdentityServiceIsDown_ShouldBe502_AndKeepTheSession()
    {
        TestLog.Arrange("a signed-in player near expiry; the Identity Service is unreachable");
        var secret = await SeedSessionAsync(_bffWithIdentityDown, accessTokenExpiresIn: TimeSpan.FromSeconds(10));
        using var client = Client(_bffWithIdentityDown, secret);

        TestLog.Act("the player calls a proxied API route");
        var response = await client.GetAsync("/api/players/me");

        TestLog.Assert("an upstream failure, not a sign-out: 502 and the session kept");
        await ShouldBeProblem(response, HttpStatusCode.BadGateway, "General.UpstreamFailure");
        (await GetSessionAsync(_bffWithIdentityDown, secret)).Should().NotBeNull();
    }

    // ── the limit of reads ───────────────────────────────────────────────────────────────────────

    [Test]
    public async Task ReadsOverTheLimit_ShouldBe429_WithRetryAfter()
    {
        TestLog.Arrange("a BFF that allows two reads a minute, and a signed-in player");
        await using var bff = CreateBff(
            TestEnvironment.Redis.GetConnectionString(), _identity.BaseAddress.AbsoluteUri, _components.BaseAddress.AbsoluteUri,
            ("RateLimiting:ReadPermitLimit", "2"));
        using var client = Client(bff, await SeedSessionAsync(bff));

        TestLog.Act("the player reads three times");
        var first = await client.GetAsync("/api/platform/version");
        var second = await client.GetAsync("/api/platform/version");
        var third = await client.GetAsync("/api/platform/version");

        TestLog.Assert("two pass, the third is refused and told when to come back");
        first.StatusCode.Should().Be(HttpStatusCode.OK);
        second.StatusCode.Should().Be(HttpStatusCode.OK);
        await ShouldBeProblem(third, HttpStatusCode.TooManyRequests, "General.TooManyRequests");
        third.Headers.RetryAfter.Should().NotBeNull();
    }

    [Test]
    public async Task AvatarReadsOverTheLimit_ShouldBe429_WithoutEatingTheApisReads()
    {
        TestLog.Arrange("a BFF that allows two reads a minute, and a signed-in player");
        await using var bff = CreateBff(
            TestEnvironment.Redis.GetConnectionString(), _identity.BaseAddress.AbsoluteUri, _components.BaseAddress.AbsoluteUri,
            ("RateLimiting:ReadPermitLimit", "2"));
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
        await ShouldBeProblem(third, HttpStatusCode.TooManyRequests, "General.TooManyRequests");
        third.Headers.RetryAfter.Should().NotBeNull();
        read.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ── logout ───────────────────────────────────────────────────────────────────────────────────

    [Test]
    public async Task Logout_ShouldEndTheSession_AndRevokeTheRefreshToken()
    {
        TestLog.Arrange("a signed-in player");
        var secret = await SeedSessionAsync(_bff);
        using var client = Client(_bff, secret);

        TestLog.Act("the player signs out");
        var response = await client.PostAsync("/logout", content: null);

        TestLog.Assert("the session deleted, the cookie cleared and the refresh token revoked");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await GetSessionAsync(_bff, secret)).Should().BeNull();
        response.Headers.GetValues("Set-Cookie").Should().Contain(c => c.StartsWith($"{AuthEndpoints.SessionCookieName}=;", StringComparison.Ordinal));
        _identity.RevokedTokens.Should().Equal(SessionRefreshToken);
    }

    [Test]
    public async Task Logout_WhenTheIdentityServiceIsDown_ShouldStillEndTheSession()
    {
        TestLog.Arrange("a signed-in player; the Identity Service is unreachable");
        var secret = await SeedSessionAsync(_bffWithIdentityDown);
        using var client = Client(_bffWithIdentityDown, secret);

        TestLog.Act("the player signs out");
        var response = await client.PostAsync("/logout", content: null);

        TestLog.Assert("signed out here anyway: the session deleted, the cookie cleared");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await GetSessionAsync(_bffWithIdentityDown, secret)).Should().BeNull();
        response.Headers.GetValues("Set-Cookie").Should().Contain(c => c.StartsWith($"{AuthEndpoints.SessionCookieName}=;", StringComparison.Ordinal));
    }

    // ── the milestones in the log ────────────────────────────────────────────────────────────────

    [Test]
    public async Task SigningInAndOut_ShouldWriteALineEach_NamingTheSession_NeverItsSecret()
    {
        TestLog.Arrange("a player of a known account who has signed in");
        _identity.Subject = Guid.CreateVersion7().ToString();
        var (browser, secret) = await SignInAsync();
        var session = await GetSessionAsync(_bff, secret);

        TestLog.Act("the player signs out");
        using (browser)
        {
            (await browser.PostAsync("/logout", content: null)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        TestLog.Assert("one line each, the account on the sign-in; the cookie's secret in no line");
        var signedIn = Lines(nameof(BffLog.SignedIn), session!.SessionId).Should().ContainSingle().Subject;
        signedIn.Level.Should().Be(LogLevel.Information);
        signedIn.StructuredState.Should().Contain(new KeyValuePair<string, string?>("UserId", _identity.Subject));
        Lines(nameof(BffLog.SignedOut), session.SessionId).Should().ContainSingle();
        _bff.Services.GetFakeLogCollector().GetSnapshot().Should().NotContain(record => record.Message.Contains(secret));
    }

    [Test]
    public async Task ARejectedRefreshToken_ShouldWriteThatTheSessionEnded()
    {
        TestLog.Arrange("a session near expiry whose refresh token the Identity Service rejects");
        _identity.RejectRefreshTokens = true;
        var secret = await SeedSessionAsync(_bff, accessTokenExpiresIn: TimeSpan.FromSeconds(10));
        var session = await GetSessionAsync(_bff, secret);
        using var client = Client(_bff, secret);

        TestLog.Act("the player calls a proxied route");
        await client.GetAsync("/api/players/me");

        TestLog.Assert("one line naming the session");
        Lines(nameof(BffLog.SessionClosed), session!.SessionId).Should().ContainSingle()
            .Which.Level.Should().Be(LogLevel.Information);
    }

    private List<FakeLogRecord> Lines(string name, string sessionId) =>
        [.. _bff.Services.GetFakeLogCollector().GetSnapshot().Where(record => record.Id.Name == name
            && record.StructuredState != null
            && record.StructuredState.Contains(new KeyValuePair<string, string?>("SessionId", sessionId)))];

    // ── a query stays out of the log ─────────────────────────────────────────────────────────────

    // A query is the player's: a search's text, an avatar's version, the hub's connection. The log names a request by
    // its path; the proxy's own lines ("Proxying to" the address with its query) start at Warning.
    [Test]
    public async Task AProxiedRequest_ShouldWriteNoLineCarryingItsQuery()
    {
        TestLog.Arrange("a signed-in player");
        using var client = Client(_bff, await SeedSessionAsync(_bff));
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

    // ── the session store fails ──────────────────────────────────────────────────────────────────

    [Test]
    public async Task SessionStoreDown_ShouldBe503_WithRetryAfter()
    {
        using var client = Client(_bffWithRedisDown, "any-session-id");

        var response = await client.GetAsync("/api/platform/version");

        await ShouldBeProblem(response, HttpStatusCode.ServiceUnavailable, "General.ServiceUnavailable");
        response.Headers.RetryAfter!.Delta.Should().Be(GlobalExceptionHandler.TransientFailureRetryAfter);
    }

    [Test]
    public async Task Ready_WithTheSessionStoreDown_ShouldBeUnready_ButAlive()
    {
        using var client = Client(_bffWithRedisDown);

        var ready = await client.GetAsync("/ready");
        var health = await client.GetAsync("/health");

        await ShouldBeProblem(ready, HttpStatusCode.ServiceUnavailable, "General.ServiceUnavailable");
        health.StatusCode.Should().Be(HttpStatusCode.OK, "liveness never depends on a dependency");
    }

    // ── helpers ──────────────────────────────────────────────────────────────────────────────────

    // The BFF's environment, as its environment file would give it; the downstream stand-in plays the Identity
    // Service's player routes and the Notification Service's hub.
    private static WebApplicationFactory<Program> CreateBff(
        string redis, string authority, string downstreamUrl, params (string Key, string Value)[] settings)
        => new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:redis", redis);
            builder.UseSetting("Bff:Authority", authority);
            builder.UseSetting("Bff:ClientSecret", "a-test-secret");
            builder.UseSetting("Bff:IdentityUrl", downstreamUrl);
            builder.UseSetting("Bff:ChatUrl", ClosedPort);
            builder.UseSetting("Bff:GameUrl", ClosedPort);
            builder.UseSetting("Bff:NotificationUrl", downstreamUrl);
            builder.UseSetting("Bff:RedirectUri", "https://localhost/signin-oidc");
            builder.UseSetting("Platform:Version", PlatformVersion);
            foreach (var (key, value) in settings)
            {
                builder.UseSetting(key, value);
            }

            builder.ConfigureLogging(logging => logging.AddPlatformTestLogging());
            builder.ConfigureServices(services => services.AddLogging(logging => logging.AddFakeLogging()));
        });

    /// <summary>
    /// A client of the BFF over HTTPS (the OpenIddict client refuses the sign-in flow over plain HTTP outside
    /// Development), with the session cookie and the CSRF header the player SPA would send.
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
            client.DefaultRequestHeaders.Add("Cookie", $"{AuthEndpoints.SessionCookieName}={secret}");
        }

        if (csrf)
        {
            client.DefaultRequestHeaders.Add(CsrfHeaderMiddleware.HeaderName, CsrfHeaderMiddleware.HeaderValue);
        }

        return client;
    }

    /// <summary>The whole sign-in flow, as a browser goes through it; the browser keeps its cookies.</summary>
    private async Task<(HttpClient Browser, string Secret)> SignInAsync()
    {
        var (browser, sessionCookie) = await SignInThroughAsync(_bff, "https://localhost");
        return (browser, sessionCookie.Split(';')[0].Split('=')[1]);
    }

    /// <summary>
    /// The whole sign-in flow through <paramref name="bff"/>, the browser at <paramref name="baseAddress"/>; the browser
    /// keeps its cookies. Returns the session cookie as the BFF set it, its attributes included.
    /// </summary>
    private static async Task<(HttpClient Browser, string SessionCookie)> SignInThroughAsync(
        WebApplicationFactory<Program> bff, string baseAddress)
    {
        var browser = bff.CreateClient(new WebApplicationFactoryClientOptions
        {
            AllowAutoRedirect = false,
            BaseAddress = new Uri(baseAddress)
        });
        using var identityPage = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false });

        var login = await browser.GetAsync("/login");
        login.StatusCode.Should().Be(HttpStatusCode.Redirect, await login.Content.ReadAsStringAsync());
        var authorized = await identityPage.GetAsync(login.Headers.Location);
        var callback = await browser.GetAsync(authorized.Headers.Location);

        callback.StatusCode.Should().Be(HttpStatusCode.Redirect, await callback.Content.ReadAsStringAsync());
        return (browser, callback.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith($"{AuthEndpoints.SessionCookieName}=", StringComparison.Ordinal)));
    }

    private static bool IsSecure(string setCookie) =>
        setCookie.Split(';').Skip(1).Any(attribute => attribute.Trim().Equals("secure", StringComparison.OrdinalIgnoreCase));

    private static async Task<string> SeedSessionAsync(WebApplicationFactory<Program> bff, TimeSpan? accessTokenExpiresIn = null)
    {
        var secret = SessionSecret.Create();
        var session = new BffSession
        {
            SessionId = Guid.CreateVersion7().ToString("N"),
            StoreKey = SessionSecret.StoreKeyOf(secret),
            AccessToken = SessionAccessToken,
            RefreshToken = SessionRefreshToken,
            AccessTokenExpiresAtUtc = DateTimeOffset.UtcNow.Add(accessTokenExpiresIn ?? TimeSpan.FromHours(1)),
            UserId = Guid.CreateVersion7().ToString()
        };

        using var scope = bff.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<ISessionStore>().SaveAsync(session);
        return secret;
    }

    private static async Task<BffSession?> GetSessionAsync(WebApplicationFactory<Program> bff, string secret)
    {
        using var scope = bff.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ISessionStore>().GetAsync(SessionSecret.StoreKeyOf(secret));
    }

    private static async Task ShouldBeProblem(HttpResponseMessage response, HttpStatusCode status, string errorCode)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(status, body);
        var problem = JsonDocument.Parse(body).RootElement;
        problem.GetProperty("errorCode").GetString().Should().Be(errorCode, body);
        problem.GetProperty("traceId").GetString().Should().NotBeNullOrEmpty(body);
    }
}
