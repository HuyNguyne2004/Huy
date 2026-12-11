using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Files.Commands.ManageAccess;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
namespace CleanArchCqrs.Application.Features.Files.Commands.PermanentDeleteFile;
public record PermanentDeleteFileCommand(Guid FileId,string IdempotencyKey) : IRequest<MutationReceipt>;
public sealed class PermanentDeleteFileCommandHandler(
    FileMutationService mutations,
    IApplicationDbContext db,
    IMinioBufferService minio,
    ILogger<PermanentDeleteFileCommandHandler> logger)
    : IRequestHandler<PermanentDeleteFileCommand,MutationReceipt>
{
    public async Task<MutationReceipt> Handle(PermanentDeleteFileCommand request,CancellationToken ct)
    {
        var receipt = await mutations.ChangeLifecycleAsync(request.FileId,FileLifecycle.Purging,request.IdempotencyKey,ct);
        // C7: ChangeLifecycleAsync already released file.SizeBytes quota; only clean up MinIO object here.
        await DeleteMinioObjectAsync(request.FileId,db,minio,logger,ct);
        return receipt;
    }

    /// <summary>
    /// Public for tests: cleans MinIO buffer object for the file's current version (B.6, spec 5.5).
    /// Quota is released by FileMutationService.ChangeLifecycleAsync — do NOT release again here.
    /// </summary>
    public static async Task DeleteMinioObjectAsync(
        Guid fileId,IApplicationDbContext db,
        IMinioBufferService minio,ILogger logger,CancellationToken ct)
    {
        var version = await db.FileContentVersions.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(v => v.FileId == fileId && v.PhysicalStorageDeletedAt == null,ct);
        if (version?.MinioObjectKey == null) return;

        try { await minio.DeleteAsync(version.MinioObjectKey,ct); }
        catch (Exception ex) { logger.LogWarning(ex,"Best-effort MinIO delete failed for version {Id}.",version.Id); }
    }
}
