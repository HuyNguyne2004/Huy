using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Domain.Entities;

namespace CleanArchCqrs.Tests.Common;

public sealed class TestFolderStorageLifecycle(IApplicationDbContext db) : IFolderStorageLifecycle
{
    public Task StageAsync(Folder folder, DriveRef drive, CancellationToken ct) => Task.CompletedTask;
    public async Task CreateAsync(Folder folder, DriveRef drive, CancellationToken ct) => await db.SaveChangesAsync(ct);
    public Task EnsureAsync(Guid folderId, CancellationToken ct, bool allowDeleted = false) => Task.CompletedTask;
}
