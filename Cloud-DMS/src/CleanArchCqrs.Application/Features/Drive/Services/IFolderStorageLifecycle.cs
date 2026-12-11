using CleanArchCqrs.Domain.Entities;

namespace CleanArchCqrs.Application.Features.Drive.Services;

public interface IFolderStorageLifecycle
{
    // Stage provisioning in the caller transaction; recovery performs remote work after commit.
    Task StageAsync(Folder folder, DriveRef drive, CancellationToken ct);
    Task CreateAsync(Folder folder, DriveRef drive, CancellationToken ct);
    Task EnsureAsync(Guid folderId, CancellationToken ct, bool allowDeleted = false);
}
