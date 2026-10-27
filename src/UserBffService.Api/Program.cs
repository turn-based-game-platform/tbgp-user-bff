using OpenIddict.Client;
using Platform.Shared.Caching;
using Platform.Shared.Web;
using Serilog;
using TurnBasedGame.UserBffService.Api;
using TurnBasedGame.UserBffService.Api.Auth;
using TurnBasedGame.UserBffService.Api.Dashboard;
using TurnBasedGame.UserBffService.Api.Players;
using TurnBasedGame.UserBffService.Api.Proxy;
using TurnBasedGame.UserBffService.Api.Versioning;
using Yarp.ReverseProxy.Transforms;

LoggingExtensions.ConfigurePlatformBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    builder.UsePlatformSerilog();

    builder.Services.AddEndpointsApiExplorer();
    builder.Services.AddPlatformOpenApi();

    // The one platform JSON policy for every channel here — HTTP, the server-side session store and the
    // Redis cache. A central override, if ever needed, goes here and nowhere else.
    builder.Services.AddPlatformJson();
    builder.Services.AddPlatformWeb();
    builder.Services.AddPlatformRateLimiting(builder.Configuration);

    // Strongly-typed BFF configuration (downstream URLs, auth, session).
    builder.Services.AddOptions<UserBffOptions>()
        .Bind(builder.Configuration.GetSection(UserBffOptions.SectionName))
        .ValidateOnStart();
    var bffOptions = builder.Configuration.GetSection(UserBffOptions.SectionName).Get<UserBffOptions>()
        ?? throw new InvalidOperationException("Bff configuration section is required.");

    // Platform release version (the product bundle) served to the SPA; separate from this BFF's own
    // build version. Source of truth is the platform BOM (release-train.md); set per deploy.
    builder.Services.AddOptions<PlatformOptions>()
        .Bind(builder.Configuration.GetSection(PlatformOptions.SectionName))
        .ValidateOnStart();

    // Shared Redis: one pooled connection serving IDistributedCache (server-side BFF
    // sessions, sliding expiration) and IConnectionMultiplexer (sorted-set presence).
    // Aspire injects ConnectionStrings:redis; Redis:ConnectionString (appsettings) is the
    // non-Aspire fallback.
    builder.Services.AddPlatformRedis(builder.Configuration);
    builder.Services.AddScoped<ISessionStore, RedisSessionStore>();
    builder.Services.AddScoped<IPresenceTracker, PresenceTracker>();
    // Scoped: TokenService depends on the scoped OpenIddictClientService.
    builder.Services.AddScoped<ITokenService, TokenService>();

    // OpenIddict client: Authorization Code + PKCE against the Identity Service.
    builder.Services.AddOpenIddict()
        .AddClient(options =>
        {
            options.AllowAuthorizationCodeFlow();

            // Client-only BFF: no token database. State tokens are protected via
            // Data Protection (below), so token storage must be disabled.
            options.DisableTokenStorage();

            options.AddDevelopmentEncryptionCertificate()
                   .AddDevelopmentSigningCertificate();

            var aspNetCore = options.UseAspNetCore()
                .EnableRedirectionEndpointPassthrough();

            // Local dev runs over HTTP (identity on http://localhost); production
            // must keep the HTTPS transport requirement for the challenge flow.
            if (builder.Environment.IsDevelopment())
            {
                aspNetCore.DisableTransportSecurityRequirement();

                // The correlation cookie is marked Secure by default, so a browser
                // (or test client) over plain HTTP would never send it back, breaking
                // the state validation on /signin-oidc (OpenIddict error ID2129).
                aspNetCore.Configure(o => o.CookieBuilder.SecurePolicy = CookieSecurePolicy.None);
            }

            options.UseSystemNetHttp();

            // State tokens protected via Data Protection (no DB needed in the BFF).
            options.UseDataProtection();

            options.AddRegistration(new OpenIddictClientRegistration
            {
                Issuer = new Uri(bffOptions.Authority, UriKind.Absolute),
                ClientId = bffOptions.ClientId,
                ClientSecret = bffOptions.ClientSecret,
                RedirectUri = new Uri(bffOptions.RedirectUri, UriKind.Absolute),
                Scopes = { "openid", "profile", "offline_access" }
            });
        });

    // YARP reverse proxy with Bearer token propagation.
    var (routes, clusters) = ProxyConfig.Build(bffOptions);
    builder.Services.AddReverseProxy()
        .LoadFromMemory(routes, clusters)
        .AddTransforms(context =>
        {
            context.AddRequestTransform(async ctx =>
            {
                var transform = ctx.HttpContext.RequestServices
                    .GetRequiredService<TokenPropagationTransform>();
                await transform.ApplyAsync(ctx);
            });
        });
    builder.Services.AddScoped<TokenPropagationTransform>();

    builder.Services.AddHttpClient("dashboard");

    var app = builder.Build();

    if (app.Environment.IsDevelopment())
    {
        app.UsePlatformSwagger();
    }

    app.UsePlatformRequestLogging();

    app.UseAuthentication();
    app.UseAuthorization();
    app.UsePlatformRateLimiting();

    app.MapAuthEndpoints();
    app.MapDashboardEndpoints();
    app.MapOnlinePlayersEndpoints();
    app.MapPlatformReleaseVersionEndpoints();
    app.MapPlatformVersion("user-bff");
    app.MapReverseProxy();

    app.UsePlatformWeb();

    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Application terminated unexpectedly");
}
finally
{
    Log.CloseAndFlush();
}

/// <summary>
/// Exposed for integration tests (WebApplicationFactory).
/// </summary>
public partial class Program { }
