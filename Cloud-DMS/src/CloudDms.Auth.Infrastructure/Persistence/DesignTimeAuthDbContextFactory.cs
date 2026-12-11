using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
namespace CloudDms.Auth.Infrastructure.Persistence;
public sealed class DesignTimeAuthDbContextFactory : IDesignTimeDbContextFactory<AuthDbContext>
{
    public AuthDbContext CreateDbContext(string[] args)
    {
        // --connection <connstr> khi chay dotnet ef database update
        var connIndex = System.Array.IndexOf(args, "--connection");
        var conn = connIndex >= 0 && connIndex + 1 < args.Length
            ? args[connIndex + 1]
            : "Server=127.0.0.1;Database=cloud_dms_auth_design_only;User ID=design_only";
        return new(new DbContextOptionsBuilder<AuthDbContext>()
            .UseMySql(conn, new MySqlServerVersion(new Version(8, 0, 36))).Options);
    }
}
