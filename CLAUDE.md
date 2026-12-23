# tbgp-user-bff — AI Agent Instructions

## Project Type
.NET 10 Backend-for-Frontend (BFF) — a thin YARP reverse proxy. Single project, no Domain/Application/Infrastructure layers.

## Domain Responsibility
The only entry point for the user SPA. Holds OAuth tokens server-side (Redis), exposes an HttpOnly session cookie to the browser and proxies REST/WebSocket to downstream services. It stitches no domain data together: the SPA composes its screens from the ordinary routes, and presence, when it comes, lives in the Identity Service — this BFF keeps none.

## Technology Stack
- **Runtime:** .NET 10, C# 14
- **The BFF's mechanics:** `Platform.Shared.Bff` — the sign-in (OpenIddict client 7.7.2, Authorization Code + PKCE)
  against the Identity Service, the session in Redis (an idle time the player's own requests renew, server-side token
  storage, the platform JSON policy), the silent refresh, the CSRF header, the sign-out, the key ring, the release
  version; it brings YARP 2.3
- **Proxy:** YARP — this BFF's routes and clusters in code (`Proxy/ProxyConfig.cs`)
- **Rate limiting:** `AddPlatformRateLimiting` (Platform.Shared.Web) — fixed windows on `/api`, writes and reads each with a limit of their own, the `RateLimiting` section; avatar reads — a policy of their own per player (`Proxy/AvatarReads.cs`, the player read by the platform's `TokenSubject.Of`), as large as the API's reads
- **Logging:** Serilog (console + Seq)
- **Testing:** NUnit 4, FluentAssertions 7, Testcontainers (Redis — the platform's `TestImages`), `Platform.Shared.Testing` (`FakeIdentityServer`, the OIDC authority; `RouteAccess`, `ShouldBeNone`, `ShouldBeProblemAsync` — an error answer's status, code and trace id; `ApiDocumentChecks` — the API document names every answer), `Microsoft.Extensions.Diagnostics.Testing` (`FakeLogger`, for the lines a query must stay out of), MassTransit's test harness (the bus in memory, for `AccountSessionsEndTests`)

## Forbidden Patterns
- **Tokens on the frontend** — the browser only ever holds a random secret in a cookie; access/refresh tokens live in Redis only
- **Password grant** — Authorization Code + PKCE only
- **Controllers** — Minimal APIs only
- **Business logic and composites of domain data** — the BFF proxies; it owns no domain
- **try/catch in endpoints** — centralized `IExceptionHandler` via `Platform.Shared.Web`
- **Hardcoded downstream URLs** — service addresses come from configuration

## Architectural Rules
- **Single project:** `TurnBasedGame.UserBffService.Api` (`.Api` suffix — any HTTP API project carries it)
- **The mechanics are the platform's package:** `AddPlatformBff(configuration, UserBffApplication.Definition)`,
  `UsePlatformBff()`, `MapPlatformBffSignIn()`, `MapPlatformBffProxy()` — the session scheme and its policy, the
  sign-in, the token's refresh and its propagation, CSRF, the key ring, `Platform:Version`; the package's own tests prove
  them, this BFF's tests hold what it adds (its routes, the avatars, its limits, its names). Nothing of the mechanics is
  copied here. `UserBffApplication.Definition` names it — `user-bff` in Redis, the cookie `tbgp.session`: what a
  deployment already holds, so it stays
- **Session cookie:** `HttpOnly`, `SameSite=Strict`, `Secure` when the BFF's public address is https; its value is a random secret (`SessionSecret`, 32 bytes) the server does not keep. The session's key in Redis is the secret's SHA-256, and the session's own id (a UUIDv7) is what the logs carry
- **The session's idle time:** `Bff:SessionSlidingExpiration` (an hour), renewed only by the player's own requests — not by one the app marks as its own (`X-Background: 1`: a refresh on a timer, the hub's negotiation), not by the hub's connection, not by a token's refresh. The player app sets no cap from the sign-in (`Bff:SessionAbsoluteExpiration`) and no new sign-in each time (`BffApplication.SignsInAnewEachTime`), so a hub's connection is checked at its start only
- **HTTPS by the public address:** the scheme of `Bff:RedirectUri` decides, never the environment's name — https: the session and correlation cookies are `Secure` and OpenIddict takes the sign-in only over https; a local address over plain http (the local stack) lifts both. `Bff:Authority` and `Bff:RedirectUri` are https, or plain http only when local; anything else stops the start. Behind an edge proxy that takes TLS off, `ForwardedHeaders` must trust it, or every sign-in fails (a 500: a deployment error)
- **Key ring:** the Data Protection keys (they protect the sign-in's state between `/login` and `/signin-oidc`) live in Redis under `user-bff:data-protection:keys`, application name `user-bff` (the package's `KeyRing`), unencrypted by choice — that Redis holds the sessions' tokens anyway. The OpenIddict client's encryption and signing keys are ephemeral (in memory, new at each start): with Data Protection they protect nothing
- **Access:** the BFF session is the default authentication scheme and a fallback policy requires it everywhere; an exception declares `.AllowAnonymous()` — only the sign-in flow (`/login`, `/signin-oidc`, `/logout`, `/signout-callback-oidc`), the probes and, where the deployment publishes it, the API document do, which `BffAccessTests` holds (`RouteAccess`). Every `/api` request carries `X-CSRF: 1`
- **The API document:** `MapPlatformOpenApi()` publishes `/openapi/v1.json` and the page that reads it only where the deployment sets `Diagnostics:ApiDocument` (whatever the environment's name). The process registers it (`AddOpenApi(o => o.UsePlatformDocument(…))`): every route of the BFF's own is a described handler, named (`WithName`) and tagged, its success typed (`TypedResults`); and the platform's package puts in every route the proxy carries, read from the services' documents under the path the app calls, asking for the session's cookie and `X-CSRF` — so its page (Scalar, `/scalar/v1`) calls them with the app's session. `TheDocument_ShouldKeepThePlatformsForm` holds it (`ApiDocumentChecks`), every service's stand-in serving a document
- **Avatars:** an `<img>` reads `GET /avatars/{id}?size=&v=`, which the proxy maps onto the Identity Service's `GET /players/{id}/avatar` with the session's token. It lives outside `/api` because an `<img>` sends no header of its own: a session is required, `X-CSRF` is not, only GET is routed, and its limit is a policy of its own (`AvatarReads`). The caching is the Identity Service's (`private, immutable` at the current version). The object storage is no destination of the proxy
- **Request bodies:** at most 64 KB on any route (the platform's default, `RequestLimits`); the one route that takes more declares it as its route's `MaxRequestBodySize` — an avatar's upload (`PUT /api/players/me/avatar`, `ProxyConfig.AvatarUploadBytes`: the Identity Service's own limit of that route, which the platform host's consistency checks hold it equal to). `RequestBodyLimitTests` lists it; a new one goes there
- **Silent refresh:** the package checks the access token's expiry before each downstream call and refreshes it within `Bff:RefreshWindow` of expiry, one refresh per session at a time; the expiry is the token response's `expires_in`, else the token's own `exp`, else the sign-in or refresh fails as the identity provider's fault (502). It runs as a step of the proxy pipeline, the transform only attaches the token: YARP turns an exception from a transform into a bare 502. The browser's cookies, the session's secret among them, stay here: a service knows the player by the token
- **Time:** "now" comes from the registered `TimeProvider` — whether a session's token is near its expiry
- **Logout:** delete Redis session + revoke refresh token at Identity (`/connect/revoke`) + clear cookie + end the Identity Service's own sign-in (RP-Initiated Logout: a redirect to its end-session endpoint, back to `/signout-callback-oidc`, `Bff:PostLogoutRedirectUri`; `/?signOutError=Bff.SignOutIncomplete` when it cannot be reached), so signing in again in the same browser asks for the password
- **An account's access taken away:** `AccountAccessEndedConsumer` ends every session of the account on the Identity Service's events (ban, closed account, what it signs in with changed) — the bus for a process with no database (`AddPlatformMassTransitConsumers`), no inbox: ending sessions twice changes nothing; `AccountSessionsEndTests`
- **Tests:** one Redis for the run (`TestEnvironment`, a `[SetUpFixture]`) and one fixture at a time (`LevelOfParallelism(1)`); a fixture keeps its sessions under keys of its own, so none cleans after another; a host that needs other settings (a lower limit) is a factory of its own
- **The shared checks:** `Platform.Shared.Build` is a global package reference — analyzers as errors, the C# style (a file-scoped namespace and braces as errors, `var` and a primary constructor suggested; the restore's settings in `Directory.Packages.props` and `.editorconfig` the platform's text — a restore and an editor read no package, the build checks both), the banned APIs (no `DateTime.UtcNow`, no `Guid.NewGuid` in code), the reference checks, the audit of vulnerable packages
- **Errors:** `UsePlatformWeb()` runs first in the pipeline, right after `UsePlatformRequestLogging()`, so a failure anywhere below it and every bodyless error status (401, 403, 404, 429, 502) answer with `errorCode` + `traceId`
- **Temporary failures:** a session store that cannot be reached is a 503 + `Retry-After`, an Identity Service that cannot be reached during a refresh a 502 with the session kept
- **Settings checked at start:** `Bff` — the services' addresses (`UserBffOptions`, `UserBffOptionsValidator`; the proxy reads the checked options) and the sign-in's and session's keys (the package's `BffOptions`), `Platform:Version`, `RateLimiting`, `ForwardedHeaders`, `ConnectionStrings:redis`, `RabbitMQ:Host`, `Messaging:Retry` — a missing or invalid value stops the start with the key's name
- **Settings:** `appsettings.json` holds only the BFF's behaviour (log levels, the rate limits, `Bff:ClientId`, the session's lifetimes, the bus's retry ladder `Messaging:Retry`, the console log), and `SettingsTests` keeps it so. The platform's version (`Platform:Version`) is the release's: the platform's compose file gives it, the local stack gives `local`. The deployment's environment — `ConnectionStrings:redis`, `RabbitMQ:Host`, the `Bff` addresses, `Bff:Authority`, `Bff:RedirectUri`, `Bff:PostLogoutRedirectUri`, `Bff:ClientSecret`, the Seq sink, and what the process shows a developer (`Diagnostics:ApiDocument`, `Diagnostics:StackTraces`, off without them), `Telemetry:Endpoint` (where its spans and metrics go — none without it) — comes from the environment file (`UsePlatformEnvironmentFile`, the first call after the builder: `/run/secrets/environment.json`, read when it exists — a deployment without it stops at the first key its settings' check misses, `EnvironmentFileTests`); the local stack gives the same keys as environment variables. The tests set them on their host
- **Logs:** levels only from `Logging:LogLevel`; the package's explicit lines are source-generated: a sign-in, a refused sign-in (a Warning), a sign-out, a session ended by a rejected refresh token, a revocation at logout that failed (a Warning), an account's sessions ended. A line names the session by its own id and never carries the cookie's secret or a token
- **A query stays out of the logs:** a request is logged by its path; a query is the player's (a search's text, an avatar's version, the hub's connection token). YARP writes "Proxying to" the address with its query at Information, so the `Yarp` category starts at Warning, and `AProxiedRequest_ShouldWriteNoLineCarryingItsQuery` checks every line — its message, properties, exception and scopes. OpenIddict's client writes each request of a sign-in or a refresh at Information, its parameters with it (the PKCE verifier among them), so the `OpenIddict` category starts at Warning too (`SettingsTests.OpenIddictsLines_ShouldStartAtWarning`)
- **Seq sink:** `Serilog.Sinks.Seq` beside the console sink of `appsettings.json`, named by the environment (`Serilog:WriteTo:Seq`: `Name`, `Args:serverUrl`); used when the configuration names it, its address then an absolute http or https one, in any environment — the tests ship their logs nowhere

## Naming Conventions
- Solution: `UserBffService.sln`
- Project: `TurnBasedGame.UserBffService.Api`
- Redis key prefix: `user-bff:` (sessions `user-bff:sessions:…`, the account index `user-bff:account:{id}:sessions`, the key ring `user-bff:data-protection:keys`)
- Session cookie: `tbgp.session`

## Endpoints
| Method | Route | Purpose |
|---|---|---|
| `GET` | `/login` | Start Authorization Code + PKCE flow |
| `GET` | `/signin-oidc` | OAuth callback (store tokens, set cookie); a refused sign-in → `/?signInError=…` |
| `POST` | `/logout` | Delete session + revoke + end the sign-in at Identity (redirect to its end session endpoint) |
| `GET` | `/signout-callback-oidc` | The Identity Service's return once it ended its sign-in → the app |
| `GET` | `/api/platform/version` | The platform (bundle) version from `Platform:Version` (`PlatformReleaseDto`); a session required |
| `GET` | `/version`, `/health`, `/ready` | This BFF's own build version — the commit the SDK's Source Link stamps, `VersionTests` — + probes (the image's `HEALTHCHECK` runs the BFF with `--healthcheck`, which asks its `/ready` — `ReadinessProbe`, the first statement of `Program.cs`) |
| `GET` | `/openapi/v1.json`, `/scalar/v1` | The API document and the page that reads it — only where the deployment publishes them (`Diagnostics:ApiDocument`); anonymous |
| `*` | `/api/players/**`, `/api/accounts/**`, `/api/conversations/**`, `/api/invites/**`, `/api/sessions/**`, `/hubs/notifications/**` | YARP proxy (`/api/players/**` → Identity `/players/**` — the player; `/api/accounts/**` → Identity `/accounts/**` — the caller's own account) |
| `GET` | `/avatars/{id}?size=&v=` | YARP proxy → Identity `GET /players/{id}/avatar` (a session, no `X-CSRF`, its own limit) |

## Commits & versioning
- `type(scope): description`, single line, no body, no co-author. Scope = the area in this repo: `auth`, `proxy`, `config`, `logging`, `versioning`, `fixtures`, `docker`, `workflows`, `deps`, `release`; a document — `readme`, `claude`, `changelog`, and `comments`.
- **The pull request's checks** (`.github/workflows/pr-pipeline.yml`, on a pull request to `develop` or `main` — the platform's own, one for every process: `process-pr.yml` of the organization's `.github`, called by its commit; the job `checks / build-test-format`, required by the branch's ruleset): restore (the platform's packages read with the run's own token), gitleaks over the pull request's commits (the platform's text rules from the shared checks' package, extending `.gitleaks.toml`; the image pinned by digest), build, the format gate (whitespace, style, analyzers), the tests, and on a pull request to `main` the version its merge would release, as the release checks it (the call names the release's project). The SDK is the one `global.json` names, in CI and in the image too. Every action a workflow calls is pinned by its commit, its version in a comment, which Dependabot moves on (`.github/dependabot.yml`).
- Own SemVer in `<VersionPrefix>` (`Directory.Build.props`) + `CHANGELOG.md`. Every merge to `main` releases the service: `.github/workflows/main-pipeline.yml` — the organization's `process-main.yml`, called by its commit — runs the gate again with a token that only reads, builds the image from the `Dockerfile` (two stages; the run's token for the package feeds is a BuildKit secret), pushes it to GHCR (tags: the version and `sha-<commit>`) with the attestation of its build (`actions/attest`, kept by GitHub — `gh attestation verify oci://<image>@<digest> --owner turn-based-game-platform`) and tags the merge commit `vX.Y.Z` (annotated, naming the image digest), then publishes the version's release page on GitHub (its `CHANGELOG.md` section, the image by digest, the changes since the version before). A version tagged on another commit, one not above the last, one without its changelog section or one whose section before is not the last release (GitHub keeps one pending run of a release and drops the one before it for the next, so a release that never ran is run first) stops it before anything is published — so every merge to `main` carries a new version, a dependency-only change included; a run again on the commit of its own tag finishes a release cut short (only a missing page is made). Merges to `develop` are not tagged; changes gather under `## [Unreleased]`.
- `Platform:Version` is the **platform** release version, not this BFF's: the platform's compose file gives it, cut by the owner with a platform release — no release of this BFF follows from it.

## Build & Test Commands
```bash
dotnet build UserBffService.sln
dotnet test UserBffService.sln
dotnet format UserBffService.sln
```