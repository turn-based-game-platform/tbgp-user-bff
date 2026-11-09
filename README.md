# User BFF

Backend-for-Frontend for the Turn-Based Game Platform user SPA. A thin YARP reverse proxy that holds OAuth tokens server-side (Redis) and exposes only an HttpOnly session cookie to the browser.

## Stack

- **Runtime:** .NET 10, C# 14
- **Proxy:** YARP 2.3
- **Auth:** OpenIddict client (Authorization Code + PKCE) against the Identity Service
- **Sessions:** Redis (sliding expiration, server-side token storage)
- **Rate limiting:** fixed windows on `/api`, writes and reads each with a limit of their own (`RateLimiting` section)
- **Logging:** Serilog (console + Seq)
- **Testing:** NUnit 4, FluentAssertions 7, Testcontainers (Redis)

## Architecture

A BFF is a thin proxy — **single project**, no Domain/Application/Infrastructure layers (blueprint §21). It stitches no domain data together: the SPA composes its screens from the ordinary routes.

| Folder | Responsibility |
|---|---|
| `Auth/` | OpenIddict client flow, Redis session store, token refresh/revoke, login/logout endpoints |
| `Proxy/` | YARP routes/clusters, the step obtaining the session's token, Bearer token propagation transform |
| `Versioning/` | `/api/platform/version` (the platform release version for the SPA) |

## Auth Flow (blueprint §12.1-12.2)

1. Browser → `/login` → OpenIddict challenge → Identity Service `/connect/authorize` (PKCE)
2. Identity issues code → BFF exchanges at `/connect/token` → access + refresh token
3. BFF stores tokens in **Redis** under the SHA-256 of a new random secret (sliding expiration 1h); the session's own id is a UUIDv7, the value the logs carry
4. Browser gets only the secret, in an `HttpOnly + SameSite=Strict` cookie
5. BFF attaches `Bearer` access token to downstream calls (YARP transform)
6. Silent refresh: BFF uses refresh token when access token nears expiry
7. Logout: BFF deletes Redis session + calls `/connect/revoke` + clears cookie

## Routes (spec §6.2)

| Route | Proxied To |
|---|---|
| `/api/players/**` | Identity Service |
| `/api/conversations/**`, `/api/invites/**` | Chat Service |
| `/api/sessions/**` | Game Service |
| `/hubs/notifications/**` | Notification Service (SignalR, negotiation included) |
| `/media/**` | MinIO (read passthrough) |
| `/api/platform/version` | First-party, a session required (`Platform:Version` config) |

Every route needs a session unless it declares otherwise; `/login`, `/signin-oidc`, `/logout` and the process's own `/health`, `/ready`, `/version` are anonymous. Every `/api` request carries `X-CSRF: 1`.

## Build & Test

```bash
dotnet build UserBffService.sln
dotnet test UserBffService.sln
```

## License

AGPLv3