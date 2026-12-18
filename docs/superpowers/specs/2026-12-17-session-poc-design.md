# Portfolio Desk: session race sandbox - design

Status: approved in conversation, 2026-12-17.

## Intent

A local learning lab that reproduces an enterprise portal mid-migration: a legacy
server-rendered site and a SPA sharing one login session. It proves a lost-update
race in the session with a deterministic test, then fixes it. The subject is auth
and session management; pages exist only to give something to click.

## Goals

- Two OIDC logins (internal staff, external customers) and one cookie shared by
  Legacy.Mvc and Portal.Api.
- The race test is red on `Settings:Storage=Ticket` and green on `Separate`.
- Simple, nice looking pages: search, change portfolio and mode, one small form.

## Non-goals

Production hardening, real domain features, deployment, any remote push.

## Anti-goals

- A race "proved" by sleeps or luck.
- Portal.Api writing the session in any way.
- Any UI that hides the session behaviour the lab is meant to show.

## Constraints

- .NET 11 (SDK 11.0.101, newest installed). No global installs. No commercial libraries.
- Check official docs or source for each framework/Keycloak setting; say when unverified.
- No real secrets. Local git only until a remote is named.
- Stop for review after each stage.

## Fixed architecture (given)

- **Legacy.Mvc**: only entry point. YARP, both OIDC logins, auth cookie, legacy pages.
- **Portal.Api**: Web API behind YARP at `/api/*`. Same cookie, read-only session.
- **spa**: React + TypeScript (Vite) at `/app/*`, calls `/api/*` only.
- **Shared**: settings, ticket store, guards.
- **docker-compose**: Redis, PostgreSQL, Keycloak with realms `staff` and `customers`.
- Every hop between legacy and SPA pages is a full page load.

## Approaches

The architecture was given, so the choice was only about what sits inside it.

1. **SPA as static files served by Legacy.Mvc (picked).** No extra process and one
   origin. Costs a rebuild after each SPA change.
2. SPA through YARP to the Vite dev server. Hot reload, but one more process to run
   and a dev-only route in the entry point.

For the race:

1. **Triggered only in tests (picked).** Matches the "test-only gate" rule.
2. A button that triggers it in the browser. More vivid, but puts gate code in the app.

## Pages

- `/` sign-in choice: staff or customer.
- `/companies` legacy page: portfolio and mode controls, search, results.
- `/app/` Explorer, the SPA equivalent.
- "Suggest a change": a one-field form on the legacy page. It is the non-search form
  that Stage 5 must not check.
- Session strip, read-only, on both sides: short session key prefix, renewed at,
  expires at, settings version (from Stage 3). Never tokens or the full key.

## Findings that shape the build

Read from `CookieAuthenticationHandler` on `release/11.0`:

- Renewal clones the ticket when the request authenticates and writes it in
  `Response.OnStarting`, under the same session key. That window is the race.
  `SignInAsync` with a live session also reuses the key through `RenewAsync`.
- The handler takes time from `TimeProvider`, so tests can control renewal.
- An expired ticket makes the handler call `RemoveAsync`, even with sliding expiration
  off. Portal.Api therefore gets a read-only ticket store.
- A late renewal would recreate a session removed by logout (or by `invalid_grant` in
  Stage 4). `RenewAsync` writes only if the key still exists (`SET ... XX`).
- The docs' warning that cookie sharing fails with `ITicketStore` concerns OWIN, whose
  session-id claim type differs (AspNetCore.Docs issue 21163). Stage 1 proves it works
  between two ASP.NET Core apps.

## Stages

1. **Skeleton**: logins, shared cookie, Redis ticket store, sliding expiration, pages.
2. **Reproduce**: settings as ticket claims; a failing lost-update test, kept.
3. **Fix settings**: `IUserSettings`, Postgres as truth, versioned Redis cache written by
   one Lua script, ticket immutable after login, `Settings:Storage` switch.
4. **Tokens**: `auth:tokens:{sessionKey}`, single-flight refresh, one-time refresh tokens.
5. **Stale tab guard**: rendered portfolio id compared with the current one.
6. **SPA hygiene**: 401/403, required CSRF header, `__Host-` cookie, settings on boot.

The detailed rules for each stage are those in the original request.

## Left to the builder

Visual style, file layout, test framework, ports other than `https://localhost:7443`.

## Not yet verified

Nothing open. Verified in Stage 4 with `curl` against Keycloak 26.8.3, staff realm (`revokeRefreshToken`
on, `refreshTokenMaxReuse` 0, code flow with PKCE): the first refresh with a refresh token answers 200 with a
new refresh token. A second refresh with the same old token answers 400 `invalid_grant` ("Maximum allowed
refresh token reuse exceeded"). After that, the new refresh token from the first call is rejected too: 400
`invalid_grant` ("Session doesn't have required client"). Without the reuse, the new refresh token works.
So a reused refresh token ends the login for that client, not only the one request.
