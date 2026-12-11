using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Infrastructure.Persistence;
using CleanArchCqrs.Infrastructure.Services;
using CleanArchCqrs.Infrastructure.Services.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

// Xoa file/folder vat ly tren Google Drive/OneDrive/S3 ma he thong da tao (theo DB), truoc khi wipe DB.
// Mac dinh chi liet ke (dry-run); them --execute de xoa that.
// Can: ConnectionStrings__DMS (env). Encryption:SecretKey lay tu user-secrets cua DMS API.
var execute = args.Contains("--execute");
var config = new ConfigurationBuilder().AddUserSecrets<Marker>().AddEnvironmentVariables().Build();
var conn = config["ConnectionStrings:DMS"] ?? throw new InvalidOperationException("Thieu ConnectionStrings__DMS");

var options = new DbContextOptionsBuilder<AppDbContext>().UseMySql(conn, new MySqlServerVersion(new Version(8, 4, 0))).Options;
await using var db = new AppDbContext(options, new DateTimeProvider());
var factory = new StorageServiceFactory(new AesEncryptionService(config), config, NullLogger<OneDriveStorageService>.Instance);

int ok = 0, gone = 0, failed = 0;
async Task Run(string label, Func<Task> action)
{
    if (!execute) { Console.WriteLine($"[dry-run] {label}"); return; }
    try { await action(); ok++; Console.WriteLine($"[xoa] {label}"); }
    catch (Exception ex) when (ex.Message.Contains("404") || ex.Message.Contains("NotFound") || ex.Message.Contains("not found", StringComparison.OrdinalIgnoreCase))
    { gone++; Console.WriteLine($"[da mat] {label}"); }
    catch (Exception ex) { failed++; Console.WriteLine($"[LOI] {label}: {ex.GetType().Name}: {ex.Message.Split('\n')[0]}"); }
}

foreach (var p in await db.StorageProviders.AsNoTracking().Where(x => x.Type != StorageProviderType.Local).ToListAsync())
{
    var svc = factory.CreateService(p);
    Console.WriteLine($"== {p.Name} ({p.Type}) {p.Id}");

    // Folder: Drive/OneDrive xoa de quy theo ExternalFolders; S3 khong co folder that (DeleteFolderAsync la no-op).
    foreach (var f in await db.ExternalFolders.AsNoTracking().Where(x => x.StorageProviderId == p.Id).ToListAsync())
        await Run($"folder {f.NodeKind} {f.ExternalFolderId}", () => svc.DeleteFolderAsync(f.ExternalFolderId));

    var keys = await db.FileChunks.AsNoTracking().Where(c => c.StorageProviderId == p.Id).Select(c => c.ObjectKey)
        .Union(db.FileContentVersions.AsNoTracking().Where(v => v.ProviderId == p.Id).Select(v => v.ObjectKey))
        .Distinct().ToListAsync();
    foreach (var k in keys)
        await Run($"object {k}", () => svc.DeleteFileAsync(k));
}
Console.WriteLine(execute ? $"Xong: xoa={ok}, da mat={gone}, loi={failed}" : "Dry-run xong. Chay lai voi --execute de xoa that.");
return failed == 0 ? 0 : 1;

internal sealed class Marker;
