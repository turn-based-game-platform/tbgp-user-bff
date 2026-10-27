# User BFF

Backend-for-Frontend for the Turn-Based Game Platform user SPA. A thin YARP reverse proxy + composite aggregation service that holds OAuth tokens server-side (Redis) and exposes only an HttpOnly session cookie to the browser.

## Stack

- **Runtime:** .NET 10, C# 14
- **Proxy:** YARP 2.3
- **Auth:** OpenIddict client (Authorization Code + PKCE) against the Identity Service
- **Sessions:** Redis (sliding expiration, server-side token storage)
- **Rate limiting:** fixed-window on write endpoints (`/api` POST/PUT/DELETE), configurable via `RateLimiting` section
- **Logging:** Serilog (console + Seq)
- **Testing:** NUnit 4, FluentAssertions 7, Testcontainers (Redis)

## Architecture

A BFF is a thin proxy + aggregation service — **single project**, no Domain/Application/Infrastructure layers (blueprint §21).

| Folder | Responsibility |
|---|---|
| `Auth/` | OpenIddict client flow, Redis session store, token refresh/revoke, login/logout endpoints |
| `Proxy/` | YARP routes/clusters + Bearer token propagation transform |
| `Dashboard/` | Composite `/api/dashboard` endpoint (parallel downstream calls) |
| `Players/` | Composite `/api/players/online` (presence set → Identity profiles) |
| `Versioning/` | `/api/platform/version` (the platform release version for the SPA) |

## Auth Flow (blueprint §12.1-12.2)

1. Browser → `/login` → OpenIddict challenge → Identity Service `/connect/authorize` (PKCE)
2. Identity issues code → BFF exchanges at `/connect/token` → access + refresh token
3. BFF stores tokens in **Redis** keyed by random `SessionId` (sliding expiration 1h)
4. Browser gets only `SessionId` in `HttpOnly + SameSite=Strict` cookie
5. BFF attaches `Bearer` access token to downstream calls (YARP transform)
6. Silent refresh: BFF uses refresh token when access token nears expiry
7. Logout: BFF deletes Redis session + calls `/connect/revoke` + clears cookie

## Routes (spec §6.2)

| Route | Proxied To |
|---|---|
| `/api/players/**` | Identity Service |
| `/api/conversations/**`, `/api/invites/**` | Chat Service |
| `/api/sessions/**` | Game Service |
| `/hubs/notifications` | Notification Service (SignalR) |
| `/media/**` | MinIO (read passthrough) |
| `/api/dashboard` | Composite (presence + Identity + Chat + Game) |
| `/api/players/online` | Composite (presence + Identity `/players/by-ids`) |
| `/api/platform/version` | First-party, anonymous (`Platform:Version` config) |

## Presence

The BFF owns "who is online": a Redis sorted set `presence:online` (userId → last-seen time), touched on login and on every authenticated request; a player is online while seen within the presence window (120 s).

## Build & Test

```bash
dotnet build UserBffService.sln
dotnet test UserBffService.sln
```

## License

AGPLv3