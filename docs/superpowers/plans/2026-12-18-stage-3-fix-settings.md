# Stage 3: Fix settings

**Goal:** Portfolio and mode leave the ticket. Postgres is the source of truth, Redis holds a versioned cache written by one Lua script, and the ticket is never rewritten after login. `Settings:Storage` selects `Ticket` (the Stage 2 behaviour, kept to show the bug) or `Separate` (the fix, the default). The two lost-update tests are red on `Ticket` and green on `Separate`.

**Architecture:** `IUserSettings` in Shared, scoped per request, with two implementations chosen by `Settings:Storage`. Both apps read settings through it. Only Legacy.Mvc changes settings (its form posts and `PUT /api/me/settings/*`, unchanged routes). Portal.Api only reads: on a cache miss it reads Postgres and offers the row to the cache through the same Lua script.

**Spec:** `docs/superpowers/specs/2026-12-17-session-poc-design.md`. Notes: `docs/superpowers/specs/2026-12-17-later-stage-notes.md` (Stage 3).

## Global Constraints

- Target `net11.0`; nullable on; warnings are errors. No global installs. No commercial libraries. No new NuGet or npm packages.
- Check official docs or source for every framework, Redis or Npgsql behaviour you rely on; report anything you could not verify.
- Portal.Api never writes the session: no `SignInAsync`, no renewal, no ticket removal.
- In `Separate` mode nothing calls `SignInAsync` after login, and the ticket holds no portfolio or mode claim.
- The Redis settings cache is written ONLY by the one Lua script. No `HSET`, `DEL` or `EXPIRE` on that key anywhere else in `src/`.
- `Ticket` mode must keep behaving exactly as Stage 2 did, bug included.
- Do not build Stages 4 to 6 (tokens, stale-tab guard, CSRF header, `__Host-` cookie).
- No sleeps or retries to order requests in tests. A timeout that only fails a hung test is fine.
- Keep code small and readable; this is a learning lab. No handling of rare edge cases beyond what a task lists.
- No real secrets. Nothing is pushed. Commit on the current branch `stage-3-fix-settings`.
- Commit messages end with the Co-Authored-By line your own session gives you, naming the model that wrote the commit.
- Tests need Docker (Testcontainers). Run them with `dotnet test` from the repo root.

---

### Task 1: `IUserSettings` with the ticket implementation

A refactoring. Behaviour does not change: after this task the suite still has 98 tests, 96 passing and the same 2 red lost-update tests.

**Files:**
- Create in `src/Shared/Settings/`: `IUserSettings.cs`, `TicketUserSettings.cs`, a DI extension
- Modify: `src/Shared/Session/CurrentUser.cs`, `src/Shared/Catalog/OwnPortfolio.cs`, `src/Legacy.Mvc/` (`UserSettings.cs` goes away, `SettingsController.cs`, `CompaniesController.cs`, views, `Auth/OidcLogins.cs`, `Program.cs`), `src/Portal.Api/` (`MeController.cs`, `Program.cs`), both `appsettings.json`
- Test: `tests/SessionPoc.Tests/` (factories and existing tests, adjusted only as far as the refactoring needs)

**Interfaces produced:**
- `record UserSettings(int PortfolioId, UserMode Mode, int Version)`. In `Ticket` mode `Version` is always 0.
- `interface IUserSettings`, registered scoped:
  - `ValueTask<UserSettings?> GetAsync()`: the signed-in user's settings. Loaded at most once per request, then the same instance is returned. `null` when the store has none for this user.
  - `Task<UserSettings?> SetPortfolioAsync(int portfolioId)` and `Task<UserSettings?> SetModeAsync(UserMode mode)`: return the settings after the change. `SetPortfolioAsync` returns `null` and changes nothing when the portfolio is not one of the user's own.
  - `Task<IReadOnlyList<Claim>> CreateAtLoginAsync(string userId, int firstPortfolioId)`: called once at login; returns the claims the ticket must carry for this storage (Ticket: `portfolio_id` and `mode`, value `Simple`).
- `CurrentUser` becomes identity only: `record CurrentUser(string UserId, string Name, string Idp)`. `ToPrincipal` takes the extra claims from `CreateAtLoginAsync`. Portfolio and mode are read only through `IUserSettings`.
- `services.AddUserSettings(IConfiguration)` reads `Settings:Storage`. Only `Ticket` exists after this task; any other value fails at startup with a clear message. Both `appsettings.json` files set `"Settings": { "Storage": "Ticket" }` for now.
- `LegacyFactory` and `ApiFactory` take a `storage` argument (default `"Ticket"` in this task) and pass it to the app in a way that also beats an environment variable `Settings__Storage`. Verify that by running one test with the variable set to a wrong value.

**Rules:**
- `TicketUserSettings` is the Stage 2 code moved: read claims, replace one value, `SignInAsync` with no properties. It takes the `HttpContext` from `IHttpContextAccessor`.
- The `OwnPortfolio` policy and every page or endpoint take the current portfolio and mode from `IUserSettings.GetAsync()`. `null` settings fail the policy (403), like a portfolio that is not the user's own.
- Mode validation (`Simple` or `Advanced` by name only) stays at the controllers; `IUserSettings` takes the enum.

