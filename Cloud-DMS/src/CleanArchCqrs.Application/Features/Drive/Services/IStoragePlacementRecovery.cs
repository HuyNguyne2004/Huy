namespace CleanArchCqrs.Application.Features.Drive.Services;

public interface IStoragePlacementRecovery
{
    Task RelocateAsync(Guid resourceId, bool isFolder, CancellationToken ct);
    Task RecordAsync(Guid resourceId, bool isFolder, CancellationToken ct);
}
