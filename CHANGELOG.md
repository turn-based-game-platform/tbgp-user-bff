# Changelog

All notable changes to the User BFF are documented here.

The format is based on [Keep a Changelog](https://keepachangelog.com/en/1.1.0/),
and this project adheres to [Semantic Versioning](https://semver.org/spec/v2.0.0.html).

## [Unreleased]

### Changed

- Bumped `Platform.Shared.*` to **1.7.0** (the product integration events moved to `TurnBasedGame.Contracts`; the BFF does not consume them — version bump only).
- Bumped `Platform.Shared.*` to **1.8.0** (typed error contract in the shared libs; the BFF only proxies downstream `ProblemDetails` through unchanged — version bump only).

## [0.1.0] - 2026-10-25

Baseline — the functionally-complete, green service at the start of continuous changelog tracking.

### Added

- **BFF auth flow (OpenIddict client 7.7, Authorization Code + PKCE):** `/login` → Identity `/connect/authorize` → code exchange; tokens stored server-side in **Redis** keyed by a random `SessionId`; browser gets only an `HttpOnly`/`Secure`/`SameSite=Strict` cookie (`tbgp.session`). Silent refresh near expiry; logout deletes the session, revokes at Identity (`/connect/revoke`) and clears the cookie.
- **YARP reverse proxy** with Bearer token propagation: `/api/players/**` → Identity, `/api/conversations/**` + `/api/invites/**` → Chat, `/api/sessions/**` → Game, `/hubs/notifications` → Notification (SignalR), `/media/**` → MinIO read passthrough.
- **Composite `/api/dashboard`** (parallel Identity + Chat + Game) with timeout + graceful degradation (`degraded` flag + `unavailableServices`).
- **Rate limiting:** platform fixed-window limiter on `/api` write methods (configurable `RateLimiting` section).
- **Platform conventions:** single `.Api` project (no layers), Serilog (console + Seq), centralized `IExceptionHandler`, downstream URLs from configuration.
