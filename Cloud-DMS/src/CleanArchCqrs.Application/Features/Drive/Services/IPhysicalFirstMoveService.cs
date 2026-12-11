namespace CleanArchCqrs.Application.Features.Drive.Services;

public sealed record PhysicalMoveIntent(bool IsFolder, Guid ResourceId, Guid? DestinationId,
    DriveRef Drive, long SourceVersion, string Name, string? RequestKey = null, bool AllowDeleted = false);
public sealed record StorageMoveReport(bool CanMove, string? IssueCode, int PhysicalSteps);

public interface IPhysicalFirstMoveService
{
    /// <summary>Precheck and obtain provider acknowledgement of relocation, then stage and atomically commit logical placement and completion.</summary>
    Task ExecuteAsync(PhysicalMoveIntent intent, Func<CancellationToken, Task> stageMapping, CancellationToken ct);
    Task<StorageMoveReport> ReportAsync(PhysicalMoveIntent intent, CancellationToken ct);
}