- [ ] **Step 1:** Refactor. Adjust tests only where types moved.
- [ ] **Step 2:** Run `dotnet test`; expect 98 total, exactly the 2 lost-update tests failing.
- [ ] **Step 3:** Commit.

### Task 2: Separate storage, the fix

**Files:**
- Create in `src/Shared/Settings/`: `SeparateUserSettings.cs`, `SettingsCache.cs` (the Lua script lives here)
- Modify: `infra/postgres/init.sql`, the DI extension, both `appsettings.json`, `src/Portal.Api/Controllers/MeController.cs`, `src/Legacy.Mvc/Views/Shared/_SessionStrip.cshtml`, `src/spa/src/App.tsx`, `src/spa/src/api.ts`, `README.md`, `docs/superpowers/specs/2026-12-17-later-stage-notes.md`
- Test: `tests/SessionPoc.Tests/` (factories default to `Separate`; `LostUpdateTests.cs`, `SettingsTests.cs`; new `SettingsCacheTests.cs`)

**Interfaces produced:**
- Table `user_settings(user_id text primary key, portfolio_id int not null references portfolios, mode text not null, version int not null)`.
- Redis hash `user-settings:{userId}` with fields `portfolioId`, `mode`, `version`, and a TTL from `Settings:CacheTtl` (default 10 minutes).
- `SettingsCache`: `Task<UserSettings?> ReadAsync(string userId)` and `Task<bool> WriteIfNewerAsync(string userId, UserSettings settings)`. The write is one Lua script: write the full snapshot and set the TTL if the key is absent or the incoming version is greater; otherwise change nothing. It returns whether it wrote.
- `Settings:Storage` accepts `Separate` and that is now the default in both `appsettings.json` files and both test factories.
- `GET /api/me` gains `settingsVersion` (number; 0 in `Ticket` mode) after `mode`. Both session strips show it as "Settings version", only when it is above 0.

**Rules for `SeparateUserSettings`:**
- `GetAsync`: read the cache; on a miss read the Postgres row, offer it to the cache with `WriteIfNewerAsync`, and return the row. No row means `null`.
- `SetPortfolioAsync` / `SetModeAsync`: one `UPDATE ... SET <one column>, version = version + 1 ... RETURNING` the full row; then `WriteIfNewerAsync` with that row. Each changes only its own column, so two changes at once cannot undo each other. The portfolio must be one of the user's own.
- `CreateAtLoginAsync`: insert the row (first portfolio, `Simple`, version 1) if the user has none (`ON CONFLICT DO NOTHING`), so settings survive logout. Returns no claims.
- After a set, `GetAsync` in the same request returns the new settings.

**Tests:**
- `LostUpdateTests` takes its storage from the environment variable `Settings__Storage` (default `Separate`). It reads the result through a helper that fits the storage: the ticket for `Ticket`; for `Separate` the Postgres row and, after a fresh read through the app, the Redis hash, which must agree. On `Separate` all three tests pass; on `Ticket` the first two fail as in Stage 2. Add one more test there for `Separate` only: after the renewal race, the stored ticket has no `portfolio_id` or `mode` claim and its bytes, apart from the renewal's own new times, are what login wrote (assert the claims are unchanged).
- `SettingsCacheTests` against real Redis: writes when absent; a greater version replaces; an equal or lower version changes nothing (write v2, then v1: the hash still says v2); a write sets a TTL; a read of a missing key is `null`.
- `SettingsTests`: the existing change tests run on `Separate` and check Postgres and `/api/me`; keep one small test per change kind on `Ticket` so that mode keeps working. Add: `Version_goes_up_by_one_per_change`, `Settings_survive_logout_and_login`, `Ticket_is_not_rewritten_by_a_change` (the Redis ticket value is byte-identical before and after a change on `Separate`), `Api_reads_settings_changed_by_legacy` (change through Legacy.Mvc, then `GET /api/me` straight from Portal.Api shows the new value and version).

- [ ] **Step 1:** Write the failing tests.
- [ ] **Step 2:** Implement.
- [ ] **Step 3:** Run `dotnet test`; expect ALL tests to pass. Then run `Settings__Storage=Ticket dotnet test --filter-trait "Category=Race"`; expect the 2 lost-update failures and nothing else failing.
- [ ] **Step 4:** `npm --prefix src/spa run build` must succeed.
- [ ] **Step 5:** README: Stage 3 is current; how to run the apps and the race tests in both modes (exact commands, confirmed by running them); "What to try in Stage 3"; extend "The lost update" with a short section on why the fix removes each race (the ticket is no longer rewritten; each change updates one column and raises the version; the cache accepts only a higher version, so a slow reader cannot put old data back), and what the fix does not cover. Show how to look at the row and the hash (`psql`, `redis-cli HGETALL`). Keep the README's plain tone. In the later-stage notes, mark the Stage 3 items as done or moved to Stage 5 (portfolio id returned with search results).
- [ ] **Step 6:** Commit.
