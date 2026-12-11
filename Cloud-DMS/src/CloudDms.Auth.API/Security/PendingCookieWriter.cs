namespace CloudDms.Auth.API.Security;
public sealed class PendingCookieWriter
{
    public const string Name = "__Secure-cloud-dms-pending";
    private static CookieOptions Options(DateTimeOffset? expires = null) => new()
    { HttpOnly = true, Secure = true, SameSite = SameSiteMode.Lax, Path = "/api/auth", Expires = expires, IsEssential = true };
    public void Write(HttpResponse response, string pendingToken, DateTimeOffset expires) =>
        response.Cookies.Append(Name, pendingToken, Options(expires));
    public void Clear(HttpResponse response) => response.Cookies.Delete(Name, Options());
}
