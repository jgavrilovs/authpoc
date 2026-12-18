/** Who is signed in, and the session. tokenExpiresAt: when the access token expires; null for a session without tokens. */
export type Me = {
  name: string;
  idp: string;
  session: { keyPrefix: string; renewedAt: string; expiresAt: string; tokenExpiresAt: string | null };
};

/** The settings, loaded from the server on every boot and never kept in the browser. version: 0 in Ticket storage. */
export type Settings = {
  portfolio: { id: number; name: string };
  portfolios: { id: number; name: string }[];
  mode: string;
  version: number;
};

export type Company = { id: number; name: string; sector: string; country: string };

/** The results and the portfolio they came from. */
export type CompanySearch = { portfolio: { id: number; name: string }; companies: Company[] };

/**
 * forbidden: the portfolio is not the user's own (403). portfolio_changed: the search sent a portfolio that is no
 * longer the current one (409; the server decides this). failed: anything else.
 */
export class ApiError extends Error {
  constructor(public kind: "forbidden" | "portfolio_changed" | "failed") {
    super(kind);
  }
}

/**
 * Every call to the API goes through here. X-Portal-Csrf is the CSRF defence: Legacy.Mvc rejects any /api/* request
 * without it, and a page on another site cannot send it (a custom header needs a CORS preflight, which no policy allows).
 */
async function request(url: string, init: RequestInit = {}): Promise<Response> {
  let response: Response;
  try {
    response = await fetch(url, { ...init, headers: { Accept: "application/json", "X-Portal-Csrf": "1", ...init.headers } });
  } catch {
    throw new ApiError("failed");
  }
  if (response.status === 401) {
    // Signed out: sign in again and come back to the SPA. The page is going away, so never settle.
    location.assign("/?returnUrl=/app/");
    return new Promise<Response>(() => {});
  }
  if (response.status === 403) throw new ApiError("forbidden");
  if (response.status === 409) {
    const body: { reason?: string } | null = await response.json().catch(() => null);
    if (body?.reason === "portfolio_changed") throw new ApiError("portfolio_changed");
  }
  if (!response.ok) throw new ApiError("failed");
  return response;
}

async function get<T>(url: string, headers: Record<string, string> = {}): Promise<T> {
  return (await request(url, { headers })).json();
}

async function put(url: string, body: unknown): Promise<void> {
  await request(url, { method: "PUT", headers: { "Content-Type": "application/json" }, body: JSON.stringify(body) });
}

export const getMe = () => get<Me>("/api/me");

export const getSettings = () => get<Settings>("/api/me/settings");

/** portfolioId: the portfolio the page shows. The server answers 409 (portfolio_changed) when it is no longer the current one. */
export const searchCompanies = (q: string, portfolioId: number) =>
  get<CompanySearch>(`/api/companies?q=${encodeURIComponent(q)}`, { "X-Portfolio-Id": String(portfolioId) });

export const setPortfolio = (portfolioId: number) => put("/api/me/settings/portfolio", { portfolioId });

export const setMode = (mode: string) => put("/api/me/settings/mode", { mode });
