# Stage 1: Skeleton Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Two OIDC logins, one auth cookie shared by Legacy.Mvc and Portal.Api with the ticket in Redis, and one legacy page plus one SPA page showing user, portfolio, mode and a search box.

**Architecture:** Legacy.Mvc is the only entry point (https://localhost:7443): it logs users in, renews the session, serves legacy pages and the built SPA, and proxies `/api/*` to Portal.Api through YARP. Both apps read the ticket from Redis by the key in the cookie; Portal.Api uses a store that cannot write. Portfolio and mode are claims set at login; they cannot be changed until Stage 2.

**Tech Stack:** .NET 11, ASP.NET Core MVC/Web API, YARP 2.3.0, StackExchange.Redis 3.5.x, Npgsql 11.0.0, Dapper 2.1.x, xunit.v3 4.0.x, Testcontainers 4.17.0, React 19, Vite 8, TypeScript 7, Keycloak 26.8.3, PostgreSQL 18, Redis 8.

**Spec:** `docs/superpowers/specs/2026-12-17-session-poc-design.md`

## Global Constraints

- Target `net11.0`; nullable on; warnings are errors. No global installs. No commercial libraries.
- Check official docs or source for every framework/Keycloak API or setting; report anything you could not verify.
- No real secrets: local credentials only, each visibly named as dev-only. Nothing is pushed.
- Portal.Api never writes the session: no SignInAsync, no sliding renewal, no token refresh, no ticket removal.
- Tokens are never put in the ticket (`SaveTokens = false`).
- Auth scheme name `Cookies` and cookie name `portal.auth` in both apps (Secure, HttpOnly, SameSite=Lax). The `__Host-` prefix comes in Stage 6; do not add it now.
- Compose ports bind to 127.0.0.1 only. Containers have no volumes, so `docker compose down` resets the lab.
- Do not build anything from Stages 2 to 6 (changing settings, token storage, stale-tab guard, CSRF header).
- Keep code small and readable; this is a learning lab.
- Commit messages end with the Co-Authored-By line your own session gives you, naming the model that wrote the commit.

## Review Focus

1. `returnUrl` pointing to another site: ignored, user lands on `/companies`. (Task 4)
2. Cookie still in the browser but the session is gone from Redis: treated as signed out (legacy redirects to `/`, API returns 401), never a 500. (Tasks 3, 4)
3. Search text containing `%` or `_`: matched literally, not as a wildcard. (Task 3)
4. User cancels at Keycloak, or has no portfolio assigned: back on `/` with a readable message. (Task 4)
5. Suggestion left empty or over 200 characters: page re-renders with a message and saves nothing. (Task 4)

---

### Task 1: Infrastructure and solution skeleton

**Files:**
- Create: `compose.yaml`, `infra/postgres/init.sql`, `infra/keycloak/staff-realm.json`, `infra/keycloak/customers-realm.json`
- Create: `SessionPoc.slnx`, `Directory.Build.props`, `src/Shared/Shared.csproj`, `src/Portal.Api/` (empty web project), `src/Legacy.Mvc/` (empty web project), `tests/SessionPoc.Tests/SessionPoc.Tests.csproj`

**Interfaces:**
- Produces: Redis `localhost:6379`; Postgres `localhost:5432`, database/user `portal`, password `dev-only-password`; Keycloak `http://localhost:8080`.
- Produces realms `staff` (user `anna`, "Anna Berg") and `customers` (user `carl`, "Carl Lund"), password `dev-only-password` for both. Each realm has confidential client `portal`, secret `dev-only-staff-secret` / `dev-only-customers-secret`, standard flow only, PKCE S256.
- Produces tables: `portfolios(id int PK, name text)`, `companies(id int PK, portfolio_id int FK, name text, sector text, country text)`, `user_portfolios(user_id text, portfolio_id int, PK both)`, `suggestions(id identity PK, user_id text, body text, created_at timestamptz default now())`.
- User ids are `{idp}:{username}`: `staff:anna`, `customers:carl`.

- [ ] **Step 1:** Write `compose.yaml` (services `redis`, `postgres`, `keycloak`; pinned image tags; healthchecks; Keycloak `start-dev --import-realm` with the realm files mounted read-only at `/opt/keycloak/data/import`, bootstrap admin `admin` / `dev-only-password`; `init.sql` mounted into `/docker-entrypoint-initdb.d`).
- [ ] **Step 2:** Seed data. Portfolio 1 `Retail`: IKEA, H&M, Zalando, Carrefour, Tesco, Lidl. Portfolio 2 `Automotive`: Volvo, Scania, BMW, Renault, Toyota, Stellantis. Each with sector and country. Both users have access to both portfolios.
- [ ] **Step 3:** Realm client redirect URIs: `https://localhost:7443/signin-staff` (customers: `/signin-customers`); post-logout redirect URIs `https://localhost:7443/signout-callback-staff` (customers: `/signout-callback-customers`). Users have email, emailVerified, first and last name, so Keycloak shows no "update account" page.
- [ ] **Step 4:** Create the solution and four projects. `Shared` is a class library with a `Microsoft.AspNetCore.App` framework reference. Legacy.Mvc listens on `https://localhost:7443`, Portal.Api on `http://localhost:7081`, both set in `launchSettings.json` with no browser launch.
- [ ] **Step 5:** Verify. `docker compose up -d --wait` exits 0; `curl -fsS http://localhost:8080/realms/staff/.well-known/openid-configuration` and the same for `customers` return JSON; `docker compose exec postgres psql -U portal -c "select count(*) from companies"` prints 12; `dotnet build` has 0 warnings.
- [ ] **Step 6:** Commit.

### Task 2: Redis ticket store and shared session wiring

**Files:**
- Create: `src/Shared/Session/SessionDefaults.cs`, `RedisTicketStore.cs`, `ReadOnlyTicketStore.cs`, `SessionServiceCollectionExtensions.cs` (same folder)
- Test: `tests/SessionPoc.Tests/Support/InfraFixture.cs`, `tests/SessionPoc.Tests/TicketStoreTests.cs`

**Interfaces:**
- Produces: `SessionDefaults` constants `Scheme = "Cookies"`, `CookieName = "portal.auth"`, `ApplicationName = "portfolio-desk"`, `TicketKeyPrefix = "auth:ticket:"`, `DataProtectionKey = "dataprotection:keys"`, `SessionKeyItem = ".sessionKey"`.
- Produces: `RedisTicketStore(IConnectionMultiplexer redis, TimeProvider time) : ITicketStore`; `ReadOnlyTicketStore(RedisTicketStore inner) : ITicketStore`.
- Produces: `IServiceCollection AddPortalSession(this IServiceCollection services, IConfiguration config, bool readOnly)`: registers `IConnectionMultiplexer` from `ConnectionStrings:Redis`, `TimeProvider.System` if none, the Data Protection key ring in Redis with `ApplicationName`, cookie auth as the default scheme, the matching store as `SessionStore`, `ExpireTimeSpan` from `Session:Lifetime` (default 30 minutes), and `SlidingExpiration = !readOnly`.
- Produces: `InfraFixture`, an xunit fixture starting Redis and Postgres (seeded with `infra/postgres/init.sql`) in Testcontainers, exposing `RedisConnectionString` and `PostgresConnectionString`.

Rules that are easy to miss:
- Session key: 32 random bytes, base64url. `StoreAsync` and `RenewAsync` both set `ticket.Properties.Items[SessionKeyItem] = key` before serialising, so a request can find its own key later.
- Redis TTL is `ExpiresUtc - time.GetUtcNow()`, from the injected clock.
- `RenewAsync` writes only if the key still exists (`When.Exists`), so a late renewal cannot bring back a logged-out session.
- `ReadOnlyTicketStore`: `RetrieveAsync` delegates; `RemoveAsync` and `RenewAsync` do nothing (the cookie handler calls `RemoveAsync` on an expired ticket); `StoreAsync` throws `InvalidOperationException`.
- Resolve Redis lazily from DI, not while building services, so tests can replace the connection string.

- [ ] **Step 1:** Write failing tests in `TicketStoreTests`:
  - `Store_then_retrieve_returns_same_claims`
  - `Stored_ticket_knows_its_session_key` (`Items[SessionKeyItem]` equals the returned key)
  - `Store_sets_ttl_from_expires_utc` (30 minute ticket: TTL between 29 and 30 minutes)
  - `Renew_after_remove_does_not_recreate_session` (retrieve returns null)
  - `Read_only_store_does_not_remove_or_renew` (ticket unchanged after both)
  - `Read_only_store_rejects_store` (throws)
- [ ] **Step 2:** Run `dotnet test`; expect compile failure or FAIL.
- [ ] **Step 3:** Implement the four files.
- [ ] **Step 4:** Run `dotnet test`; expect all PASS.
- [ ] **Step 5:** Commit.

### Task 3: Catalog and Portal.Api

**Files:**
- Create: `src/Shared/Catalog/CompanyCatalog.cs` (with records), `src/Shared/Session/CurrentUser.cs`
- Create: `src/Portal.Api/Program.cs`, `Controllers/MeController.cs`, `Controllers/CompaniesController.cs`, `appsettings.json`
- Test: `tests/SessionPoc.Tests/Support/ApiFactory.cs`, `CatalogTests.cs`, `PortalApiTests.cs`

**Interfaces:**
- Consumes: `AddPortalSession`, `RedisTicketStore`, `InfraFixture`.
- Produces: `enum UserMode { Simple, Advanced }`; `record CurrentUser(string UserId, string Name, string Idp, int PortfolioId, UserMode Mode)`; `PortalClaims` constants `uid`, `name`, `idp`, `portfolio_id`, `mode`; `CurrentUser ClaimsPrincipal.GetCurrentUser()`; `ClaimsPrincipal CurrentUser.ToPrincipal()`.
- Produces: `record SessionInfo(string KeyPrefix, DateTimeOffset RenewedAt, DateTimeOffset ExpiresAt)` with `static SessionInfo From(AuthenticationProperties)`; `KeyPrefix` is the first 6 characters only.
- Produces: `record Portfolio(int Id, string Name)`, `record Company(int Id, string Name, string Sector, string Country)`, and `CompanyCatalog(NpgsqlDataSource db)` with `Task<IReadOnlyList<Portfolio>> GetPortfoliosAsync(string userId)`, `Task<IReadOnlyList<Company>> SearchAsync(int portfolioId, string? query)` (case-insensitive contains, by name; empty query returns all), `Task AddSuggestionAsync(string userId, string body)`; registered by `AddCatalog(this IServiceCollection, IConfiguration)` using `ConnectionStrings:Portal`.
- Produces HTTP: `GET /api/me` returns `{ name, idp, portfolio: { id, name }, mode, session: { keyPrefix, renewedAt, expiresAt } }` with mode as a string; `GET /api/companies?q=` returns `Company[]`. Both need a signed-in user; without one they return 401.

- [ ] **Step 1:** Write failing tests:
  - `CatalogTests`: `Search_returns_only_the_given_portfolio` ("vo" in 2 finds Volvo, in 1 finds nothing), `Search_is_case_insensitive`, `Empty_search_returns_whole_portfolio` (6), `Wildcards_are_literal` (`%` and `_` each return nothing)
  - `PortalApiTests`: `Me_without_cookie_is_401`, `Companies_without_cookie_is_401`, both with no `Location` header. The signed-in cases are in Task 4, where a real cookie exists.
- [ ] **Step 2:** Run `dotnet test`; expect FAIL.
- [ ] **Step 3:** Implement. Portal.Api calls `AddPortalSession(config, readOnly: true)`. Controllers use `[ApiController]`; check in the .NET 11 source or docs what the cookie handler does on challenge for API endpoints rather than assuming.
- [ ] **Step 4:** Run `dotnet test`; expect all PASS.
- [ ] **Step 5:** Commit.

### Task 4: Legacy.Mvc, logins, proxy and pages

**Files:**
- Create: `src/Legacy.Mvc/Program.cs`, `Auth/OidcLogins.cs`, `Controllers/HomeController.cs`, `Controllers/AccountController.cs`, `Controllers/CompaniesController.cs`, `appsettings.json`, `Views/` (layout, home, companies, logout, session strip partial), `wwwroot/css/site.css`
- Test: `tests/SessionPoc.Tests/Support/LegacyFactory.cs`, `SharedSessionTests.cs`, `LegacyTests.cs`

**Interfaces:**
- Consumes: everything produced by Tasks 2 and 3.
- Produces routes: `GET /` (sign-in choice; signed-in users go to `/companies`), `GET /login/{idp}?returnUrl=`, `GET /logout` (confirm page, linked from the SPA), `POST /logout`, `GET /companies?q=`, `POST /suggestions` (field `body`), `/api/*` through YARP, `/app/*` static files from `wwwroot/app` falling back to `app/index.html`.
- Produces `wwwroot/css/site.css`, the single stylesheet that the SPA also imports. Class names used by both: `.topbar`, `.badge`, `.pill`, `.search`, `.results`, `.notice`, `.session-strip`, `.button`.
- Produces `LegacyFactory` with a test-only endpoint `POST /_test/signin`, added by a startup filter in the test project, that signs in `staff:anna` (portfolio 1, Simple).

Rules that are easy to miss:
- OIDC schemes are named `staff` and `customers`, configured from `Oidc:staff` and `Oidc:customers` (`Authority`, `ClientId`, `ClientSecret`). Code flow with PKCE, `SaveTokens = false`, HTTP metadata allowed because Keycloak is local, sign-in scheme `Cookies`.
- `OnTokenValidated` replaces the principal with `CurrentUser.ToPrincipal()`: user id `{idp}:{preferred_username}`, first portfolio by id, mode `Simple`. No portfolio means login fails. `OnRemoteFailure` redirects to `/?error=signin`, shown as "Sign-in did not complete. Please try again."
- Logout signs out of `Cookies` and the user's own OIDC scheme. There is no id token to send yet, so pass `client_id` and accept Keycloak's confirm page until Stage 4.
- The YARP `/api` route stays anonymous in Legacy.Mvc, so Portal.Api answers 401 itself. Authentication middleware still runs first, so API calls also slide the session.
- Use `UseStaticFiles` (reads the folder at run time), because the SPA is built separately.
- `Session:Lifetime` is 30 minutes.

- [ ] **Step 1:** Write failing tests:
  - `SharedSessionTests`: `Cookie_from_legacy_is_accepted_by_api` (`/api/me` is 200, name "Anna Berg", portfolio "Retail", mode "Simple"); `Cookie_holds_only_the_session_key` (unprotect with the app's `TicketDataFormat`: exactly one claim); `Api_does_not_renew_or_remove` (clock past half-life: no `Set-Cookie` and an unchanged Redis value; clock past expiry: 401 and the Redis key still exists); `Legacy_renews_after_half_life` (`Set-Cookie` sent, same key, later `ExpiresUtc`); `Session_missing_in_redis_is_signed_out` (API 401, `/companies` redirects to `/`)
  - `LegacyTests`: `Companies_page_shows_user_portfolio_mode_and_search`, `Search_filters_results`, `Unknown_idp_is_404`, `External_return_url_is_ignored`, `Failed_signin_shows_message`, `Suggestion_is_saved`, `Invalid_suggestion_shows_message_and_saves_nothing` (empty, and 201 characters)
- [ ] **Step 2:** Run `dotnet test`; expect FAIL.
- [ ] **Step 3:** Implement auth, proxy and controllers.
- [ ] **Step 4:** Implement the views and stylesheet. Product name "Portfolio Desk". Header: nav "Companies" and "Explorer", a badge saying "Legacy" (the SPA says "SPA"), user name with "staff" or "customer", log out. Below: portfolio and mode as read-only pills, search, results with name, sector, country, then the "Suggest a change" form. Footer: session strip with key prefix, renewed at, expires at. Plain, calm, good looking, light and dark, no CSS framework, no external fonts or requests. Use the frontend-design skill.
- [ ] **Step 5:** Run `dotnet test`; expect all PASS.
- [ ] **Step 6:** Commit.

### Task 5: SPA

**Files:**
- Create: `src/spa/package.json`, `vite.config.ts`, `tsconfig.json`, `index.html`, `src/main.tsx`, `src/App.tsx`, `src/api.ts`

**Interfaces:**
- Consumes: `GET /api/me`, `GET /api/companies?q=`, `site.css` and its class names.
- Produces: `npm run build` writes to `src/Legacy.Mvc/wwwroot/app` with base `/app/`.

- [ ] **Step 1:** Write the Vite project: React and TypeScript only, no router or state library. `npm run build` type-checks first.
- [ ] **Step 2:** `api.ts` exports `getMe(): Promise<Me>` and `searchCompanies(q: string): Promise<Company[]>`. On 401 both send the browser to `/`. Other errors show a notice with a retry button.
- [ ] **Step 3:** `App.tsx` mirrors the legacy page: same header with badge "SPA", pills, search, results, session strip; no suggestion form. Search runs on submit; an older response never replaces a newer one. Links to `/companies` and `/logout` are plain anchors, so every hop is a full page load.
- [ ] **Step 4:** Verify: `npm run build` succeeds and `dotnet test` still passes.
- [ ] **Step 5:** Commit, including `package-lock.json`.

### Task 6: README and end-to-end check

**Files:**
- Create: `README.md`

- [ ] **Step 1:** README: what the lab is, prerequisites, how to run (compose, SPA build, two `dotnet run`), addresses, test users, how to run tests, how to reset, what Stage 1 shows. Leave race explanations to their stages.
- [ ] **Step 2:** Follow the README from a clean `docker compose down`. In a browser, sign in as `anna` and as `carl`; on both pages confirm user, portfolio, mode and search; confirm the same session prefix on both; log out and confirm both pages need sign-in.
- [ ] **Step 3:** Inspect Redis: one `auth:ticket:*` key per session, no tokens in it.
- [ ] **Step 4:** Commit.
