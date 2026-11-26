# tbgp-user-bff — AI Agent Instructions

## Project Type
.NET 10 Backend-for-Frontend (BFF) — a thin YARP reverse proxy. Single project, no Domain/Application/Infrastructure layers.

## Domain Responsibility
The only entry point for the user SPA. Holds OAuth tokens server-side (Redis), exposes an HttpOnly session cookie to the browser and proxies REST/WebSocket to downstream services. It stitches no domain data together: the SPA composes its screens from the ordinary routes, and presence, when it comes, lives in the Identity Service — this BFF keeps none.

## Technology Stack
- **Runtime:** .NET 10, C# 14
- **Proxy:** YARP 2.3 (routes/clusters in code, Bearer token propagation transform)
- **Auth:** OpenIddict client 7.7.2 (Authorization Code + PKCE) against the Identity Service
- **Sessions:** Redis via `IDistributedCache` (sliding expiration, server-side token storage), serialized with the platform JSON policy (`AddPlatformJson`)
- **Rate limiting:** `AddPlatformRateLimiting` (Platform.Shared.Web) — fixed windows on `/api`, writes and reads each with a limit of their own, the `RateLimiting` section; avatar reads — a policy of their own (`Proxy/AvatarReads.cs`), as large as the API's reads
- **Logging:** Serilog (console + Seq)
- **Testing:** NUnit 4, FluentAssertions 7, Testcontainers (Redis — the platform's `TestImages`), `Platform.Shared.Testing` (`FakeIdentityServer`, the OIDC authority; `RouteAccess`, `AddPlatformTestRemoteAddress`, `ShouldBeNone`), `Microsoft.Extensions.Diagnostics.Testing` (`FakeLogger`, for the milestone lines), `Microsoft.Extensions.TimeProvider.Testing` (`FakeTimeProvider`)

## Forbidden Patterns
- **Tokens on the frontend** — the browser only ever holds a random secret in a cookie; access/refresh tokens live in Redis only
- **Password grant** — Authorization Code + PKCE only
- **Controllers** — Minimal APIs only
- **Business logic and composites of domain data** — the BFF proxies; it owns no domain
- **try/catch in endpoints** — centralized `IExceptionHandler` via `Platform.Shared.Web`
- **Hardcoded downstream URLs** — service addresses come from configuration

## Architectural Rules
- **Single project:** `TurnBasedGame.UserBffService.Api` (`.Api` suffix — any HTTP API project carries it)
- **Session cookie:** `HttpOnly`, `SameSite=Strict`, `Secure` when the BFF's public address is https; its value is a random secret (`SessionSecret`, 32 bytes) the server does not keep. The session's key in Redis is the secret's SHA-256, and the session's own id (a UUIDv7) is what the logs carry
- **HTTPS by the public address:** the scheme of `Bff:RedirectUri` decides, never the environment's name — https: the session and correlation cookies are `Secure` and OpenIddict takes the sign-in only over https; a local address over plain http (the local stack) lifts both. `Bff:Authority` and `Bff:RedirectUri` are https, or plain http only when local; anything else stops the start. Behind an edge proxy that takes TLS off, `ForwardedHeaders` must trust it, or every sign-in fails (a 500: a deployment error)
- **Key ring:** the Data Protection keys (they protect the sign-in's state between `/login` and `/signin-oidc`) live in Redis under `user-bff:data-protection:keys`, application name `user-bff` (`Auth/KeyRing.cs`), unencrypted by choice (`NullXmlEncryptor`) — that Redis holds the sessions' tokens anyway. The OpenIddict client's encryption and signing keys are ephemeral (in memory, new at each start): with Data Protection they protect nothing
- **Access:** the BFF session is the default authentication scheme and a fallback policy requires it everywhere; an exception declares `.AllowAnonymous()` — only the sign-in flow (`/login`, `/signin-oidc`, `/logout`) and the probes do (in Development the API document too), which `BffAccessTests` holds (`RouteAccess`). Every `/api` request carries `X-CSRF: 1`
- **Avatars:** an `<img>` reads `GET /avatars/{id}?size=&v=`, which the proxy maps onto the Identity Service's `GET /players/{id}/avatar` with the session's token. It lives outside `/api` because an `<img>` sends no header of its own: a session is required, `X-CSRF` is not, only GET is routed, and its limit is a policy of its own (`AvatarReads`). The caching is the Identity Service's (`private, immutable` at the current version). The object storage is no destination of the proxy
- **Request bodies:** at most 64 KB on any route (the platform's default, `RequestLimits`); the one route that takes more declares it as its route's `MaxRequestBodySize` — an avatar's upload (`PUT /api/players/me/avatar`, `ProxyConfig.AvatarUploadBytes`: the Identity Service's own limit of that route, which the platform host's consistency checks hold it equal to). `RequestBodyLimitTests` lists it; a new one goes there
- **Silent refresh:** check access-token expiry before each downstream call; refresh via `TokenService` when within `Bff:RefreshWindow` of expiry. It runs as a step of the proxy pipeline (`SessionAccessTokenMiddleware`), the transform only attaches the token: YARP turns an exception from a transform into a bare 502
- **Time:** "now" comes from the registered `TimeProvider` — a session's token near its expiry, a token response's expiry when it names none; the tests fix it with `FakeTimeProvider` (`TheTokensExpiry_ShouldBeJudgedByTheBffsClock`)
- **Logout:** delete Redis session + revoke refresh token at Identity (`/connect/revoke`) + clear cookie
- **Tests:** one Redis for the run (`TestEnvironment`, a `[SetUpFixture]`) and one fixture at a time (`LevelOfParallelism(1)`); a fixture keeps its sessions under keys of its own, so none cleans after another; a host that needs another state (Redis or the identity provider down, another clock) is a factory of its own
- **The shared checks:** `Platform.Shared.Build` is a global package reference — analyzers as errors, the banned APIs (no `DateTime.UtcNow`, no `Guid.NewGuid` in code), the reference checks, the audit of vulnerable packages
- **Errors:** `UsePlatformWeb()` runs first in the pipeline, right after `UsePlatformRequestLogging()`, so a failure anywhere below it and every bodyless error status (401, 403, 404, 429, 502) answer with `errorCode` + `traceId`
- **Temporary failures:** a session store that cannot be reached is a 503 + `Retry-After`, an Identity Service that cannot be reached during a refresh a 502 with the session kept
- **Settings checked at start:** `Bff` (`UserBffOptionsValidator`; the proxy and the OpenIddict client read the checked options), `Platform:Version`, `RateLimiting`, `ForwardedHeaders`, `ConnectionStrings:redis` — a missing or invalid value stops the start with the key's name
- **Settings:** `appsettings.json` holds only the BFF's behaviour (log levels, the rate limits, `Bff:ClientId`, the session's lifetimes, the console log), and `SettingsTests` keeps it so. The platform's version (`Platform:Version`) is the release's: the platform's compose file gives it, the local stack gives `local`. The deployment's environment — `ConnectionStrings:redis`, the `Bff` addresses, `Bff:Authority`, `Bff:RedirectUri`, `Bff:ClientSecret`, the Seq sink — comes from the environment file (`UsePlatformEnvironmentFile`, the first call after the builder: `/run/secrets/environment.json`, required in Production); the local stack gives the same keys as environment variables. The tests set them on their host
- **Logs:** levels only from `Logging:LogLevel`; explicit lines are source-generated (`Auth/BffLog.cs`): a sign-in, a sign-out, a session ended by a rejected refresh token, a revocation at logout that failed (a Warning). A line names the session by its own id and never carries the cookie's secret or a token
- **A query stays out of the logs:** a request is logged by its path; a query is the player's (a search's text, an avatar's version, the hub's connection token). YARP writes "Proxying to" the address with its query at Information, so the `Yarp` category starts at Warning, and `AProxiedRequest_ShouldWriteNoLineCarryingItsQuery` checks every line — its message, properties, exception and scopes
- **Seq sink:** `Serilog.Sinks.Seq` beside the console sink of `appsettings.json`, named by the environment (`Serilog:WriteTo:Seq`: `Name`, `Args:serverUrl`); required in Production, elsewhere optional — the tests ship their logs nowhere

## Naming Conventions
- Solution: `UserBffService.sln`
- Project: `TurnBasedGame.UserBffService.Api`
- Redis key prefix: `user-bff:` (sessions `user-bff:session:…`, the key ring `user-bff:data-protection:keys`)
- Session cookie: `tbgp.session`

## Endpoints
| Method | Route | Purpose |
|---|---|---|
| `GET` | `/login` | Start Authorization Code + PKCE flow |
| `GET` | `/signin-oidc` | OAuth callback (store tokens, set cookie) |
| `POST` | `/logout` | Delete session + revoke + clear cookie |
| `GET` | `/api/platform/version` | The platform (bundle) version from `Platform:Version`; a session required |
| `GET` | `/version`, `/health`, `/ready` | This BFF's own build version + probes (the image's `HEALTHCHECK` runs the BFF with `--healthcheck`, which asks its `/ready` — `ReadinessProbe`, the first statement of `Program.cs`) |
| `*` | `/api/players/**`, `/api/conversations/**`, `/api/invites/**`, `/api/sessions/**`, `/hubs/notifications/**` | YARP proxy |
| `GET` | `/avatars/{id}?size=&v=` | YARP proxy → Identity `GET /players/{id}/avatar` (a session, no `X-CSRF`, its own limit) |

