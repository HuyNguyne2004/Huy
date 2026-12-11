using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;

namespace CleanArchCqrs.Tests.Common;

// Command validation tests isolate the move orchestration, which has separate provider/saga tests.
public sealed class TestPhysicalFirstMoveService(IApplicationDbContext db, IPhysicalMoveService? observer = null) : IPhysicalFirstMoveService
{
    public async Task ExecuteAsync(PhysicalMoveIntent intent, Func<CancellationToken, Task> stageMapping, CancellationToken ct)
    {
        if (observer is not null && intent.IsFolder)
            await observer.MoveAsync(StorageNode.ForFolder(intent.ResourceId), intent.DestinationId.HasValue
                ? StorageNode.ForFolder(intent.DestinationId.Value) : null, intent.Drive, ct);
        await stageMapping(ct);
        await db.SaveChangesAsync(ct);
    }
    public Task<StorageMoveReport> ReportAsync(PhysicalMoveIntent intent, CancellationToken ct) =>
        Task.FromResult(new StorageMoveReport(true, null, 0));
}
