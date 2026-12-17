namespace SessionPoc.Session;

public static class SessionDefaults
{
    public const string Scheme = "Cookies";
    public const string CookieName = "portal.auth";
    public const string ApplicationName = "portfolio-desk";
    public const string TicketKeyPrefix = "auth:ticket:";
    public const string DataProtectionKey = "dataprotection:keys";

    /// <summary>Ticket property that holds the session key, so a request can find its own key later.</summary>
    public const string SessionKeyItem = ".sessionKey";
}
