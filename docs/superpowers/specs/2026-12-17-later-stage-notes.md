# Notes for Stages 2 to 6

Findings from the Stage 1 final review that the later plans must account for.
"Tried" means it was run against real Redis; the rest comes from reading the
`release/11.0` source.

## Stage 2

- The race reproduces on the Stage 1 code without app changes (tried): past half-life a
  late renewal puts the old portfolio back; before half-life the change survives.
- Gate request B in a test-only startup filter: call `AuthenticateAsync()`, then wait. The
  handler caches that read for the request. An outer `OnStarting` callback is no use as a
  gate, because callbacks run last-registered first.
- `WithWebHostBuilder` loses `LegacyFactory`'s helpers; give it an optional services hook.
- Endpoints that change settings must be `[Authorize]`: without a live session `SignInAsync`
  creates a new one.
- Portfolio and mode changes both rewrite the whole ticket, so two at once can lose an update
  with no renewal involved.
- `SignInAsync` with new properties restarts the session lifetime. Decided in Stage 2: accepted, a
  change counts as activity.
- The kept red tests carry the trait `Category=Race` and run in the default `dotnet test`, so the
  suite is red by two until Stage 3. The README has the filter commands.

## Stage 3

- Portfolio and mode are read through `GetCurrentUser()` in several places. Split identity from
  settings before adding `IUserSettings`.
- The SPA calls `/api/companies`, then `/api/me`. A change in between labels one portfolio's
  companies with the other's name. Return the portfolio id with the results; Stage 5 needs it too.
- Both red tests in `LostUpdateTests` (renewal, and mode change) must turn green on
  `Settings:Storage=Separate`.

## Stage 4

- The session key does not exist yet in `OnTokenValidated`. Keep the token response for the
  request and write it in the cookie's `OnSignedIn`, where the key is set (tried).
- Delete tokens in `RedisTicketStore.RemoveAsync`; `SigningOut` is too late.
- Renewing the ticket must extend the token key's lifetime as well.
- Read the id token before signing out of `Cookies`, or `id_token_hint` will be empty.
- After `invalid_grant`, sign out and answer 401 without proxying. Signing out also stops that
  request's own renewal.

## Stage 6

- .NET 11's automatic CSRF check covers only endpoints with antiforgery metadata. The proxy
  route has none, so `/api/*` needs the explicit header check.
- The settings endpoints in Legacy.Mvc (`PUT /api/me/settings/portfolio` and `/mode`) have no
  antiforgery token. They need the CSRF header too.

## Any stage

- A late renewal of an old session cannot revive its ticket, but it still sends its old cookie,
  which can replace a newer login's cookie. The user then looks signed out.
