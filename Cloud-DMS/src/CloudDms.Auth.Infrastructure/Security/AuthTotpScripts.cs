namespace CloudDms.Auth.Infrastructure.Security;
public static class AuthTotpScripts
{
    public static void Register(RedisOptions options)
    {
        using var source = typeof(AuthTotpScripts).Assembly.GetManifestResourceStream("CloudDms.Auth.Infrastructure.Security.Scripts.complete-totp.lua")
            ?? throw new InvalidOperationException("TOTP attempt script is missing.");
        using var reader = new StreamReader(source); options.Scripts.Add("complete-totp", reader.ReadToEnd());
    }
}