## Commits & versioning
- `type(scope): description`, single line, no body, no co-author. Scope = the area in this repo: `auth`, `proxy`, `config`, `logging`, `versioning`, `fixtures`, `docker`, `workflows`, `deps`, `release`; a document — `readme`, `claude`, `changelog`, and `comments`.
- **The pull request's checks** (`.github/workflows/pr-pipeline.yml`, on a pull request to `develop` or `main`): restore, gitleaks over the pull request's commits (the platform's text rules from the shared checks' package, extending `.gitleaks.toml`; the image pinned by digest), build, the format gate (whitespace, style, analyzers), the tests. The SDK is the one `global.json` names, in CI and in the image too.
- Own SemVer in `<VersionPrefix>` (`Directory.Build.props`) + `CHANGELOG.md`. Every merge to `main` releases the service: `.github/workflows/main-pipeline.yml` runs the gate again, builds the image from the `Dockerfile` (two stages; the package-feed token is a BuildKit secret), pushes it to GHCR (tags: the version and `sha-<commit>`) and tags the merge commit `vX.Y.Z` (annotated, naming the image digest), then publishes the version's release page on GitHub (its `CHANGELOG.md` section, the image by digest, the changes since the version before); a version already tagged, or without a changelog section, stops it before anything is published — so every merge to `main` carries a new version, a dependency-only change included. Merges to `develop` are not tagged; changes gather under `## [Unreleased]`.
- `Platform:Version` is the **platform** release version, not this BFF's: the platform's compose file gives it, cut by the owner with a platform release — no release of this BFF follows from it.

## Build & Test Commands
```bash
dotnet build UserBffService.sln
dotnet test UserBffService.sln
dotnet format UserBffService.sln
```