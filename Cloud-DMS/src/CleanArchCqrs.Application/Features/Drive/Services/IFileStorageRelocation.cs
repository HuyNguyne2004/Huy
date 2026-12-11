using CleanArchCqrs.Domain.Entities;

namespace CleanArchCqrs.Application.Features.Drive.Services;

public interface IFileStorageRelocation
{
    // Returns a persisted Moving journal; caller commits Completed with its logical transaction.
    Task<StorageMoveOperation> PrepareRootRestoreAsync(FileEntry file, Guid actorId, CancellationToken ct);
}
