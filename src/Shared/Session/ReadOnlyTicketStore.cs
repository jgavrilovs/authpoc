using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace SessionPoc.Session;

/// <summary>
/// Portal.Api's view of the session: it can read a ticket, never change one.
/// The cookie handler calls RemoveAsync for an expired ticket and RenewAsync when sliding, so both are ignored here.
/// </summary>
public sealed class ReadOnlyTicketStore(RedisTicketStore inner) : ITicketStore
{
    public Task<string> StoreAsync(AuthenticationTicket ticket) =>
        throw new InvalidOperationException("Portal.Api must not create sessions.");

    public Task RenewAsync(string key, AuthenticationTicket ticket) => Task.CompletedTask;

    public Task<AuthenticationTicket?> RetrieveAsync(string key) => inner.RetrieveAsync(key);

    public Task RemoveAsync(string key) => Task.CompletedTask;
}
