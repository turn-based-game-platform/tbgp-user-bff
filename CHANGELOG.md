# Changelog

All notable changes to the User BFF are documented here.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Changed

- **Explicit nulls** (`Platform.Shared.*` **1.10.0**): the BFF's own responses (dashboard, online players, version) and its Redis session entries write a null property as `"field": null` instead of omitting it. Proxied responses are the services' own.

### Dependencies

- Bumped `Platform.Shared.*` to **1.10.0**, then **1.11.0**.

## [0.2.2] - 2026-10-27

### Changed

- **Reports platform release 0.3.0** at `GET /api/platform/version` (`Platform:Version` was 0.2.0). Platform 0.3.0 is the virtual release that bundles the server-authoritative game redesign with the realtime per-player push; its authoritative record is the platform BOM (`release-train.md` in the architecture docs), which moved there from the aggregator root.

## [0.2.1] - 2026-10-27

### Changed

- **One JSON policy for every channel.** The BFF registers `AddPlatformJson()`: its own HTTP endpoints follow the platform policy (camelCase, **null fields omitted**, **enums as strings**), and the Redis session store serializes with the injected policy instead of its own `JsonSerializerDefaults.Web` (existing sessions stay readable). Proxied downstream responses pass through unchanged.

### Dependencies

- Bumped `Platform.Shared.*` to **1.9.0** (unified platform JSON policy: the shared Redis cache now serializes with the platform defaults — camelCase, enums as strings, nulls omitted; existing cached entries stay readable).

## [0.2.0] - 2026-10-27

### Added

- **Platform version endpoint** `GET /api/platform/version` (anonymous) — returns the turn-based-game-platform release version (the product bundle) for the SPA to show in its corner. Separate from the BFF's own build version at `/version`; the value comes from the `Platform:Version` config (source of truth: `RELEASE-TRAIN.md`).

### Dependencies

- Bumped `Platform.Shared.*` to **1.7.0** (the product integration events moved to `TurnBasedGame.Contracts`; the BFF does not consume them — dependency bump only, no behavioural change).
- Bumped `Platform.Shared.*` to **1.8.0** (typed error contract in the shared libs; the BFF only proxies downstream `ProblemDetails` through unchanged — dependency bump only, no behavioural change).

## [0.1.0] - 2026-10-25

Baseline — the functionally-complete, green service at the start of continuous changelog tracking.

### Added

- **BFF auth flow (OpenIddict client 7.7, Authorization Code + PKCE):** `/login` → Identity `/connect/authorize` → code exchange; tokens stored server-side in **Redis** keyed by a random `SessionId`; browser gets only an `HttpOnly`/`Secure`/`SameSite=Strict` cookie (`tbgp.session`). Silent refresh near expiry; logout deletes the session, revokes at Identity (`/connect/revoke`) and clears the cookie.
- **YARP reverse proxy** with Bearer token propagation: `/api/players/**` → Identity, `/api/conversations/**` + `/api/invites/**` → Chat, `/api/sessions/**` → Game, `/hubs/notifications` → Notification (SignalR), `/media/**` → MinIO read passthrough.
- **Composite `/api/dashboard`** (parallel Identity + Chat + Game) with timeout + graceful degradation (`degraded` flag + `unavailableServices`).
- **Rate limiting:** platform fixed-window limiter on `/api` write methods (configurable `RateLimiting` section).
- **Platform conventions:** single `.Api` project (no layers), Serilog (console + Seq), centralized `IExceptionHandler`, downstream URLs from configuration.
