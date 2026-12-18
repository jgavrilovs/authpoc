# Stage 6: SPA hygiene

**Goal:** The SPA and the API treat each other strictly. `/api/*` answers 401 or 403 and never a login redirect. Every `/api/*` request must carry a custom header, as the CSRF defence, and is rejected without it. The auth cookie is `__Host-portal.auth`: Secure, HttpOnly, SameSite, path `/`, no Domain. The SPA loads the settings from `GET /api/me/settings` on every boot, and waits for a settings write to finish before it lets the browser leave the page.

**Architecture:** The header check sits in Legacy.Mvc, the only entry point, in front of both its own `/api/*` endpoints and the proxy. Portal.Api gets the new read-only `GET /api/me/settings`.

**Spec:** `docs/superpowers/specs/2026-12-17-session-poc-design.md`. Notes: `docs/superpowers/specs/2026-12-17-later-stage-notes.md` (Stage 6).

## Global Constraints

- Target `net11.0`; nullable on; warnings are errors. No global installs. No commercial libraries. No new NuGet or npm packages.
- Check official docs or source for every framework or browser behaviour you rely on (cookie prefixes, what makes a cross-site request need a CORS preflight, .NET 11 antiforgery); report anything you could not verify.
- Portal.Api never writes the session, the tokens or the settings.
- No CORS policy is added anywhere: the header defence depends on cross-site scripts being unable to send a custom header.
- No sleeps or retries to order requests in tests. A timeout that only fails a hung test is fine.
- Keep code small and readable; this is a learning lab. No handling of rare edge cases beyond what the task lists.
- No real secrets. Nothing is pushed. Commit on the current branch `stage-6-spa-hygiene`.
- Commit messages end with the Co-Authored-By line your own session gives you, naming the model that wrote the commit.
- Tests need Docker (Testcontainers). Run them with `dotnet test` from the repo root; the whole suite must pass.

---

### Task 1: Header, cookie, settings on boot

**Files:**
- Modify: `src/Shared/Session/SessionDefaults.cs`, `SessionServiceCollectionExtensions.cs`, `src/Legacy.Mvc/Program.cs`, `Controllers/SettingsController.cs`, `src/Portal.Api/Controllers/MeController.cs` (or a new settings controller beside it), `src/spa/src/App.tsx`, `src/spa/src/api.ts`, `README.md`, `docs/superpowers/specs/2026-12-17-later-stage-notes.md`
- Test: `tests/SessionPoc.Tests/` (new `SpaHygieneTests.cs`; helpers and existing tests that call `/api/*` through Legacy.Mvc)

**Interfaces produced:**
- Header `X-Portal-Csrf: 1` (name in `SessionDefaults`). Legacy.Mvc rejects any request whose path starts with `/api/` and lacks it, whatever the method, before authentication-dependent work and before proxying: 400 with `{ "reason": "csrf_header_required" }`.
- Cookie name `__Host-portal.auth`.
- `GET /api/me/settings` (Portal.Api): `{ "portfolio": { "id", "name" }, "portfolios": [ ... ], "mode", "version" }`. `GET /api/me` keeps identity and session only: `{ name, idp, session }`.

**Rules:**
- The header check is one small piece of middleware (or an endpoint filter group) in Legacy.Mvc. The settings endpoints there keep `[IgnoreAntiforgeryToken]`; rewrite their comment: the header is now their protection, and say in one or two sentences why a custom header stops a cross-site form or script (check this against documentation, do not write it from memory). .NET 11's automatic antiforgery check covers only endpoints with antiforgery metadata, so it does not cover the proxy route.
- Cookie: keep Secure, HttpOnly, SameSite=Lax; make sure the emitted `Set-Cookie` has `path=/` and no `domain`, on sign-in, on renewal and on the deleting cookie at logout. A browser ignores a `__Host-` cookie that breaks those rules, so assert the exact attributes in a test.
- `/api/*` never redirects to a login: signed out is 401 and forbidden is 403, with no `Location` header, for Legacy.Mvc's own API endpoints and for proxied ones. An unknown `/api/...` path is 404 from the API, never the SPA's `index.html`.
- SPA: one `request` function in `api.ts` adds the header to every call. On every boot the SPA loads `/api/me/settings` (and `/api/me` for the name and session strip) before the first search; it keeps no settings in `localStorage` or `sessionStorage`. While a settings write is in flight, a click on a link that leaves the SPA (Companies, Log out, the brand link) waits for the write to finish and then navigates, so the next page never loads before the write has landed.
- Existing tests that call `/api/*` through Legacy.Mvc need the header: add it in one place (the test client helper), not test by test.

**Tests** in `SpaHygieneTests` (collection `Infra`):
- `Api_request_without_the_header_is_400` for a proxied GET, for `PUT /api/me/settings/portfolio` (and the portfolio is unchanged), and for a signed-out request (400, not 401: the header is checked first).
- `Api_request_with_the_header_passes`.
- `Legacy_pages_do_not_need_the_header` (`GET /companies`, `POST /suggestions` with its antiforgery token).
- `Auth_cookie_has_the_host_prefix_and_its_attributes`: name `__Host-portal.auth`; `secure`, `httponly`, `samesite=lax`, `path=/`, no `domain`; on sign-in, on a renewal (clock past half-life) and on logout's deleting cookie.
- `Api_never_redirects_to_login`: signed out 401 and foreign portfolio 403 without `Location`, for `/api/me`, `/api/companies`, `/api/me/settings` and `PUT /api/me/settings/mode`.
- `Unknown_api_path_is_404_not_the_spa`.
- `Settings_endpoint_has_the_documented_shape`; `Me_no_longer_carries_settings`.

- [ ] **Step 1:** Write the failing tests.
- [ ] **Step 2:** Implement the server side.
- [ ] **Step 3:** Implement the SPA; `npm --prefix src/spa run build` must succeed.
- [ ] **Step 4:** Run `dotnet test`; expect all PASS. Also run `Settings__Storage=Ticket dotnet test --filter-trait "Category=Race"` and confirm it still shows exactly the 2 lost-update failures.
- [ ] **Step 5:** README: Stage 6 is current and the lab is complete; "What to try in Stage 6" (a `curl -k` call to `/api/me` without the header and with it; the cookie's name and attributes in the browser's developer tools); a short section "SPA rules" in plain words (401/403 instead of redirects, the header and why it works, the cookie prefix and what it guarantees, settings loaded on every boot, the write awaited before leaving). Check the whole README once from top to bottom: it must say how to run the lab, how to run the race tests in both modes, and explain each race and why its fix removes it; fix anything an earlier stage left stale. In the later-stage notes mark Stage 6 done.
- [ ] **Step 6:** Commit.
