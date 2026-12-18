import { type FormEvent, type MouseEvent, useCallback, useEffect, useRef, useState } from "react";
import {
  ApiError, type CompanySearch, type Me, type Settings, getMe, getSettings, searchCompanies, setMode, setPortfolio,
} from "./api";

type Results = { query: string } & CompanySearch;

const utcTime = (iso: string) => new Date(iso).toISOString().slice(11, 19) + " UTC";

type Failure = { error: ApiError; query: string };

function Notice({ error, onRetry, onLeave }: { error: ApiError; onRetry: () => void; onLeave: (e: MouseEvent<HTMLAnchorElement>) => void }) {
  if (error.kind === "forbidden")
    return (
      <p className="notice" data-tone="error" role="alert">
        This portfolio is no longer yours, so its companies cannot be shown. <a href="/logout" onClick={onLeave}>Log out</a> and sign in again.
      </p>
    );
  return (
    <p className="notice" data-tone="error" role="alert">
      Something went wrong. <button className="button" data-variant="quiet" onClick={onRetry}>Try again</button>
    </p>
  );
}

export function App() {
  const [me, setMe] = useState<Me | null>(null);
  const [settings, setSettings] = useState<Settings | null>(null);
  const [results, setResults] = useState<Results | null>(null);
  const [error, setError] = useState<Failure | null>(null);
  /** The portfolio name, when another tab changed the portfolio and the last search moved to it. */
  const [changed, setChanged] = useState<string | null>(null);
  const [text, setText] = useState("");
  const [changing, setChanging] = useState(false);
  const latest = useRef(0);
  /** The settings write in flight, if any. A link that leaves the page waits for it. */
  const writing = useRef<Promise<void> | null>(null);

  // Each run gets a number; a response that is no longer the latest run is dropped.
  // shown: the portfolio the page shows. Without it (after this page's own change, a retry before the first load)
  // /api/me/settings is read first.
  const run = useCallback(async (q: string, shown?: number) => {
    const id = ++latest.current;
    try {
      const portfolioId = shown ?? (await getSettings()).portfolio.id;
      if (id !== latest.current) return;
      let found: CompanySearch;
      let changed = false;
      try {
        found = await searchCompanies(q, portfolioId);
      } catch (e) {
        if (!(e instanceof ApiError && e.kind === "portfolio_changed")) throw e;
        // Another tab changed the portfolio. Read the current one and search again for it.
        changed = true;
        const fresh = await getSettings();
        if (id !== latest.current) return;
        found = await searchCompanies(q, fresh.portfolio.id);
      }
      if (id !== latest.current) return;
      // Fetched after the search has answered, not in parallel: only then does /api/me see the renewal the search caused.
      const [current, currentSettings] = await Promise.all([getMe(), getSettings()]);
      if (id !== latest.current) return;
      setMe(current);
      setSettings(currentSettings);
      setResults({ query: q, ...found });
      setChanged(changed ? found.portfolio.name : null);
      setError(null);
    } catch (e) {
      if (id !== latest.current) return;
      setError({ error: e instanceof ApiError ? e : new ApiError("failed"), query: q });
    }
  }, []);

  // Every boot starts from the server: the settings, the name and the session are loaded before the first search.
  // Nothing is kept in localStorage or sessionStorage.
  useEffect(() => {
    void (async () => {
      try {
        const [first, firstSettings] = await Promise.all([getMe(), getSettings()]);
        setMe(first);
        setSettings(firstSettings);
        void run("", firstSettings.portfolio.id);
      } catch (e) {
        setError({ error: e instanceof ApiError ? e : new ApiError("failed"), query: "" });
      }
    })();
  }, [run]);

  const search = (q: string) => { setText(q); void run(q, settings?.portfolio.id); };
  // Send the change, then run the current search again. With no portfolio given, the run reads the settings first, so
  // this page's own change is not taken for a change in another tab.
  const change = async (send: () => Promise<void>) => {
    const q = results?.query ?? "";
    setChanging(true);
    const write = send();
    writing.current = write;
    try {
      await write;
    } catch (e) {
      setError({ error: e instanceof ApiError ? e : new ApiError("failed"), query: q });
      return;
    } finally {
      writing.current = null;
      setChanging(false);
    }
    void run(q);
  };
  // A link that leaves the SPA, clicked while a settings write is in flight: wait for the write (it may fail), then go.
  // So the next page never loads before the write has landed. With no write in flight the browser follows the link.
  const leave = (e: MouseEvent<HTMLAnchorElement>) => {
    const write = writing.current;
    if (!write) return;
    e.preventDefault();
    const href = e.currentTarget.href;
    void write.catch(() => {}).then(() => location.assign(href));
  };
  const submit = (e: FormEvent) => { e.preventDefault(); search(text); };

  const searched = results !== null && results.query !== "";
  // Label results with the portfolio the search answered for, not with what /api/me says.
  const portfolio = results?.portfolio.name;

  return (
    <>
      <header className="topbar">
        <a className="brand" href="/" onClick={leave}>Portfolio Desk</a>
        <span className="badge">SPA</span>
        {me && (
          <>
            <nav className="topbar-nav" aria-label="Main">
              <a href="/companies" onClick={leave}>Companies</a>
              <a href="/app/" aria-current="page" onClick={leave}>Explorer</a>
            </nav>
            <div className="topbar-user">
              <span>{me.name} <span className="muted">{me.idp === "staff" ? "staff" : "customer"}</span></span>
              <a className="button" data-variant="quiet" href="/logout" onClick={leave}>Log out</a>
            </div>
          </>
        )}
      </header>

      <main className="page">
        {me && settings && (
          <>
            <div className="page-head">
              <h1>Companies</h1>
              <div className="controls">
                <div className="switch">
                  <span className="switch-label muted" id="portfolio-label">Portfolio</span>
                  <div className="switch-options" role="group" aria-labelledby="portfolio-label">
                    {settings.portfolios.map((p) => (
                      <button key={p.id} type="button" aria-pressed={p.id === settings.portfolio.id} disabled={changing}
                        onClick={() => void change(() => setPortfolio(p.id))}>{p.name}</button>
                    ))}
                  </div>
                </div>
                <div className="switch">
                  <span className="switch-label muted" id="mode-label">Mode</span>
                  <div className="switch-options" role="group" aria-labelledby="mode-label">
                    {["Simple", "Advanced"].map((m) => (
                      <button key={m} type="button" aria-pressed={m === settings.mode} disabled={changing}
                        onClick={() => void change(() => setMode(m))}>{m}</button>
                    ))}
                  </div>
                </div>
              </div>
            </div>

            <form className="search" onSubmit={submit} role="search">
              <label htmlFor="q">Search by name</label>
              <input id="q" name="q" type="search" value={text} onChange={(e) => setText(e.target.value)} autoComplete="off" />
              <button className="button">Search</button>
            </form>
          </>
        )}

        {changed && !error && (
          <p className="notice" role="status">The portfolio was changed in another tab. You are now looking at {changed}.</p>
        )}

        {error && <Notice error={error.error} onRetry={() => void run(error.query, settings?.portfolio.id)} onLeave={leave} />}

        {!error && results && settings && (results.companies.length === 0 ? (
          <p className="notice">
            No company in {portfolio} has “{results.query}” in its name.{" "}
            <a href="/app/" onClick={(e) => { e.preventDefault(); search(""); }}>Show all</a>
          </p>
        ) : (
          <table className="results">
            <caption>
              {results.companies.length} {results.companies.length === 1 ? "company" : "companies"}{" "}
              {searched ? `matching “${results.query}”` : `in ${portfolio}`}
              {searched && (
                <a href="/app/" onClick={(e) => { e.preventDefault(); search(""); }}>Show all</a>
              )}
            </caption>
            <thead>
              <tr><th scope="col">Name</th><th scope="col">Sector</th><th scope="col">Country</th></tr>
            </thead>
            <tbody>
              {results.companies.map((c) => (
                <tr key={c.id}><td>{c.name}</td><td>{c.sector}</td><td>{c.country}</td></tr>
              ))}
            </tbody>
          </table>
        ))}
      </main>

      {me && (
        <footer className="session-strip" aria-label="Session">
          <p className="session-strip-key">Session <code>{me.session.keyPrefix}…</code></p>
          <dl>
            <div>
              <dt>Renewed at</dt>
              <dd><time dateTime={me.session.renewedAt}>{utcTime(me.session.renewedAt)}</time></dd>
            </div>
            <div>
              <dt>Expires at</dt>
              <dd><time dateTime={me.session.expiresAt}>{utcTime(me.session.expiresAt)}</time></dd>
            </div>
            {me.session.tokenExpiresAt && (
              <div>
                <dt>Token expires at</dt>
                <dd><time dateTime={me.session.tokenExpiresAt}>{utcTime(me.session.tokenExpiresAt)}</time></dd>
              </div>
            )}
            {settings && settings.version > 0 && (
              <div>
                <dt>Settings version</dt>
                <dd>{settings.version}</dd>
              </div>
            )}
          </dl>
        </footer>
      )}
    </>
  );
}
