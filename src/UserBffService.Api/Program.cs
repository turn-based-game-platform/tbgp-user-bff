using Microsoft.Extensions.Options;
using Platform.Shared.Bff;
using Platform.Shared.Messaging;
using Platform.Shared.Web;
using Serilog;
using TurnBasedGame.UserBffService.Api;
using TurnBasedGame.UserBffService.Api.Proxy;
using TurnBasedGame.UserBffService.Api.Sessions;
using TurnBasedGame.UserBffService.Api.Versioning;
using Yarp.ReverseProxy.Configuration;

// A container's health check runs this program with --healthcheck: it asks the running process's /ready and exits
// before anything below starts.
if (await ReadinessProbe.RunIfAskedAsync(args) is { } exitCode)
{
    return exitCode;
}

LoggingExtensions.ConfigurePlatformBootstrapLogger();

try
{
    var builder = WebApplication.CreateBuilder(args);

    // First: the deployment's environment (addresses, connection strings, secrets) is the last configuration layer,
    // and every registration below reads its settings when it is added.
    builder.UsePlatformEnvironmentFile();

    builder.UsePlatformSerilog();

    builder.Services.AddOpenApi(options => options.UsePlatformDocument(
        "Player app's BFF",
        "Everything the player app calls: its sign-in and sign-out, the platform's release, and every route of the services " +
        "the BFF proxies, under the paths the app calls them by — each asking for the session's cookie and, under /api, " +
        "the CSRF header.",
        new Dictionary<string, string>
        {
            [PlatformVersionEndpoints.Tag] = "The platform's release the app runs on, for the app to show."
        }));

    // The one platform JSON policy for every channel here — HTTP and the server-side session store.
    builder.Services.AddPlatformJson();
    builder.Services.AddPlatformWeb();
    builder.Services.AddPlatformRateLimiting(builder.Configuration);
    builder.Services.AddAvatarReadLimit();

    // The addresses of the services behind the proxy, in the Bff section beside the sign-in's keys.
    builder.Services.AddOptions<UserBffOptions>()
        .Bind(builder.Configuration.GetSection(UserBffOptions.SectionName))
        .ValidateOnStart();
    builder.Services.AddSingleton<IValidateOptions<UserBffOptions>, UserBffOptionsValidator>();

    // The BFF's mechanics: the sign-in, the session in Redis behind the cookie's secret (the default scheme, required
    // everywhere), the token refreshed in silence and attached to every proxied request, the key ring in Redis, the
    // platform's version. The routes it proxies are its own.
    builder.Services.AddPlatformBff(builder.Configuration, UserBffApplication.Definition);

    // The Identity Service's events that take an account's access away end every session it holds here at once. No
    // database: ending a session twice changes nothing.
    builder.Services.AddPlatformMassTransitConsumers(builder.Configuration, bus => bus.AddConsumer<AccountAccessEndedConsumer>());

    builder.Services.AddSingleton<IProxyConfigProvider>(services =>
    {
        var (routes, clusters) = ProxyConfig.Build(services.GetRequiredService<IOptions<UserBffOptions>>().Value);
        return new InMemoryConfigProvider(routes, clusters);
    });

    var app = builder.Build();

    app.UsePlatformRequestLogging();

    // The error middleware first, so a failure anywhere below (the session store, the proxy, an endpoint) and
    // every bodyless error status (401, 403, 404, 429, 502) answer with the platform problem body.
    app.UsePlatformWeb();

    // The API document and the page that reads it, where the deployment publishes them (Diagnostics:ApiDocument) —
    // anonymous: the page is served ahead of the BFF's session.
    app.MapPlatformOpenApi();

    app.UsePlatformBff();
    app.UsePlatformRateLimiting();

    app.MapPlatformBffSignIn();
    app.MapPlatformReleaseVersionEndpoints();
    app.MapPlatformVersion("user-bff");
    app.MapPlatformBffProxy();

    app.Run();
}
catch (Exception ex)
{
    Log.Fatal(ex, "Application terminated unexpectedly");

    // Rethrow so the process exits with a failure code: swallowed, a crash at startup would look like a
    // clean exit, and the orchestrator would not restart the service.
    throw;
}
finally
{
    Log.CloseAndFlush();
}

return 0;

/// <summary>
/// Exposed for integration tests (WebApplicationFactory).
/// </summary>
public partial class Program { }
