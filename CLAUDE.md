# tbgp-user-bff — AI Agent Instructions

## Project Type
.NET 10 Backend-for-Frontend (BFF) — thin YARP reverse proxy + composite aggregation. Single project, no Domain/Application/Infrastructure layers.

## Domain Responsibility
The only entry point for the user SPA. Holds OAuth tokens server-side (Redis), exposes an HttpOnly session cookie to the browser, proxies REST/WebSocket to downstream services, aggregates the player dashboard, and **owns presence**: a Redis sorted set `presence:online` (member = userId, score = last-seen unix-ms), written on login and on every authenticated request; online = seen within `PresenceWindow` (120 s).

## Technology Stack
- **Runtime:** .NET 10, C# 14
- **Proxy:** YARP 2.3 (routes/clusters in code, Bearer token propagation transform)
- **Auth:** OpenIddict client 7.7.2 (Authorization Code + PKCE) against the Identity Service
- **Sessions:** Redis via `IDistributedCache` (sliding expiration, server-side token storage), serialized with the platform JSON policy (`AddPlatformJson`)
- **Rate limiting:** `AddPlatformRateLimiting` (Platform.Shared.Web) — fixed-window on write endpoints, configurable via `RateLimiting` section
- **Logging:** Serilog (console + Seq)
- **Testing:** NUnit 4, FluentAssertions 7, Testcontainers (Redis)

## Forbidden Patterns
- **Tokens on the frontend** — the browser only ever sees a `SessionId` cookie; access/refresh tokens live in Redis only (blueprint §12.1)
- **Password grant** — Authorization Code + PKCE only
- **Controllers** — Minimal APIs only
- **Business logic** — the BFF aggregates and proxies; it owns no domain
- **try/catch in endpoints** — centralized `IExceptionHandler` via `Platform.Shared.Web`
- **Hardcoded downstream URLs** — service addresses come from configuration

## Architectural Rules
- **Single project:** `TurnBasedGame.UserBffService.Api` (`.Api` suffix — any HTTP API project carries it, blueprint §21)
- **Session cookie:** `HttpOnly`, `Secure`, `SameSite=Strict`
- **Silent refresh:** check access-token expiry before each downstream call; refresh via `TokenService` when within 60s of expiry
- **Logout:** delete Redis session + revoke refresh token at Identity (`/connect/revoke`) + clear cookie
- **Composite endpoints:** timeout + fallback; a failing downstream service degrades gracefully (`degraded` flag + `unavailableServices` list)
- **Seq sink:** `Serilog.Sinks.Seq` in addition to console; `serverUrl` configurable via env var

## Naming Conventions
- Solution: `UserBffService.sln`
- Project: `TurnBasedGame.UserBffService.Api`
- Redis key prefix: `user-bff:`
- Session cookie: `tbgp.session`

## Endpoints
| Method | Route | Purpose |
|---|---|---|
| `GET` | `/login` | Start Authorization Code + PKCE flow |
| `GET` | `/signin-oidc` | OAuth callback (store tokens, set cookie) |
| `POST` | `/logout` | Delete session + revoke + clear cookie |
| `GET` | `/api/dashboard` | Composite dashboard (presence + Identity + Chat + Game) |
| `GET` | `/api/players/online` | Composite: presence set → Identity `/players/by-ids` (wins over the `/api/players/**` proxy) |
| `GET` | `/api/platform/version` | Anonymous — the platform (bundle) version from `Platform:Version` |
| `GET` | `/version`, `/health`, `/ready` | This BFF's own build version + probes |
| `*` | `/api/**`, `/hubs/notifications`, `/media/**` | YARP proxy |

## Commits & versioning
- `type(scope): description`, single line, no body, no co-author. Scope = the area in this repo: `auth`, `proxy`, `dashboard`, `presence`, `versioning`, `deps`, `release`.
- Own SemVer in `<VersionPrefix>` (`Directory.Build.props`) + `CHANGELOG.md` + git tag `vX.Y.Z` when a feature/fix lands; a dependency-only bump goes under `### Dependencies` without a version bump.
- `Platform:Version` (appsettings) is the **platform** release version — set manually by the owner when a platform release is declared; it is not this BFF's version.

## Build & Test Commands
```bash
dotnet build UserBffService.sln
dotnet test UserBffService.sln
dotnet format UserBffService.sln
```