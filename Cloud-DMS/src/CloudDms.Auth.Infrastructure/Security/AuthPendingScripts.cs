namespace CloudDms.Auth.Infrastructure.Security;
public static class AuthPendingScripts
{
    public static void Register(RedisOptions options)
    {
        using var source = typeof(AuthPendingScripts).Assembly.GetManifestResourceStream("CloudDms.Auth.Infrastructure.Security.Scripts.pending-token.lua")
            ?? throw new InvalidOperationException("Pending token script is missing.");
        using var reader = new StreamReader(source); options.Scripts.Add("pending-token", reader.ReadToEnd());
    }
}
