namespace SessionPoc.Session;

public static class SessionDefaults
{
    public const string Scheme = "Cookies";
    /// <summary>
    /// The __Host- prefix makes a browser accept the cookie only with Secure, Path=/ and no Domain, from an https page.
    /// So it is sent only to this host, and no other host or path can set or replace it.
    /// </summary>
    public const string CookieName = "__Host-portal.auth";

    /// <summary>Every /api/* request through Legacy.Mvc must carry this header (any value; the SPA sends "1").</summary>
    public const string CsrfHeader = "X-Portal-Csrf";

    public const string ApplicationName = "portfolio-desk";
    public const string TicketKeyPrefix = "auth:ticket:";
    public const string TokenKeyPrefix = "auth:tokens:";
    public const string DataProtectionKey = "dataprotection:keys";

    /// <summary>Ticket property that holds the session key, so a request can find its own key later.</summary>
    public const string SessionKeyItem = ".sessionKey";
}
