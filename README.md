<p align="center">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset=".github/assets/mark-dark.svg">
    <img alt="" src=".github/assets/mark-light.svg" width="96" height="96">
  </picture>
</p>

# User BFF

Backend-for-Frontend for the Turn-Based Game Platform user SPA. A thin YARP reverse proxy that holds OAuth tokens server-side (Redis) and exposes only an HttpOnly session cookie to the browser.

## Stack

- **Runtime:** .NET 10, C# 14
- **Proxy:** YARP 2.3
- **Auth:** OpenIddict client (Authorization Code + PKCE) against the Identity Service
- **Sessions:** Redis (an idle time the player's own requests renew, server-side token storage)
- **Rate limiting:** fixed windows on `/api`, writes and reads each with a limit of their own (`RateLimiting` section); avatar reads have a budget of their own per player, as large as the API's reads
- **Logging:** Serilog (console + Seq)
- **Testing:** NUnit 4, FluentAssertions 7, Testcontainers (Redis), MassTransit's test harness (the bus in memory)

## Architecture

A BFF is a thin proxy — **single project**, no Domain/Application/Infrastructure layers. It stitches no domain data together: the SPA composes its screens from the ordinary routes. Its mechanics — the sign-in, the session, the token's refresh and propagation, CSRF, the sign-out, the key ring — are the platform's package `Platform.Shared.Bff`; what is here is this BFF's own.

| Folder | Responsibility |
|---|---|
| `Proxy/` | YARP routes and clusters, the avatars' limit of reads |
| `Versioning/` | `/api/platform/version` (the platform release version for the SPA) |

## Auth Flow

1. Browser → `/login` → OpenIddict challenge → Identity Service `/connect/authorize` (PKCE)
2. Identity issues code → BFF exchanges at `/connect/token` → access + refresh token
3. BFF stores tokens in **Redis** under the SHA-256 of a new random secret; the session's own id is a UUIDv7, the value the logs carry. An idle session ends after an hour: each of the player's own requests renews it — not one the app makes by itself and marks `X-Background: 1` (a refresh on a timer, the hub's negotiation), nor the hub's connection, nor a token's refresh. There is no cap from the sign-in
4. Browser gets only the secret, in an `HttpOnly + SameSite=Strict` cookie, `Secure` when the BFF's public address is https
5. BFF attaches `Bearer` access token to downstream calls (YARP transform); the browser's cookies stay here — a service knows the player by the token
6. Silent refresh: BFF uses refresh token when access token nears expiry — one refresh per session at a time; the expiry is the token response's `expires_in`, else the token's own `exp`, never assumed
7. Logout: BFF deletes Redis session + calls `/connect/revoke` + clears cookie, then sends the browser to the Identity Service to end its own sign-in and back to `/signout-callback-oidc` — signing in again in the same browser asks for the password

The state of a sign-in, between `/login` and `/signin-oidc`, is protected by ASP.NET Core Data Protection, whose key ring
lives in Redis (`user-bff:data-protection:keys`, application name `user-bff`): a sign-in started on one instance completes
on another, and a restart loses none. The OpenIddict client's own encryption and signing keys are ephemeral — in memory,
new at each start: with Data Protection they protect nothing.

## Settings

`appsettings.json` holds only the BFF's behaviour — the log levels, the rate limits, the OpenIddict client's id, the
session's idle time and refresh window, the bus's retry ladder (`Messaging:Retry`), the console log — and is the
same everywhere. A deployment's environment
comes from its environment file, `/run/secrets/environment.json`, a JSON file shaped like `appsettings.json` and read
over it when it exists; the local stack gives the same keys as environment variables. The platform's version
is the release's, which its compose file gives (`local` on the local stack). A missing or invalid value stops the
start, naming the key — a deployment without its environment file stops at the first one.

| Key | What |
|---|---|
| `ConnectionStrings:redis` | Redis — the sessions and the key ring of the sign-in |
| `RabbitMQ:Host` | The broker — the Identity Service's events that take an account's access away and end its sessions |
| `Bff:IdentityUrl`, `Bff:ChatUrl`, `Bff:GameUrl`, `Bff:NotificationUrl` | The services behind the proxy, inside the deployment's network |
| `Bff:Authority` | The identity provider's public address: https, or plain http only when it is local |
| `Bff:RedirectUri` | The BFF's own public address of the sign-in's return (`…/signin-oidc`): https, or plain http only when it is local. Its scheme decides: on https the cookies are `Secure` and the sign-in takes only https requests |
| `Bff:PostLogoutRedirectUri` | The BFF's own public address of the return once the Identity Service ended its sign-in (`…/signout-callback-oidc`): https, or plain http only when it is local |
| `Bff:ClientSecret` | The OpenIddict client's secret at the identity provider |
| `Platform:Version` | The platform's version, which `GET /api/platform/version` reports — the release's (`Platform__Version` in its compose file), not this BFF's |
| `Serilog:WriteTo:Seq:Name`, `Serilog:WriteTo:Seq:Args:serverUrl` | The Seq sink (`Seq`) and its address — optional; when named, an absolute http or https address |
| `Diagnostics:ApiDocument` | `true` publishes the API document (`/openapi/v1.json`) and the page that reads it (`/scalar/v1`, Scalar — nothing sent outward; with the app's session it calls every route as the app does), anonymous; off without the key |
| `Diagnostics:StackTraces` | `true` puts an exception's stack into its error answer — a developer's setting; off without the key |
| `Telemetry:Endpoint` | The OpenTelemetry receiver's base address (OTLP over HTTP — Seq's is `http://<seq>/ingest/otlp`): the BFF's spans and metrics go there; nothing is shipped without it |
| `ForwardedHeaders:KnownNetworks`, `ForwardedHeaders:KnownProxies` | The edge proxies whose `X-Forwarded-*` headers are trusted — behind a proxy that takes TLS off, needed for an https `Bff:RedirectUri` (otherwise every sign-in fails) |

## Routes

| Route | Proxied To |
|---|---|
| `/api/players/**` | Identity Service — the players: profiles, names, avatars, the picker |
| `/api/accounts/**` | Identity Service — the caller's own account (`DELETE /api/accounts/me` closes it) |
| `/api/conversations/**`, `/api/invites/**` | Chat Service |
| `/api/sessions/**` | Game Service |
| `/hubs/notifications/**` | Notification Service (SignalR, negotiation included) |
| `GET /avatars/{id}?size=&v=` | Identity Service, `GET /players/{id}/avatar` — an avatar for an `<img>` |
| `/api/platform/version` | First-party, a session required (`Platform:Version`, which the platform's release gives) |

Every route needs a session unless it declares otherwise; `/login`, `/signin-oidc`, `/logout`, `/signout-callback-oidc`, the process's own `/health`, `/ready`, `/version` and, where the deployment publishes them, the API document and its page are anonymous. Every `/api` request carries `X-CSRF: 1`.

A request's body is at most 64 KB, past it a 413; an avatar's upload (`PUT /api/players/me/avatar`) takes 528 KB —
what the Identity Service takes there, the largest picture and its form.

An avatar is read by an `<img>`, which sends the session cookie but no header of its own, so its route lives outside
`/api`: a session is required, `X-CSRF` is not, it takes only a read, and it has a limit of its own instead of the
API's. The Identity Service answers with the image and its caching — at the avatar's current version
`private, max-age=31536000, immutable`, so a browser fetches each avatar once and a shared cache keeps none. Nothing
reaches the object storage through this BFF.

## Build & Test

Restoring takes the platform's packages from GitHub Packages, which asks for a token even for a public package — a
classic one with `read:packages`: [how to give it](https://github.com/turn-based-game-platform/tbgp-deploy#build-a-service-from-source).
The tests start their own containers: Docker must run.

```bash
dotnet build UserBffService.sln
dotnet test UserBffService.sln
```

A service runs within the whole platform: [the platform host](https://github.com/turn-based-game-platform/tbgp-platform-host)
starts every one with its environment on .NET Aspire, and [the release](https://github.com/turn-based-game-platform/tbgp-deploy#run-it-locally)
runs them from their images.

## License

AGPLv3