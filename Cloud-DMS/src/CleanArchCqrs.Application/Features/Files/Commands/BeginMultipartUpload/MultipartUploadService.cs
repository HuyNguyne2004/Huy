using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Files.LargeUpload;
using CleanArchCqrs.Application.Features.Quota;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;

public sealed record BeginMultipartUploadCommand(string FileName, long SizeBytes, Guid? FolderId,
    Guid? ReplaceFileId, string IdempotencyKey, DriveKind Drive = DriveKind.Personal,
    Guid? DepartmentId = null, string? ArchiveKind = "file", int? RetentionDays = null)
    : MediatR.IRequest<MultipartUploadSessionDto>;
public sealed record MultipartUploadSessionDto(Guid SessionId, Guid FileId, long DocumentVersion,
    DateTimeOffset ExpiresAt, long ReservedBytes, string Protocol = "S3Multipart",
    string? DirectUploadUrl = null, int RecommendedChunkSizeBytes = 3276800,
    bool IsLargeFile = false, int PartSizeBytes = 0, int? TotalParts = null,
    int MaxConcurrency = 1, DateTimeOffset IdleExpiresAt = default, DateTimeOffset AbsoluteExpiresAt = default);
public sealed record PresignMultipartPartCommand(Guid SessionId, int PartNumber, string? ChecksumSha256 = null)
    : MediatR.IRequest<MultipartPartUrlDto>;
public sealed record MultipartPartUrlDto(Uri Url, DateTimeOffset ExpiresAt);

/// <summary>
/// Đẩy một phần dữ liệu lên provider QUA BACKEND thay vì để trình duyệt PUT thẳng.
/// Cần cho Google Drive: phiên resumable do backend tạo nên Google không cấp quyền CORS cho
/// origin của trang web, mọi PUT từ trình duyệt bị chặn ngay (405 + thiếu
/// Access-Control-Allow-Origin). Server gọi thì không vướng CORS.
/// </summary>
public sealed record ProxyUploadPartCommand(Guid SessionId, int PartNumber, Stream Content,
    long Offset, long ContentLength) : MediatR.IRequest<ProxyUploadPartDto>;
/// <param name="ConfirmedBytes">Tổng số byte provider xác nhận đã nhận, dùng làm offset kế tiếp.</param>
public sealed record ProxyUploadPartDto(long ConfirmedBytes, bool IsComplete, string? ETag = null);
public sealed record CompleteMultipartUploadCommand(Guid SessionId, IReadOnlyList<MultipartPart>? Parts = null,
    string? ExternalCloudFileId = null)
    : MediatR.IRequest<MultipartCompletionDto>;
public sealed record MultipartCompletionDto(Guid FileId, long DocumentVersion, MutationReceipt Receipt);
public sealed record AbortMultipartUploadCommand(Guid SessionId) : MediatR.IRequest<bool>;
public sealed record HeartbeatUploadSessionCommand(Guid SessionId, long ReportedUploadedBytes)
    : MediatR.IRequest<HeartbeatUploadSessionDto>;
public sealed record HeartbeatUploadSessionDto(DateTimeOffset ExpiresAt);

public sealed class BeginMultipartUploadHandler(MultipartUploadService service)
    : MediatR.IRequestHandler<BeginMultipartUploadCommand, MultipartUploadSessionDto>
{
    public Task<MultipartUploadSessionDto> Handle(BeginMultipartUploadCommand request, CancellationToken ct) =>
        service.BeginAsync(request, ct);
}
public sealed class PresignMultipartPartHandler(MultipartUploadService service)
    : MediatR.IRequestHandler<PresignMultipartPartCommand, MultipartPartUrlDto>
{
    public Task<MultipartPartUrlDto> Handle(PresignMultipartPartCommand request, CancellationToken ct) =>
        service.PresignAsync(request, ct);
}
public sealed class ProxyUploadPartHandler(MultipartUploadService service)
    : MediatR.IRequestHandler<ProxyUploadPartCommand, ProxyUploadPartDto>
{
    public Task<ProxyUploadPartDto> Handle(ProxyUploadPartCommand request, CancellationToken ct) =>
        service.ProxyUploadPartAsync(request, ct);
}
public sealed class CompleteMultipartUploadHandler(MultipartUploadService service)
    : MediatR.IRequestHandler<CompleteMultipartUploadCommand, MultipartCompletionDto>
{
    public Task<MultipartCompletionDto> Handle(CompleteMultipartUploadCommand request, CancellationToken ct) =>
        service.CompleteAsync(request, ct);
}
public sealed class AbortMultipartUploadHandler(MultipartUploadService service)
    : MediatR.IRequestHandler<AbortMultipartUploadCommand, bool>
{
    public Task<bool> Handle(AbortMultipartUploadCommand request, CancellationToken ct) =>
        service.AbortAsync(request, ct);
}
public sealed class HeartbeatUploadSessionHandler(MultipartUploadService service)
    : MediatR.IRequestHandler<HeartbeatUploadSessionCommand, HeartbeatUploadSessionDto>
{
    public Task<HeartbeatUploadSessionDto> Handle(HeartbeatUploadSessionCommand request, CancellationToken ct) =>
        service.HeartbeatAsync(request.SessionId, request.ReportedUploadedBytes, ct);
}

// ── Session status / list / resume ──────────────────────────────────────────

public sealed record GetUploadSessionQuery(Guid SessionId)
    : MediatR.IRequest<CleanArchCqrs.Application.Features.Files.DTOs.UploadSessionStatusDto>;
public sealed record ListPendingUploadSessionsQuery()
    : MediatR.IRequest<IReadOnlyList<CleanArchCqrs.Application.Features.Files.DTOs.UploadSessionStatusDto>>;
public sealed record ResumeUploadSessionCommand(Guid SessionId)
    : MediatR.IRequest<CleanArchCqrs.Application.Features.Files.DTOs.ResumeUploadSessionDto>;

public sealed class GetUploadSessionHandler(MultipartUploadService service)
    : MediatR.IRequestHandler<GetUploadSessionQuery, CleanArchCqrs.Application.Features.Files.DTOs.UploadSessionStatusDto>
{
    public Task<CleanArchCqrs.Application.Features.Files.DTOs.UploadSessionStatusDto> Handle(
        GetUploadSessionQuery request, CancellationToken ct) =>
        service.GetSessionAsync(request.SessionId, ct);
}
public sealed class ListPendingUploadSessionsHandler(MultipartUploadService service)
    : MediatR.IRequestHandler<ListPendingUploadSessionsQuery, IReadOnlyList<CleanArchCqrs.Application.Features.Files.DTOs.UploadSessionStatusDto>>
{
    public Task<IReadOnlyList<CleanArchCqrs.Application.Features.Files.DTOs.UploadSessionStatusDto>> Handle(
        ListPendingUploadSessionsQuery request, CancellationToken ct) =>
        service.ListPendingAsync(ct);
}
public sealed class ResumeUploadSessionHandler(MultipartUploadService service)
    : MediatR.IRequestHandler<ResumeUploadSessionCommand, CleanArchCqrs.Application.Features.Files.DTOs.ResumeUploadSessionDto>
{
    public Task<CleanArchCqrs.Application.Features.Files.DTOs.ResumeUploadSessionDto> Handle(
        ResumeUploadSessionCommand request, CancellationToken ct) =>
        service.ResumeSessionAsync(request.SessionId, ct);
}

public sealed class MultipartUploadService(
    IApplicationDbContext db, UploadAuthorization authorization,
    UploadQuota quota, IStorageServiceFactory storageFactory,
    IAuthorizationMutationCoordinator coordinator, IConfiguration configuration,
    IDriveAccessService driveAccess, IQuotaPlacementService quotaPlacement,
    IExternalFolderService externalFolderService,
    IHandoverLockGuard? lockGuard = null,
    IOptions<LargeUploadOptions>? largeUploadOptions = null,
    IProviderLimitDetector? providerLimitDetector = null,
    IMemoryCache? memoryCache = null,
    IZipManifestReader? zipManifestReader = null,
    IMinioBufferService? minioBuffer = null,
    IMinioUploadProxy? minioUploadProxy = null)
{
    private static readonly TimeSpan SessionLifetime = TimeSpan.FromHours(1);
    private static readonly TimeSpan PartUrlLifetime = TimeSpan.FromMinutes(10);

    public async Task<MultipartUploadSessionDto> BeginAsync(BeginMultipartUploadCommand command, CancellationToken ct)
    {
        ValidateKey(command.IdempotencyKey);
        if (command.ArchiveKind is not null && command.ArchiveKind is not ("file" or "folder" or "batch")) throw new ArgumentException("Invalid archive kind.");
        // Phân luồng file lớn: gọi ValidateRoute trước mọi thao tác quota hay cloud
        LargeUploadPolicy.ValidateRoute(command.SizeBytes, command.ArchiveKind);
        var uploadOpts = largeUploadOptions?.Value?.Upload;
        var maxBytes = uploadOpts?.MaxStorageBytes
            ?? (long.TryParse(configuration["Upload:MaxStorageBytes"], out var configuredMaximum) ? configuredMaximum : 50L * 1024 * 1024 * 1024);
        var stagingLimit = uploadOpts?.MaxStagingBytesPerProvider
            ?? (long.TryParse(configuration["Upload:MaxStagingBytesPerProvider"], out var configuredStaging) ? configuredStaging : 200L * 1024 * 1024 * 1024);
        if (maxBytes <= 0 || command.SizeBytes <= 0 || command.SizeBytes > maxBytes
            || string.IsNullOrWhiteSpace(command.FileName) || command.FileName.Length > 255)
            throw new ArgumentException("Invalid upload size or name.");
        if (command.RetentionDays.HasValue &&
            !CleanArchCqrs.Application.Features.Files.Retention.FileRetentionPolicy.IsValidRetentionDays(command.RetentionDays.Value, configuration))
            throw new ArgumentException(CleanArchCqrs.Application.Features.Files.Retention.FileRetentionPolicy.InvalidRetentionDaysMessage);
        var requestHash = Hash(JsonSerializer.Serialize(new
        {
            command.FileName, command.ArchiveKind,
            command.SizeBytes,
            command.FolderId,
            command.ReplaceFileId,
            Drive = command.Drive.ToString(),
            command.DepartmentId,
            command.RetentionDays
        }));
        var (context, user, beginProof) = await authorization.RequireAsync(command.FolderId, command.ReplaceFileId, ct);

        // Guard handover lock for destination folder
        if (lockGuard != null) await lockGuard.EnsureNotLockedAsync(command.FolderId, ct);

        // Drive resolution (before sibling check so root uploads scope by DriveKind + DriveOwnerId)
        DriveRef driveRef;
        if (command.FolderId.HasValue)
        {
            var folder = await db.Folders.AsNoTracking()
                .FirstOrDefaultAsync(f => f.Id == command.FolderId.Value && !f.IsDeleted, ct)
                ?? throw new AuthorizationChangedException();
            driveRef = await driveAccess.EnsureCanManageAsync(folder.DriveKind, folder.DriveOwnerId, ct);
        }
        else
        {
            driveRef = await driveAccess.ResolveAsync(command.Drive, command.DepartmentId, ct);
        }

        if (command.ReplaceFileId is Guid replacingId)
        {
            var original = await db.FileEntries.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(f =>
                f.Id == replacingId && f.TenantId == context.TenantId && !f.IsDeleted && f.Lifecycle == FileLifecycle.Active, ct)
                ?? throw new AuthorizationChangedException();
            if (command.FolderId.HasValue && command.FolderId != original.FolderId)
                throw new ArgumentException("Replacement cannot move a file to another folder.");
            command = command with { FolderId = original.FolderId, Drive = original.DriveKind, DepartmentId = original.DepartmentId };
            (context, user, beginProof) = await authorization.RequireAsync(command.FolderId, replacingId, ct);
            driveRef = await driveAccess.EnsureCanManageAsync(original.DriveKind, original.DriveOwnerId, ct);

            // Auto-rename guard for replacement if another sibling has the same name
            var siblingNames = await db.FileEntries.IgnoreQueryFilters().AsNoTracking()
                .Where(f => f.TenantId == context.TenantId
                            && f.DriveKind == original.DriveKind
                            && f.DriveOwnerId == original.DriveOwnerId
                            && f.FolderId == original.FolderId
                            && f.Id != replacingId && !f.IsDeleted)
                .Select(f => f.Name)
                .ToListAsync(ct);
            var safeName = Drive.Services.FileNameRules.AutoRenameCandidate(command.FileName, siblingNames);
            if (safeName != command.FileName)
            {
                command = command with { FileName = safeName };
            }
        }
        else
        {
            // Auto-rename guard for new file upload
            var siblingNames = await db.FileEntries.IgnoreQueryFilters().AsNoTracking()
                .Where(f => f.TenantId == context.TenantId
                            && f.DriveKind == driveRef.Kind
                            && f.DriveOwnerId == driveRef.OwnerId
                            && f.FolderId == command.FolderId && !f.IsDeleted)
                .Select(f => f.Name)
                .ToListAsync(ct);
            var safeName = Drive.Services.FileNameRules.AutoRenameCandidate(command.FileName, siblingNames);
            if (safeName != command.FileName)
            {
                command = command with { FileName = safeName };
            }
        }

        // Pick quota allocation
        var fileId = command.ReplaceFileId ?? Guid.NewGuid();
        var version = 1L;
        var quotaUserId = user.Id;
        var quotaDepartmentId = user.DepartmentId;
        long previousSize = 0;
        Guid? previousProviderId = null;
        QuotaAllocation? allocation = null;
        StorageProvider? provider = null;
        ChunkPlan? chunkPlan = null;
        IReadOnlyList<Domain.Entities.FileChunk>? currentChunksForPick = null; // C5: populated before idempotency; used by PickForVersionAsync after.

        if (command.ReplaceFileId.HasValue)
        {
            var old = await db.FileEntries.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(f =>
                f.Id == fileId && f.TenantId == context.TenantId && !f.IsDeleted
                && f.Lifecycle == FileLifecycle.Active, ct) ?? throw new AuthorizationChangedException();
            version = checked(old.DocumentVersion + 1);
            quotaUserId = old.OwnerId;
            quotaDepartmentId = old.OwningDepartmentId ?? old.DepartmentId;
            previousSize = old.SizeBytes;
            previousProviderId = old.StorageProviderId;
            if (!await db.FileContentVersions.IgnoreQueryFilters().AsNoTracking().AnyAsync(v =>
                v.TenantId == context.TenantId && v.FileId == fileId
                && v.DocumentVersion == old.DocumentVersion
                && v.ProviderId == old.StorageProviderId && v.ObjectKey == old.StorageKey
                && v.SizeBytes == old.SizeBytes, ct))
                throw new InvalidOperationException("The current file version must be reconciled before replacement.");
            if (old.QuotaAllocationId == null)
                throw new BusinessRuleException(QuotaMessages.ReplaceNoAllocation);
            if (await quotaPlacement.IsUploadLockedAsync(driveRef, ct))
                throw new UploadQuotaExceededException(QuotaMessages.Locked);
            allocation = await db.QuotaAllocations.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(a => a.Id == old.QuotaAllocationId.Value, ct);
            if (minioBuffer == null)
            {
                provider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
                    .SingleOrDefaultAsync(p => p.Id == old.StorageProviderId && p.IsActive, ct)
                    ?? throw new InvalidOperationException("Nhà cung cấp lưu trữ được phân bổ không tồn tại hoặc đã bị vô hiệu hóa.");
            }
            else
            {
                // MinIO path: load current version's chunks for use by PickForVersionAsync (called after idempotency check — C5).
                var cv = await db.FileContentVersions.IgnoreQueryFilters().AsNoTracking()
                    .FirstOrDefaultAsync(v => v.FileId == fileId && v.TenantId == context.TenantId
                        && v.DocumentVersion == old.DocumentVersion, ct);
                currentChunksForPick = cv != null
                    ? (IReadOnlyList<Domain.Entities.FileChunk>)await db.FileChunks.AsNoTracking()
                        .Where(c => c.FileContentVersionId == cv.Id).ToListAsync(ct)
                    : Array.Empty<Domain.Entities.FileChunk>();
                // chunkPlan is deferred — called after idempotency/validation checks (C5).
            }
        }
        else
        {
            if (minioBuffer == null)
            {
                // Legacy path: pick quota now (PickAsync result needed to get allocation/provider).
                chunkPlan = await quotaPlacement.PickAsync(driveRef, command.SizeBytes, ct);
                // Legacy path: extract allocation and provider from first chunk.
                var firstChunkAllocId = chunkPlan.Entries[0].AllocationId;
                allocation = await db.QuotaAllocations.IgnoreQueryFilters().AsNoTracking()
                    .SingleAsync(a => a.Id == firstChunkAllocId, ct);
                provider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
                    .SingleOrDefaultAsync(p => p.Id == allocation.StorageProviderId && p.IsActive, ct)
                    ?? throw new InvalidOperationException("Nhà cung cấp lưu trữ được phân bổ không tồn tại hoặc đã bị vô hiệu hóa.");
            }
        }

        var isLargeFile = command.SizeBytes > LargeUploadPolicy.LargeFileThresholdBytes;

        // Idempotency check runs BEFORE the too-many-uploads count so that a retry of a lost Begin
        // response while at the session limit returns the original session instead of 409.
        var prior = await db.FileUploadSessions.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(s =>
            s.TenantId == context.TenantId && s.UserId == user.Id && s.IdempotencyKey == command.IdempotencyKey, ct);
        if (prior is not null)
        {
            if (prior.RequestHash != requestHash
                || prior.Status is FileUploadStatus.Failed or FileUploadStatus.Expired)
                throw new BusinessRuleException("Idempotency key conflicts with an existing upload.");
            if (prior.MinioObjectKey != null)
                return ToDto(prior, "S3Multipart", null);
            var priorProtocol = provider?.Type == StorageProviderType.S3 ? "S3Multipart" : "ResumableUri";
            var priorDirectUrl = provider?.Type == StorageProviderType.S3 ? null : prior.MultipartUploadId;
            return ToDto(prior, priorProtocol ?? "S3Multipart", priorDirectUrl);
        }

        // Kiểm tra số phiên upload file lớn đang hoạt động
        if (isLargeFile)
        {
            var maxLargeSessions = uploadOpts?.MaxActiveLargeSessionsPerUser ?? 3;
            var activeLargeSessions = await db.FileUploadSessions.IgnoreQueryFilters().AsNoTracking()
                .CountAsync(s => s.TenantId == context.TenantId && s.UserId == user.Id
                    && s.IsLargeFile && s.Status == FileUploadStatus.Pending, ct);
            if (activeLargeSessions >= maxLargeSessions)
                throw new TooManyActiveUploadsException(
                    "Bạn đang có quá nhiều tệp lớn upload dở. Hãy hoàn tất hoặc huỷ bớt.");
        }

        var logicalReservation = Math.Max(0, command.SizeBytes - previousSize);
        var now = DateTimeOffset.UtcNow;
        var idleTimeout  = uploadOpts?.SessionIdleTimeout  ?? TimeSpan.FromHours(24);
        var maxLifetime  = uploadOpts?.SessionMaxLifetime  ?? TimeSpan.FromDays(7);
        FileUploadSession session;
        int maxConcurrency;

        if (minioBuffer != null)
        {
            // ── MinIO buffer path (Đợt 2) ───────────────────────────────────────
            // Step 3: check MinIO capacity.
            var minioUsed = await minioBuffer.GetUsedBytesAsync(ct);
            if (minioBuffer.ExceedsCapacity(minioUsed, command.SizeBytes))
                throw new UploadQuotaExceededException("Kho lưu trữ tạm thời hết chỗ, quản trị viên đã được báo.");
            if (command.ArchiveKind == "file" && !Application.Features.Files.Commands.UploadFile.UploadFileCommandValidator.IsAllowedExtension(command.FileName))
                throw new Common.Exceptions.BlockedExtensionException();
            // C5: pick quota AFTER idempotency/capacity/extension/large-upload checks to avoid leaking on retries.
            if (command.ReplaceFileId.HasValue && currentChunksForPick != null)
                chunkPlan = await quotaPlacement.PickForVersionAsync(driveRef, command.SizeBytes, currentChunksForPick, ct,
                    legacyAllocationId: allocation?.Id, legacyFileSizeBytes: previousSize);
            else if (!command.ReplaceFileId.HasValue)
                chunkPlan = await quotaPlacement.PickAsync(driveRef, command.SizeBytes, ct);
            var sessionId = Guid.NewGuid(); // C6: unique key per session so replace uploads don't collide with live version.
            var minioKey = $"{context.TenantId:N}/uploads/{fileId:N}/{sessionId:N}";
            var minioUploadId = await minioBuffer.BeginMultipartAsync(minioKey, "application/zip", ct);
            var (partSize, totalParts) = LargeUploadPolicy.ComputePartSize(StorageProviderType.S3, command.SizeBytes);
            var s3Concurrency = uploadOpts?.S3PartConcurrency ?? 8;
            maxConcurrency = isLargeFile ? s3Concurrency : 1;
            session = new FileUploadSession
            {
                TenantId = context.TenantId,
                UserId = user.Id,
                QuotaUserId = quotaUserId,
                DepartmentId = quotaDepartmentId,
                FileId = fileId,
                DocumentVersion = version,
                PreviousDocumentVersion = command.ReplaceFileId.HasValue ? version - 1 : null,
                ProviderId = allocation?.StorageProviderId, // null = MinIO session (C1: ProviderId is now nullable)
                ObjectKey = minioKey,
                MultipartUploadId = minioUploadId,
                MinioObjectKey = minioKey,
                MinioUploadId = minioUploadId,
                FileName = command.FileName,
                ContentType = command.ArchiveKind is null ? "application/octet-stream" : "application/x-clouddms-zip-" + command.ArchiveKind,
                FolderId = command.FolderId,
                ReservedBytes = command.SizeBytes,
                IdempotencyKey = command.IdempotencyKey,
                PreviousSizeBytes = previousSize,
                PreviousProviderId = previousProviderId,
                QuotaReservedBytes = logicalReservation,
                ProviderReservedBytes = 0,
                RequestHash = requestHash,
                ExpiresAt = isLargeFile ? now.Add(idleTimeout) : now.Add(SessionLifetime),
                QuotaAllocationId = allocation?.Id ?? (chunkPlan?.Entries.Count > 0 ? chunkPlan.Entries[0].AllocationId : null),
                IsLargeFile = isLargeFile,
                PartSizeBytes = partSize,
                TotalParts = totalParts ?? 0,
                LastActivityAt = now,
                AbsoluteExpiresAt = isLargeFile ? now.Add(maxLifetime) : now.Add(SessionLifetime),
                ChecksumAlgorithm = null,
                RetentionDays = command.RetentionDays,
            };
            var commitAttemptedMinio = false;
            try
            {
                await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    if (await db.FileUploadSessions.IgnoreQueryFilters().AsNoTracking()
                        .AnyAsync(s => s.Id == session.Id, ct)) return;
                    commitAttemptedMinio = false;
                    await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                    await UploadLifecycleFence.AcquireForUploadAsync(db, user.Id, session.QuotaUserId, ct);
                    await authorization.AssertCurrentAsync(context, user, beginProof, ct);
                    if (command.ReplaceFileId.HasValue)
                    {
                        if (chunkPlan == null)
                        {
                            // Legacy MinIO replace: reserve delta quota manually (no chunk plan from PickForVersionAsync).
                            try
                            {
                                if (allocation != null)
                                    await quota.ReserveAllocationAsync(allocation.Id, logicalReservation, ct);
                            }
                            catch (UploadQuotaExceededException ex) when (ex.Message == QuotaMessages.Locked || ex.Message == QuotaMessages.NoPart)
                            {
                                throw new UploadQuotaExceededException(QuotaMessages.ReplaceNoRoom);
                            }
                        }
                        // Validate file still matches what we read
                        FileEntry[] locked;
                        if (db.Database.IsRelational())
                            locked = await db.FileEntries.FromSqlInterpolated(
                                $"SELECT * FROM `FileEntries` WHERE `Id` = {fileId} AND `TenantId` = {context.TenantId} FOR UPDATE")
                                .IgnoreQueryFilters().AsNoTracking().ToArrayAsync(ct);
                        else
                            locked = await db.FileEntries.IgnoreQueryFilters().AsNoTracking()
                                .Where(f => f.Id == fileId && f.TenantId == context.TenantId).ToArrayAsync(ct);
                        if (locked.Length != 1 || locked[0].DocumentVersion != version - 1
                            || locked[0].SizeBytes != previousSize || locked[0].OwnerId != quotaUserId
                            || locked[0].IsDeleted || locked[0].Lifecycle != FileLifecycle.Active)
                            throw new AuthorizationChangedException();
                    }
                    if (chunkPlan != null)
                    {
                        db.FileUploadSessionChunks.AddRange(chunkPlan.Entries.Select(e => new Domain.Entities.FileUploadSessionChunk
                        {
                            SessionId = session.Id,
                            SequenceNumber = e.SequenceNumber,
                            AllocationId = e.AllocationId,
                            StorageProviderId = e.StorageProviderId,
                            PlannedOffset = e.Offset,
                            PlannedSizeBytes = e.SizeBytes
                        }));
                    }
                    db.FileUploadSessions.Add(session);
                    await db.SaveChangesAsync(ct);
                    commitAttemptedMinio = true;
                    await tx.CommitAsync(ct);
                });
            }
            catch
            {
                if (!commitAttemptedMinio)
                {
                    try { await minioBuffer.DeleteAsync(minioKey, CancellationToken.None); }
                    catch { /* orphan cleaned by MinIO lifecycle policy */ }
                }
                throw;
            }
            return ToDto(session, "S3Multipart", null, maxConcurrency: maxConcurrency);
        }

        // ── Legacy provider path ──────────────────────────────────────────────
        // provider is guaranteed non-null in this branch (set above when minioBuffer == null)
        var providerReservation = previousProviderId == provider!.Id
            ? logicalReservation : command.SizeBytes;

        // Kiểm tra giới hạn kích thước file theo nhà cung cấp
        var providerMax = LargeUploadPolicy.MaxBytesFor(provider.Type);
        if (command.SizeBytes > providerMax)
            throw new ArgumentException($"Kích thước tệp vượt quá giới hạn của nhà cung cấp lưu trữ ({providerMax:N0} bytes).");

        if (provider.Type == StorageProviderType.Local)
            throw new NotSupportedException("Local storage does not support direct cloud uploads. Kho lưu trữ của tổ chức hiện là Local Storage, không hỗ trợ tải trực tiếp lên Cloud. Vui lòng sử dụng tính năng 'Tải lên (Server)'.");

        // For OneDrive large-file sessions embed the real filename in the key so the item on OneDrive
        // carries the proper name, which flows through to direct-download URLs.
        var key = isLargeFile && provider.Type == StorageProviderType.OneDrive
            ? $"objects/{context.TenantId:N}/{fileId:N}/{version}/{Guid.NewGuid():N}/{LargeUpload.OneDriveNameSanitizer.Sanitize(command.FileName, 255)}"
            : $"objects/{context.TenantId:N}/{fileId:N}/{version}/{Guid.NewGuid():N}";
        using var storage = storageFactory.CreateService(provider) as IMultipartObjectStorage
            ?? throw new NotSupportedException("Provider does not support multipart upload.");
        if (command.ArchiveKind is not null && storage is not IRangeObjectStorage)
            throw new NotSupportedException("The selected provider does not support compressed storage byte ranges.");
        // Resolve physical folder on provider
        var storageNode = command.FolderId.HasValue
            ? StorageNode.ForFolder(command.FolderId.Value)
            : StorageNode.DriveRoot(driveRef.Kind, driveRef.OwnerId);
        var parentFolderId = await externalFolderService.EnsureFolderAsync(
            provider, (IStorageService)storage, storageNode, ct);
        if (command.ArchiveKind == "file" && !Application.Features.Files.Commands.UploadFile.UploadFileCommandValidator.IsAllowedExtension(command.FileName))
            throw new Common.Exceptions.BlockedExtensionException();
        string uploadId;
        try
        {
            uploadId = await storage.BeginAsync(key, command.ArchiveKind is null ? "application/octet-stream" : "application/zip", parentFolderId, command.SizeBytes, ct);
        }
        catch (Exception ex) when (IsProviderLimitException(ex, out var limitRetryAfter))
        {
            await RecordProviderLimitAuditAsync(context.TenantId, provider.Type.ToString(), ct);
            throw new ProviderUploadLimitedException(limitRetryAfter);
        }
        var (partSizeLegacy, totalPartsLegacy) = LargeUploadPolicy.ComputePartSize(provider.Type, command.SizeBytes);
        var s3ConcurrencyLegacy = uploadOpts?.S3PartConcurrency ?? 8;
        maxConcurrency = isLargeFile
            ? (provider.Type == StorageProviderType.S3 ? s3ConcurrencyLegacy : 1)
            : 1;

        session = new FileUploadSession
        {
            TenantId = context.TenantId,
            UserId = user.Id,
            QuotaUserId = quotaUserId,
            DepartmentId = quotaDepartmentId,
            FileId = fileId,
            DocumentVersion = version,
            PreviousDocumentVersion = command.ReplaceFileId.HasValue ? version - 1 : null,
            ProviderId = provider.Id,
            ObjectKey = key,
            MultipartUploadId = uploadId,
            FileName = command.FileName,
            ContentType = command.ArchiveKind is null ? "application/octet-stream" : "application/x-clouddms-zip-" + command.ArchiveKind,
            FolderId = command.FolderId,
            ReservedBytes = command.SizeBytes,
            IdempotencyKey = command.IdempotencyKey,
            PreviousSizeBytes = previousSize,
            PreviousProviderId = previousProviderId,
            QuotaReservedBytes = logicalReservation,
            ProviderReservedBytes = providerReservation,
            RequestHash = requestHash,
            ExpiresAt = isLargeFile ? now.Add(idleTimeout) : now.Add(SessionLifetime),
            QuotaAllocationId = allocation?.Id,
            // Large file fields
            IsLargeFile = isLargeFile,
            PartSizeBytes = partSizeLegacy,
            TotalParts = totalPartsLegacy ?? 0,
            LastActivityAt = now,
            AbsoluteExpiresAt = isLargeFile ? now.Add(maxLifetime) : now.Add(SessionLifetime),
            ChecksumAlgorithm = null, // SHA-256 checksum omitted: GetPreSignedUrlRequest cannot sign x-amz-checksum-sha256
            RetentionDays = command.RetentionDays,
        };
        var commitAttempted = false;
        try
        {
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                // A lost commit acknowledgement must not reserve quota a second time.
                // This server-generated session identity is stable across strategy retries.
                if (await db.FileUploadSessions.IgnoreQueryFilters().AsNoTracking()
                    .AnyAsync(s => s.Id == session.Id, ct)) return;
                commitAttempted = false;
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                await UploadLifecycleFence.AcquireForUploadAsync(db, user.Id, session.QuotaUserId, ct);
                await authorization.AssertCurrentAsync(context, user, beginProof, ct);
                try
                {
                    // For non-replace new uploads: quota was reserved by PickAsync (when uploadQuota injected into QuotaPlacementService).
                    // For replace: reserve delta manually.
                    if (command.ReplaceFileId.HasValue && allocation != null)
                        await quota.ReserveAllocationAsync(allocation.Id, logicalReservation, ct, providerReservation);
                    else if (!command.ReplaceFileId.HasValue && allocation != null && chunkPlan == null)
                        await quota.ReserveAllocationAsync(allocation.Id, logicalReservation, ct, providerReservation);
                }
                catch (UploadQuotaExceededException ex) when (command.ReplaceFileId.HasValue
                    && (ex.Message == QuotaMessages.Locked || ex.Message == QuotaMessages.NoPart))
                {
                    throw new UploadQuotaExceededException(QuotaMessages.ReplaceNoRoom);
                }
                await quota.ReserveStagingAsync(provider.Id, command.SizeBytes, stagingLimit, ct);
                if (command.ReplaceFileId.HasValue)
                {
                    FileEntry[] locked;
                    if (db.Database.IsRelational())
                    {
                        locked = await db.FileEntries.FromSqlInterpolated(
                            $"SELECT * FROM `FileEntries` WHERE `Id` = {fileId} AND `TenantId` = {context.TenantId} FOR UPDATE")
                            .IgnoreQueryFilters().AsNoTracking().ToArrayAsync(ct);
                    }
                    else
                    {
                        locked = await db.FileEntries.IgnoreQueryFilters().AsNoTracking()
                            .Where(f => f.Id == fileId && f.TenantId == context.TenantId).ToArrayAsync(ct);
                    }
                    if (locked.Length != 1 || locked[0].DocumentVersion != version - 1
                        || locked[0].SizeBytes != previousSize
                        || locked[0].StorageProviderId != previousProviderId
                        || locked[0].OwnerId != quotaUserId || locked[0].IsDeleted
                        || locked[0].Lifecycle != FileLifecycle.Active)
                        throw new AuthorizationChangedException();
                }
                db.FileUploadSessions.Add(session);
                await db.SaveChangesAsync(ct);
                commitAttempted = true;
                await tx.CommitAsync(ct);
            });
        }
        catch
        {
            // An uncertain commit needs reconciliation; aborting could destroy a committed session.
            if (!commitAttempted)
            {
                try { await storage.AbortAsync(key, uploadId, CancellationToken.None); }
                catch { /* An expired orphan is cleaned by the storage lifecycle policy. */ }
            }
            throw;
        }
        var protocol = provider!.Type == StorageProviderType.S3 ? "S3Multipart" : "ResumableUri";
        var directUrl = provider.Type == StorageProviderType.S3 ? null : uploadId;
        return ToDto(session, protocol, directUrl, maxConcurrency: maxConcurrency);
    }

    public async Task<MultipartPartUrlDto> PresignAsync(PresignMultipartPartCommand command, CancellationToken ct)
    {
        var session = await RequireSessionAsync(command.SessionId, ct);
        await authorization.RequireAsync(session.FolderId,
            session.PreviousDocumentVersion.HasValue ? session.FileId : null, ct);

        // MinIO session: skip provider lookup entirely
        if (minioBuffer != null && session.MinioObjectKey != null && session.MinioUploadId != null)
        {
            if (command.PartNumber is < 1 or > 10000) throw new ArgumentOutOfRangeException(nameof(command.PartNumber));
            var now2 = DateTimeOffset.UtcNow;
            var expiresAt2 = now2.Add(PartUrlLifetime);
            var url = await minioBuffer.PresignPartAsync(session.MinioObjectKey, session.MinioUploadId,
                command.PartNumber, PartUrlLifetime, ct);
            return new(url, expiresAt2);
        }

        var sessionProvider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(p => p.Id == session.ProviderId && p.IsActive, ct);

        // Presign counts as activity — update LastActivityAt and recompute ExpiresAt first
        var now = DateTimeOffset.UtcNow;
        DateTimeOffset effectiveExpiry;
        if (session.IsLargeFile)
        {
            var opts = largeUploadOptions?.Value ?? new LargeUploadOptions();
            var updated = CloneWithActivity(session, now);
            effectiveExpiry = UploadSessionLifecycle.ComputeExpiresAt(updated, opts);
            if (effectiveExpiry <= now)
                throw new UploadSessionExpiredException("Phiên upload đã hết hạn.");
            if (db.Database.IsRelational())
                await db.FileUploadSessions.IgnoreQueryFilters()
                    .Where(s => s.Id == session.Id && s.Status == FileUploadStatus.Pending)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(x => x.LastActivityAt, now)
                        .SetProperty(x => x.ExpiresAt, effectiveExpiry), ct);
            else
            {
                var entity = await db.FileUploadSessions.IgnoreQueryFilters()
                    .FirstOrDefaultAsync(s => s.Id == session.Id && s.Status == FileUploadStatus.Pending, ct);
                if (entity != null)
                {
                    entity.LastActivityAt = now;
                    entity.ExpiresAt = effectiveExpiry;
                    await db.SaveChangesAsync(ct);
                }
            }
        }
        else
        {
            effectiveExpiry = session.ExpiresAt;
            if (session.Status != FileUploadStatus.Pending || effectiveExpiry <= now)
                throw new InvalidOperationException("Upload session is not open.");
        }

        if (sessionProvider.Type != StorageProviderType.S3)
        {
            return new(new Uri(session.MultipartUploadId), effectiveExpiry);
        }

        if (command.PartNumber is < 1 or > 10000) throw new ArgumentOutOfRangeException(nameof(command.PartNumber));
        using var storage = await StorageAsync(session, ct);
        var expiresAt = now.Add(PartUrlLifetime);
        if (expiresAt > effectiveExpiry) expiresAt = effectiveExpiry;
        return new(await storage.PresignPartAsync(session.ObjectKey, session.MultipartUploadId,
            command.PartNumber, expiresAt - now, command.ChecksumSha256, ct), expiresAt);
    }

    /// <summary>
    /// Nhận một phần dữ liệu từ client rồi đẩy tiếp lên provider. Dùng cho provider mà
    /// trình duyệt không PUT thẳng được — hiện là Google Drive, vì phiên resumable do
    /// backend tạo nên Google chặn CORS với origin của trang web.
    ///
    /// Dùng lại đúng bộ kiểm tra của <see cref="PresignAsync"/>: phiên còn mở, quyền ghi
    /// vào thư mục đích, provider còn bật, và gia hạn phiên theo hoạt động.
    /// </summary>
    public async Task<ProxyUploadPartDto> ProxyUploadPartAsync(ProxyUploadPartCommand command, CancellationToken ct)
    {
        var session = await RequireSessionAsync(command.SessionId, ct);
        await authorization.RequireAsync(session.FolderId,
            session.PreviousDocumentVersion.HasValue ? session.FileId : null, ct);
        // Phien MinIO co ProviderId = null (chunk co the nam tren nhieu provider), nen tra cuu
        // provider o day se nem InvalidOperationException va lam MOI part that bai (500).
        // Chi kiem tra provider o duong legacy, giong PresignPartAsync.
        var isMinioSession = minioBuffer != null && session.MinioObjectKey != null && session.MinioUploadId != null;
        if (!isMinioSession)
            _ = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(p => p.Id == session.ProviderId && p.IsActive, ct);

        if (session.Status != FileUploadStatus.Pending)
            throw new InvalidOperationException("Upload session is not open.");

        var now = DateTimeOffset.UtcNow;
        DateTimeOffset effectiveExpiry;
        if (session.IsLargeFile)
        {
            var opts = largeUploadOptions?.Value ?? new LargeUploadOptions();
            effectiveExpiry = UploadSessionLifecycle.ComputeExpiresAt(CloneWithActivity(session, now), opts);
            if (effectiveExpiry <= now) throw new UploadSessionExpiredException("Phiên upload đã hết hạn.");
        }
        else
        {
            effectiveExpiry = session.ExpiresAt;
            if (effectiveExpiry <= now) throw new InvalidOperationException("Upload session is not open.");
        }

        var total = session.ReservedBytes;
        if (command.Offset < 0 || command.ContentLength <= 0 || command.Offset + command.ContentLength > total)
            throw new ArgumentOutOfRangeException(nameof(command.Offset), "PART_RANGE_INVALID");

        long confirmed;
        string? partETag = null;
        if (isMinioSession)
        {
            var presignUrl = await minioBuffer!.PresignPartAsync(session.MinioObjectKey!, session.MinioUploadId!,
                command.PartNumber, PartUrlLifetime, ct);
            if (minioUploadProxy == null)
                throw new InvalidOperationException("IMinioUploadProxy must be registered to proxy MinIO uploads.");
            partETag = await minioUploadProxy.PutPartAsync(presignUrl, command.Content, command.ContentLength, ct);
            confirmed = command.Offset + command.ContentLength;
        }
        else
        {
        using var storage = await StorageAsync(session, ct);
        confirmed = await storage.UploadPartAsync(session.ObjectKey, session.MultipartUploadId,
            command.Content, command.Offset, command.ContentLength, total, ct);
        }

        // Ghi lại tiến độ THẬT do provider xác nhận. Đường presign cũ chỉ biết con số client
        // tự khai, nên khi client đẩy hỏng mà vẫn đếm thì server hiển thị sai tiến độ.
        if (db.Database.IsRelational())
            await db.FileUploadSessions.IgnoreQueryFilters()
                .Where(s => s.Id == session.Id && s.Status == FileUploadStatus.Pending)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.LastActivityAt, now)
                    .SetProperty(x => x.ExpiresAt, effectiveExpiry)
                    .SetProperty(x => x.ReportedUploadedBytes, confirmed), ct);

        return new(confirmed, confirmed >= total, partETag);
    }

    public async Task<HeartbeatUploadSessionDto> HeartbeatAsync(Guid sessionId, long reportedUploadedBytes,
        CancellationToken ct)
    {
        var session = await RequireSessionAsync(sessionId, ct);
        if (session.Status != FileUploadStatus.Pending)
            throw new InvalidOperationException("Upload session is not open.");
        var opts = largeUploadOptions?.Value ?? new LargeUploadOptions();
        var now = DateTimeOffset.UtcNow;
        // Check expiry against the CURRENT session state before extending LastActivityAt.
        // Using CloneWithActivity(session, now) would always return now+idleTimeout, masking real expiry.
        var currentExpiry = UploadSessionLifecycle.ComputeExpiresAt(session, opts);
        if (currentExpiry <= now)
            throw new UploadSessionExpiredException("Phiên upload đã hết hạn.");
        var updated = CloneWithActivity(session, now, reportedUploadedBytes);
        var newExpiry = UploadSessionLifecycle.ComputeExpiresAt(updated, opts);
        if (db.Database.IsRelational())
            await db.FileUploadSessions.IgnoreQueryFilters()
                .Where(s => s.Id == sessionId && s.Status == FileUploadStatus.Pending)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.LastActivityAt, now)
                    .SetProperty(x => x.ReportedUploadedBytes, reportedUploadedBytes)
                    .SetProperty(x => x.ExpiresAt, newExpiry), ct);
        else
        {
            var entity = await db.FileUploadSessions.IgnoreQueryFilters()
                .FirstOrDefaultAsync(s => s.Id == sessionId && s.Status == FileUploadStatus.Pending, ct);
            if (entity != null)
            {
                entity.LastActivityAt = now;
                entity.ReportedUploadedBytes = reportedUploadedBytes;
                entity.ExpiresAt = newExpiry;
                await db.SaveChangesAsync(ct);
            }
        }
        return new HeartbeatUploadSessionDto(newExpiry);
    }

    private static FileUploadSession CloneWithActivity(FileUploadSession s, DateTimeOffset activityAt,
        long? reportedBytes = null)
    {
        // Return a lightweight proxy for computation — we do not track this object.
        return new FileUploadSession
        {
            LastActivityAt = activityAt,
            AbsoluteExpiresAt = s.AbsoluteExpiresAt,
            ProviderSessionExpiresAt = s.ProviderSessionExpiresAt,
            ReportedUploadedBytes = reportedBytes ?? s.ReportedUploadedBytes
        };
    }

    public async Task<MultipartCompletionDto> CompleteAsync(CompleteMultipartUploadCommand command, CancellationToken ct)
    {
        var session = await RequireSessionAsync(command.SessionId, ct);
        // MinIO sessions identified by MinioObjectKey != null; ProviderId is unreliable for them
        if (session.MinioObjectKey != null)
            return await CompleteMinioAsync(session, command, ct);
        if (!session.ContentType.StartsWith("application/x-clouddms-zip-", StringComparison.Ordinal))
            throw new UploadRouteMismatchException("This raw session predates ZIP-only storage. Cancel it and start a ZIP upload.");

        string manifestHash;
        MultipartPart[]? orderedParts = null;
        if (!string.IsNullOrWhiteSpace(command.ExternalCloudFileId))
        {
            manifestHash = Hash($"cloud-file:{command.ExternalCloudFileId.Trim()}");
        }
        else if (command.Parts != null && command.Parts.Count > 0)
        {
            if (command.Parts.Count is < 1 or > 10000
                || command.Parts.Select(p => p.Number).Distinct().Count() != command.Parts.Count
                || command.Parts.OrderBy(p => p.Number).Select((p, i) => p.Number == i + 1).Any(ok => !ok)
                || command.Parts.Any(p => string.IsNullOrWhiteSpace(p.ETag) || p.ETag.Length > 128))
                throw new ArgumentException("Invalid multipart part list.");
            orderedParts = command.Parts.OrderBy(p => p.Number).ToArray();
            manifestHash = Hash(JsonSerializer.Serialize(orderedParts));
        }
        else if (session.IsLargeFile || (!string.IsNullOrWhiteSpace(session.ContentType) && session.ContentType.StartsWith("application/x-clouddms-zip-")))
        {
            // For large-file or ZIP archive sessions, both parts and cloudFileId are optional.
            // The server resolves the completed object via provider-side inspection.
            orderedParts = Array.Empty<MultipartPart>();
            manifestHash = Hash($"multipart:{session.Id:N}:provider-resolved");
        }
        else
        {
            throw new ArgumentException("Either parts list (for S3) or external cloud file ID (for Google/OneDrive) must be provided.");
        }

        if (session.Status == FileUploadStatus.Completed)
        {
            if (session.CompletionManifestHash != manifestHash)
                throw new InvalidOperationException("Completion manifest conflicts with the committed upload.");
            var old = await db.AuthorizationOperations.AsNoTracking().SingleAsync(o =>
                o.ScopeKey == "global" && o.IdempotencyKey == OperationKey(session), ct);
            return new(session.FileId, session.DocumentVersion,
                new MutationReceipt(old.Id, old.Version, old.Status));
        }
        var completeNow = DateTimeOffset.UtcNow;
        var completeOpts = largeUploadOptions?.Value ?? new LargeUploadOptions();
        var effectiveCompleteExpiry = session.IsLargeFile
            ? UploadSessionLifecycle.ComputeExpiresAt(session, completeOpts)
            : session.ExpiresAt;
        if (session.Status is FileUploadStatus.Failed or FileUploadStatus.Expired
            || session.Status == FileUploadStatus.Pending && effectiveCompleteExpiry <= completeNow)
            throw new InvalidOperationException("Upload session has expired or was aborted.");
        var (context, user, stamps) = await authorization.RequireAsync(session.FolderId,
            session.PreviousDocumentVersion.HasValue ? session.FileId : null, ct);
        var claimTime = DateTimeOffset.UtcNow;
        var completionOwner = Guid.NewGuid();
        var query = db.FileUploadSessions.IgnoreQueryFilters()
            .Where(s => s.Id == session.Id
                && s.Status == FileUploadStatus.Pending && s.ExpiresAt > claimTime
                && s.CompletionManifestHash == null);
        int bound;
        if (db.Database.IsRelational())
        {
            bound = await query.ExecuteUpdateAsync(s => s
                .SetProperty(x => x.Status, FileUploadStatus.Completing)
                .SetProperty(x => x.CompletionManifestHash, manifestHash)
                .SetProperty(x => x.CompletionOwnerId, completionOwner)
                .SetProperty(x => x.CompletionLeaseExpiresAt, claimTime.AddMinutes(30)), ct);
        }
        else
        {
            var entity = await db.FileUploadSessions.IgnoreQueryFilters()
                .FirstOrDefaultAsync(s => s.Id == session.Id
                    && s.Status == FileUploadStatus.Pending && s.ExpiresAt > claimTime
                    && s.CompletionManifestHash == null, ct);
            if (entity != null)
            {
                entity.Status = FileUploadStatus.Completing;
                entity.CompletionManifestHash = manifestHash;
                entity.CompletionOwnerId = completionOwner;
                entity.CompletionLeaseExpiresAt = claimTime.AddMinutes(30);
                await db.SaveChangesAsync(ct);
            }
            bound = entity != null ? 1 : 0;
        }
        if (bound != 1)
            throw new InvalidOperationException("Completion is already in progress or the upload session is closed.");

        using var storage = await StorageAsync(session, ct);
        // Server resolves the completed object — client hint is validated, not trusted.
        var clientHint = command.ExternalCloudFileId?.Trim();
        ResolvedObject resolved;
        try
        {
            resolved = await CompletedObjectVerifier.ResolveAsync(session, storage, clientHint, db, ct);
        }
        catch (Common.Exceptions.BlockedFileSignatureException)
        {
            // Signature rejected: clean up the Completing session exactly like AbortAsync cleans Pending.
            await CleanupCompletingSessionAsync(session, storage, completionOwner, manifestHash, ct);
            throw;
        }

        var expectedContentType = session.ContentType.StartsWith("application/x-clouddms-zip-")
            ? "application/zip" : session.ContentType;
        if (resolved.SizeBytes <= 0 || resolved.SizeBytes != session.ReservedBytes
            || (!string.IsNullOrWhiteSpace(expectedContentType) && expectedContentType != "application/octet-stream"
                && !string.Equals(resolved.ContentType, expectedContentType, StringComparison.OrdinalIgnoreCase)))
        {
            await CleanupCompletingSessionAsync(session, storage, completionOwner, manifestHash, CancellationToken.None, resolved.ObjectKey);
            throw new InvalidOperationException("Completed object does not match the reserved upload.");
        }

        if (!session.ContentType.StartsWith("application/x-clouddms-zip-", StringComparison.Ordinal))
            throw new InvalidDataException("Raw upload sessions must be cancelled and restarted as ZIP.");
        if (storage is not IRangeObjectStorage zipStorage || zipManifestReader is null)
            throw new InvalidOperationException("ZIP validation requires range storage and manifest reader.");
        var archiveKind = session.ContentType["application/x-clouddms-zip-".Length..];
        IReadOnlyList<ArchiveManifestItem> members;
        try
        {
            members = await zipManifestReader.ReadAsync(zipStorage, resolved.ObjectKey, resolved.SizeBytes,
                archiveKind, session.FileName, largeUploadOptions?.Value.Upload.MaxStorageBytes ?? 268435456000L, ct);
        }
        catch (Exception ex) when (ex is InvalidDataException or ArgumentException or OverflowException or EndOfStreamException)
        {
            await CleanupCompletingSessionAsync(session, storage, completionOwner, manifestHash, CancellationToken.None, resolved.ObjectKey);
            throw new ArgumentException("ZIP validation failed. Restart with a valid ZIP package.");
        }

        var resolvedManifestHash = Hash($"multipart:{session.Id:N}:{resolved.ObjectKey}:{resolved.SizeBytes}");
        var request = new MutationRequest("global", OperationKey(session),
            Hash($"multipart:{session.Id:N}:{session.FileId:N}:{session.DocumentVersion}:{resolved.SizeBytes}:{resolvedManifestHash}"));
        MutationReceipt receipt;
        try
        {
        receipt = await coordinator.ExecuteAsync(request, session.UserId, async token =>
        {
            await UploadLifecycleFence.AcquireForUploadAsync(db, user.Id, session.QuotaUserId, token);
            await authorization.AssertCurrentAsync(context, user, stamps, token);
            int claimed;
            if (db.Database.IsRelational())
            {
                claimed = await db.FileUploadSessions.IgnoreQueryFilters()
                    .Where(s => s.Id == session.Id && s.TenantId == session.TenantId
                        && s.Status == FileUploadStatus.Completing && s.CompletionManifestHash == manifestHash
                        && s.CompletionOwnerId == completionOwner
                        && s.CompletionLeaseExpiresAt > DateTimeOffset.UtcNow
                        && s.ReservedBytes >= resolved.SizeBytes)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, FileUploadStatus.Completed), token);
            }
            else
            {
                var claimEntity = await db.FileUploadSessions.IgnoreQueryFilters()
                    .FirstOrDefaultAsync(s => s.Id == session.Id && s.TenantId == session.TenantId
                        && s.Status == FileUploadStatus.Completing && s.CompletionManifestHash == manifestHash
                        && s.CompletionOwnerId == completionOwner
                        && s.CompletionLeaseExpiresAt > DateTimeOffset.UtcNow
                        && s.ReservedBytes >= resolved.SizeBytes, token);
                if (claimEntity != null) claimEntity.Status = FileUploadStatus.Completed;
                claimed = claimEntity != null ? 1 : 0;
            }
            if (claimed != 1)
                throw new InvalidOperationException("Upload session is no longer open.");
            var current = await db.FileUploadSessions.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(s => s.Id == session.Id, token);
            var stagingLimit = largeUploadOptions?.Value?.Upload?.MaxStagingBytesPerProvider
                ?? (long.TryParse(configuration["Upload:MaxStagingBytesPerProvider"], out var configuredStaging) ? configuredStaging : 200L * 1024 * 1024 * 1024);
            FileEntry file;
            if (current.PreviousDocumentVersion.HasValue)
            {
                file = await db.FileEntries.IgnoreQueryFilters().SingleAsync(f =>
                    f.TenantId == current.TenantId && f.Id == current.FileId, token);
                if (file.DocumentVersion != current.PreviousDocumentVersion || file.IsDeleted
                    || file.Lifecycle != FileLifecycle.Active || file.OwnerId != current.QuotaUserId
                    || file.SizeBytes != current.PreviousSizeBytes
                    || file.StorageProviderId != current.PreviousProviderId)
                    throw new AuthorizationChangedException();
                var oldVersion = await db.FileContentVersions.IgnoreQueryFilters().SingleAsync(v =>
                    v.TenantId == current.TenantId && v.FileId == current.FileId
                    && v.DocumentVersion == current.PreviousDocumentVersion, token);
                if (oldVersion.ProviderId != current.PreviousProviderId
                    || oldVersion.SizeBytes != current.PreviousSizeBytes
                    || oldVersion.ObjectKey != file.StorageKey
                    || oldVersion.RetainedStagingBytes != 0 || oldVersion.PhysicalStorageDeletedAt != null)
                    throw new InvalidOperationException("Previous physical version accounting has changed.");
                if (current.PreviousProviderId == current.ProviderId)
                    await quota.AdjustStagingAsync(current.ProviderId.GetValueOrDefault(),
                        checked(current.PreviousSizeBytes - current.ReservedBytes), stagingLimit, token);
                else
                {
                    await quota.ReserveStagingAsync(oldVersion.ProviderId.GetValueOrDefault(), oldVersion.SizeBytes, stagingLimit, token);
                    await quota.ReleaseStagingAsync(current.ProviderId.GetValueOrDefault(), current.ReservedBytes, token);
                }
                oldVersion.RetainedStagingBytes = oldVersion.SizeBytes;
                file.DocumentVersion = current.DocumentVersion;
                file.AuthorizationVersion = checked(file.AuthorizationVersion + 1);
                file.ActiveSearchGenerationId = null;
                file.StorageProviderId = current.ProviderId;
                if (current.RetentionDays.HasValue && current.RetentionDays.Value > 0)
                {
                    file.ExpiresAt = CleanArchCqrs.Application.Features.Files.Retention.FileRetentionPolicy.ComputeExpiresAt(current.RetentionDays.Value);
                    file.ExpiryReminderStage = null;
                    file.ExpiryWarningSentAt = null;
                }
            }
            else
            {
                await quota.ReleaseStagingAsync(current.ProviderId.GetValueOrDefault(), current.ReservedBytes, token);
                // Load allocation to get DriveKind/DriveOwnerId
                DriveKind driveKind = DriveKind.Personal;
                Guid driveOwnerId = current.QuotaUserId;
                if (current.QuotaAllocationId.HasValue)
                {
                    var alloc = await db.QuotaAllocations.AsNoTracking()
                        .FirstOrDefaultAsync(a => a.Id == current.QuotaAllocationId.Value, token);
                    if (alloc is not null)
                    {
                        driveKind = alloc.OwnerKind == QuotaOwnerKind.DepartmentShared
                            ? DriveKind.DepartmentShared : DriveKind.Personal;
                        driveOwnerId = alloc.OwnerId;
                    }
                }
                int retentionDays = CleanArchCqrs.Application.Features.Files.Retention.FileRetentionPolicy.ResolveDays(current.RetentionDays, configuration);

                var commitSiblings = await db.FileEntries.IgnoreQueryFilters().AsNoTracking()
                    .Where(f => f.TenantId == current.TenantId
                                && f.DriveKind == driveKind
                                && f.DriveOwnerId == driveOwnerId
                                && f.FolderId == current.FolderId && !f.IsDeleted)
                    .Select(f => f.Name)
                    .ToListAsync(token);
                var commitFileName = Drive.Services.FileNameRules.AutoRenameCandidate(current.FileName, commitSiblings);

                file = new FileEntry
                {
                    Id = current.FileId,
                    TenantId = current.TenantId,
                    OwnerId = current.QuotaUserId,
                    DepartmentId = current.DepartmentId,
                    OwningDepartmentId = current.DepartmentId,
                    FolderId = current.FolderId,
                    Name = commitFileName,
                    StorageProviderId = current.ProviderId,
                    QuotaAllocationId = current.QuotaAllocationId,
                    DriveKind = driveKind,
                    DriveOwnerId = driveOwnerId,
                    ExpiresAt = CleanArchCqrs.Application.Features.Files.Retention.FileRetentionPolicy.ComputeExpiresAt(retentionDays),
                    ExpiryWarningSentAt = null,
                    ExpiryReminderStage = null
                };
                db.FileEntries.Add(file);
            }
            file.StorageKey = resolved.ObjectKey;
            file.SizeBytes = resolved.SizeBytes;
            file.ArchiveKind = current.ContentType.StartsWith("application/x-clouddms-zip-") ? current.ContentType["application/x-clouddms-zip-".Length..] : null;
            if (file.ArchiveKind is not null && current.PreviousDocumentVersion.HasValue) file.Name = current.FileName;
            file.OriginalSizeBytes = members.Where(m => !m.IsDirectory).Sum(m => m.SizeBytes);
            db.ArchiveMembers.AddRange(members.Select(m => new ArchiveMember { TenantId = current.TenantId, PackageFileId = file.Id,
                DocumentVersion = current.DocumentVersion, Path = m.Path, ParentPath = m.ParentPath, Name = m.Name, IsDirectory = m.IsDirectory, SizeBytes = m.SizeBytes }));
            file.ContentType = file.ArchiveKind is "folder" or "batch" ? "application/x-clouddms-folder" : "application/octet-stream";
            file.Hash = null;
            // Determine scan status: oversized files skip content scanning but still get name-indexed.
            var maxScanBytes = long.TryParse(configuration["SearchIndex:MaxScanBytes"], out var cfgScanBytes)
                ? cfgScanBytes : 25L * 1024 * 1024;
            var isTooLargeToScan = current.IsLargeFile && resolved.SizeBytes > maxScanBytes;
            file.ScanStatus = isTooLargeToScan ? FileScanStatus.TooLargeToScan.ToString() : "Pending";
            db.FileContentVersions.Add(new FileContentVersion
            {
                TenantId = current.TenantId,
                FileId = current.FileId,
                DocumentVersion = current.DocumentVersion,
                ObjectKey = resolved.ObjectKey,
                ProviderId = current.ProviderId,
                ContentType = file.ArchiveKind is null ? "application/octet-stream" : "application/zip",
                SizeBytes = resolved.SizeBytes,
                Hash = resolved.ProviderHash ?? string.Empty,
                ScanStatus = isTooLargeToScan ? FileScanStatus.TooLargeToScan : FileScanStatus.Pending
            });
            // Adjust quota at commit time.
            if (current.QuotaAllocationId.HasValue)
            {
                // refund = đã đặt trước − thực tế tăng lên
                var refund = checked(current.QuotaReservedBytes + current.PreviousSizeBytes - resolved.SizeBytes);
                if (refund > 0)
                    await quota.ReleaseAllocationAsync(current.QuotaAllocationId.Value, refund, token, refund);
                else if (refund < 0)
                    await quota.ReserveAllocationAsync(current.QuotaAllocationId.Value, -refund, token, -refund);
            }
            else
            {
                // Legacy flow: refund over-reserved amount
                var logicalRefund = checked(current.QuotaReservedBytes + current.PreviousSizeBytes - resolved.SizeBytes);
                var providerRefund = current.PreviousProviderId == current.ProviderId
                    ? checked(current.ProviderReservedBytes + current.PreviousSizeBytes - resolved.SizeBytes)
                    : current.ProviderReservedBytes - resolved.SizeBytes;
                await quota.ReleaseAsync(current.TenantId, current.DepartmentId, current.QuotaUserId,
                    current.ProviderId.GetValueOrDefault(), logicalRefund, token, providerRefund);
                if (current.PreviousProviderId.HasValue && current.PreviousProviderId != current.ProviderId)
                    await quota.ReleaseAsync(current.TenantId, current.DepartmentId, current.QuotaUserId,
                        current.PreviousProviderId.Value, 0, token, current.PreviousSizeBytes);
            }
            db.DocumentOutboxMessages.Add(new DocumentOutboxMessage
            {
                TenantId = current.TenantId,
                FileId = current.FileId,
                DocumentVersion = current.DocumentVersion,
                EventType = current.PreviousDocumentVersion.HasValue ? "DocumentContentChanged" : "DocumentCreated",
                IdempotencyKey = $"multipart:{current.Id:N}",
                Payload = "{}"
            });
        }, ct);
        }
        catch (Common.Exceptions.AuthorizationChangedException)
        {
            // Destination permission was revoked after we claimed the completion slot.
            // Clean up proactively instead of leaving the session stuck in Completing.
            await CleanupCompletingSessionAsync(session, storage, completionOwner, manifestHash, CancellationToken.None, resolved.ObjectKey);
            throw;
        }
        return new(session.FileId, session.DocumentVersion, receipt);
    }

    /// <summary>
    /// Completes a MinIO-buffered multipart upload session:
    /// finalizes the MinIO multipart, creates FileContentVersion (Staging), FileChunk rows, deletes session chunks.
    /// </summary>
    private async Task<MultipartCompletionDto> CompleteMinioAsync(
        FileUploadSession session, CompleteMultipartUploadCommand command, CancellationToken ct)
    {
        if (minioBuffer == null)
            throw new InvalidOperationException("MinIO buffer service is not registered.");
        var orderedParts = command.Parts?.Count > 0
            ? command.Parts.OrderBy(p => p.Number).ToArray()
            : Array.Empty<MultipartPart>();
        var manifestHash = Hash(JsonSerializer.Serialize(orderedParts));

        if (session.Status == FileUploadStatus.Completed)
        {
            if (session.CompletionManifestHash != manifestHash)
                throw new InvalidOperationException("Completion manifest conflicts with the committed upload.");
            var existingOp = await db.AuthorizationOperations.AsNoTracking().SingleAsync(o =>
                o.ScopeKey == "global" && o.IdempotencyKey == OperationKey(session), ct);
            return new(session.FileId, session.DocumentVersion,
                new MutationReceipt(existingOp.Id, existingOp.Version, existingOp.Status));
        }

        var now = DateTimeOffset.UtcNow;
        var opts = largeUploadOptions?.Value ?? new LargeUploadOptions();
        var effectiveExpiry = session.IsLargeFile ? UploadSessionLifecycle.ComputeExpiresAt(session, opts) : session.ExpiresAt;
        if (session.Status is FileUploadStatus.Failed or FileUploadStatus.Expired
            || session.Status == FileUploadStatus.Pending && effectiveExpiry <= now)
            throw new InvalidOperationException("Upload session has expired or was aborted.");

        var (context, user, stamps) = await authorization.RequireAsync(session.FolderId,
            session.PreviousDocumentVersion.HasValue ? session.FileId : null, ct);

        // Claim the completion slot
        var claimTime = DateTimeOffset.UtcNow;
        var completionOwner = Guid.NewGuid();
        int bound;
        if (db.Database.IsRelational())
        {
            bound = await db.FileUploadSessions.IgnoreQueryFilters()
                .Where(s => s.Id == session.Id && s.Status == FileUploadStatus.Pending
                    && s.ExpiresAt > claimTime && s.CompletionManifestHash == null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(x => x.Status, FileUploadStatus.Completing)
                    .SetProperty(x => x.CompletionManifestHash, manifestHash)
                    .SetProperty(x => x.CompletionOwnerId, completionOwner)
                    .SetProperty(x => x.CompletionLeaseExpiresAt, claimTime.AddMinutes(30)), ct);
        }
        else
        {
            var entity = await db.FileUploadSessions.IgnoreQueryFilters()
                .FirstOrDefaultAsync(s => s.Id == session.Id && s.Status == FileUploadStatus.Pending
                    && s.ExpiresAt > claimTime && s.CompletionManifestHash == null, ct);
            if (entity != null)
            {
                entity.Status = FileUploadStatus.Completing;
                entity.CompletionManifestHash = manifestHash;
                entity.CompletionOwnerId = completionOwner;
                entity.CompletionLeaseExpiresAt = claimTime.AddMinutes(30);
                await db.SaveChangesAsync(ct);
            }
            bound = entity != null ? 1 : 0;
        }
        if (bound != 1)
            throw new InvalidOperationException("Completion is already in progress or the upload session is closed.");

        // Finalize MinIO multipart. Frontend goi /complete voi body rong, nen orderedParts rong
        // va S3 tu choi CompleteMultipartUpload khong co part nao -> tu doc manifest tu buffer.
        // manifestHash o tren van tinh tu parts do client gui, giu nguyen ngu nghia idempotency.
        var partsToCommit = orderedParts.Length > 0
            ? orderedParts
            : await minioBuffer.ListPartsAsync(session.MinioObjectKey!, session.MinioUploadId!, ct);
        await minioBuffer.CompleteMultipartAsync(session.MinioObjectKey!, session.MinioUploadId!, partsToCommit, ct);
        // shortcut: actual size verification requires a MinIO HEAD call not yet exposed on IMinioBufferService; treat ReservedBytes as the declared size.

        var chunks = await db.FileUploadSessionChunks
            .Where(c => c.SessionId == session.Id).ToListAsync(ct);

        var maxScanBytes = long.TryParse(configuration["SearchIndex:MaxScanBytes"], out var cfgScanBytes)
            ? cfgScanBytes : 25L * 1024 * 1024;
        var isTooLargeToScan = session.IsLargeFile && session.ReservedBytes > maxScanBytes;

        var request = new MutationRequest("global", OperationKey(session),
            Hash($"minio-complete:{session.Id:N}:{session.FileId:N}:{session.DocumentVersion}:{session.ReservedBytes}:{manifestHash}"));
        MutationReceipt receipt;
        try
        {
            receipt = await coordinator.ExecuteAsync(request, session.UserId, async token =>
            {
                await UploadLifecycleFence.AcquireForUploadAsync(db, user.Id, session.QuotaUserId, token);
                await authorization.AssertCurrentAsync(context, user, stamps, token);
                int claimed;
                if (db.Database.IsRelational())
                {
                    claimed = await db.FileUploadSessions.IgnoreQueryFilters()
                        .Where(s => s.Id == session.Id && s.TenantId == session.TenantId
                            && s.Status == FileUploadStatus.Completing && s.CompletionManifestHash == manifestHash
                            && s.CompletionOwnerId == completionOwner
                            && s.CompletionLeaseExpiresAt > DateTimeOffset.UtcNow)
                        .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, FileUploadStatus.Completed), token);
                }
                else
                {
                    var claimEntity = await db.FileUploadSessions.IgnoreQueryFilters()
                        .FirstOrDefaultAsync(s => s.Id == session.Id && s.TenantId == session.TenantId
                            && s.Status == FileUploadStatus.Completing && s.CompletionManifestHash == manifestHash
                            && s.CompletionOwnerId == completionOwner
                            && s.CompletionLeaseExpiresAt > DateTimeOffset.UtcNow, token);
                    if (claimEntity != null) claimEntity.Status = FileUploadStatus.Completed;
                    claimed = claimEntity != null ? 1 : 0;
                }
                if (claimed != 1) throw new InvalidOperationException("Upload session is no longer open.");

                var current = await db.FileUploadSessions.IgnoreQueryFilters().AsNoTracking()
                    .SingleAsync(s => s.Id == session.Id, token);

                FileEntry file;
                if (current.PreviousDocumentVersion.HasValue)
                {
                    file = await db.FileEntries.IgnoreQueryFilters().SingleAsync(f =>
                        f.TenantId == current.TenantId && f.Id == current.FileId, token);
                    if (file.DocumentVersion != current.PreviousDocumentVersion || file.IsDeleted
                        || file.Lifecycle != FileLifecycle.Active || file.OwnerId != current.QuotaUserId
                        || file.SizeBytes != current.PreviousSizeBytes)
                        throw new AuthorizationChangedException();
                    file.DocumentVersion = current.DocumentVersion;
                    file.AuthorizationVersion = checked(file.AuthorizationVersion + 1);
                    file.ActiveSearchGenerationId = null;
                    // StorageProviderId stays null until ChunkDistributionWorker promotes to Drive
                    if (current.RetentionDays.HasValue && current.RetentionDays.Value > 0)
                    {
                        file.ExpiresAt = CleanArchCqrs.Application.Features.Files.Retention.FileRetentionPolicy.ComputeExpiresAt(current.RetentionDays.Value);
                        file.ExpiryReminderStage = null;
                        file.ExpiryWarningSentAt = null;
                    }
                }
                else
                {
                    DriveKind driveKind = DriveKind.Personal;
                    Guid driveOwnerId = current.QuotaUserId;
                    if (current.QuotaAllocationId.HasValue)
                    {
                        var alloc = await db.QuotaAllocations.AsNoTracking()
                            .FirstOrDefaultAsync(a => a.Id == current.QuotaAllocationId.Value, token);
                        if (alloc is not null)
                        {
                            driveKind = alloc.OwnerKind == QuotaOwnerKind.DepartmentShared
                                ? DriveKind.DepartmentShared : DriveKind.Personal;
                            driveOwnerId = alloc.OwnerId;
                        }
                    }
                    int retentionDays = CleanArchCqrs.Application.Features.Files.Retention.FileRetentionPolicy.ResolveDays(current.RetentionDays, configuration);
                    var commitSiblings = await db.FileEntries.IgnoreQueryFilters().AsNoTracking()
                        .Where(f => f.TenantId == current.TenantId
                                    && f.DriveKind == driveKind
                                    && f.DriveOwnerId == driveOwnerId
                                    && f.FolderId == current.FolderId && !f.IsDeleted)
                        .Select(f => f.Name)
                        .ToListAsync(token);
                    var commitFileName = Drive.Services.FileNameRules.AutoRenameCandidate(current.FileName, commitSiblings);

                    file = new FileEntry
                    {
                        Id = current.FileId,
                        TenantId = current.TenantId,
                        OwnerId = current.QuotaUserId,
                        DepartmentId = current.DepartmentId,
                        OwningDepartmentId = current.DepartmentId,
                        FolderId = current.FolderId,
                        Name = commitFileName,
                        StorageProviderId = null,
                        QuotaAllocationId = current.QuotaAllocationId,
                        DriveKind = driveKind,
                        DriveOwnerId = driveOwnerId,
                        ExpiresAt = CleanArchCqrs.Application.Features.Files.Retention.FileRetentionPolicy.ComputeExpiresAt(retentionDays),
                    };
                    db.FileEntries.Add(file);
                }
                file.StorageKey = current.MinioObjectKey!;
                file.SizeBytes = current.ReservedBytes;
                // I2: ArchiveMembers rows are not written for MinIO-buffered sessions (manifest reader needs range access).
                // Set ArchiveKind = null so download falls through to plain stream instead of failing extraction.
                // TODO: implement manifest reading via IMinioBufferService.OpenRangeAsync adapter to populate ArchiveMembers.
                file.ArchiveKind = null;
                file.ContentType = "application/octet-stream";
                file.Hash = null;
                file.ScanStatus = isTooLargeToScan ? FileScanStatus.TooLargeToScan.ToString() : "Pending";

                // Create FileContentVersion with Staging status
                var versionId = Guid.NewGuid();
                db.FileContentVersions.Add(new FileContentVersion
                {
                    Id = versionId,
                    TenantId = current.TenantId,
                    FileId = current.FileId,
                    DocumentVersion = current.DocumentVersion,
                    ObjectKey = current.MinioObjectKey!,
                    // ProviderId = Guid.Empty: chunks hold individual provider IDs
                    MinioObjectKey = current.MinioObjectKey,
                    ContentType = file.ArchiveKind is null ? "application/octet-stream" : "application/zip",
                    SizeBytes = current.ReservedBytes,
                    Hash = string.Empty,
                    ScanStatus = isTooLargeToScan ? FileScanStatus.TooLargeToScan : FileScanStatus.Pending,
                    PersistStatus = PersistStatus.Staging
                });

                // Promote FileUploadSessionChunks → FileChunk rows (Status = Pending)
                db.FileChunks.AddRange(chunks.Select(c => new FileChunk
                {
                    Id = Guid.NewGuid(),
                    FileContentVersionId = versionId,
                    SequenceNumber = c.SequenceNumber,
                    Offset = c.PlannedOffset,
                    SizeBytes = c.PlannedSizeBytes,
                    ObjectKey = current.MinioObjectKey!,
                    StorageProviderId = null, // null = still in MinIO buffer
                    AllocationId = c.AllocationId,
                    Status = ChunkStatus.Pending
                }));
                db.FileUploadSessionChunks.RemoveRange(chunks);

                db.DocumentOutboxMessages.Add(new DocumentOutboxMessage
                {
                    TenantId = current.TenantId,
                    FileId = current.FileId,
                    DocumentVersion = current.DocumentVersion,
                    EventType = current.PreviousDocumentVersion.HasValue ? "DocumentContentChanged" : "DocumentCreated",
                    IdempotencyKey = $"minio-complete:{current.Id:N}",
                    Payload = "{}"
                });
            }, ct);
        }
        catch (Common.Exceptions.AuthorizationChangedException)
        {
            // Best-effort rollback the Completing status
            if (db.Database.IsRelational())
                await db.FileUploadSessions.IgnoreQueryFilters()
                    .Where(s => s.Id == session.Id && s.Status == FileUploadStatus.Completing
                        && s.CompletionOwnerId == completionOwner)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, FileUploadStatus.Failed)
                        .SetProperty(x => x.QuotaReleasedAt, DateTimeOffset.UtcNow), CancellationToken.None);
            throw;
        }
        return new(session.FileId, session.DocumentVersion, receipt);
    }

    /// <summary>
    /// Rolls back a session that is in the Completing state: sets it to Failed, releases quota, deletes the object.
    /// Used when a signature check or a permission revocation causes us to reject after claiming the completion slot.
    /// </summary>
    private async Task CleanupCompletingSessionAsync(
        FileUploadSession session, IMultipartObjectStorage storage,
        Guid completionOwner, string manifestHash, CancellationToken ct,
        string? resolvedObjectKey = null)
    {
        // Roll back Completing -> Failed
        var cancellations = new UploadSessionCancellation(db, quota);
        var changed = await cancellations.CancelAsync(session, FileUploadStatus.Failed, ct, includeCompleting: true,
            completionOwner: completionOwner, cleanupKey: resolvedObjectKey);
        if (!changed) return;
        try { await cancellations.CleanupAsync(session, storage, ct); }
        catch { /* Durable Failed session keeps cleanup retryable. */ }
    }

    public async Task<bool> AbortAsync(AbortMultipartUploadCommand command, CancellationToken ct)
    {
        var session = await RequireSessionAsync(command.SessionId, ct);
        if (session.Status == FileUploadStatus.Completed) return false;
        if (session.Status is FileUploadStatus.Failed or FileUploadStatus.Expired) return true;
        if (session.Status == FileUploadStatus.Completing) return false;
        // MinIO sessions identified by MinioObjectKey != null; ProviderId is unreliable for them
        if (session.MinioObjectKey != null && minioBuffer != null)
        {
            // Best-effort delete the MinIO object
            try { await minioBuffer.DeleteAsync(session.MinioObjectKey, CancellationToken.None); }
            catch { /* orphan cleaned by MinIO lifecycle policy */ }
            // Release quota per chunk, then remove session
            var chunks = await db.FileUploadSessionChunks
                .Where(c => c.SessionId == session.Id).ToListAsync(ct);
            // C8: for replace sessions, inherited chunks share AllocationId with the live version — do not release those.
            var inheritedAllocIds = new HashSet<Guid>();
            if (session.PreviousDocumentVersion.HasValue)
            {
                var liveCv = await db.FileContentVersions.IgnoreQueryFilters().AsNoTracking()
                    .FirstOrDefaultAsync(v => v.FileId == session.FileId && v.DocumentVersion == session.PreviousDocumentVersion, ct);
                if (liveCv != null)
                {
                    var liveAllocIds = await db.FileChunks.AsNoTracking()
                        .Where(c => c.FileContentVersionId == liveCv.Id)
                        .Select(c => c.AllocationId).ToListAsync(ct);
                    inheritedAllocIds.UnionWith(liveAllocIds);
                }
            }
            await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.ReadCommitted, ct);
                foreach (var chunk in chunks)
                    if (!inheritedAllocIds.Contains(chunk.AllocationId))
                        await quota.ReleaseAllocationAsync(chunk.AllocationId, chunk.PlannedSizeBytes, ct, 0);
                db.FileUploadSessionChunks.RemoveRange(chunks);
                var sessionEntity = await db.FileUploadSessions.IgnoreQueryFilters()
                    .FirstOrDefaultAsync(s => s.Id == session.Id && s.Status == FileUploadStatus.Pending, ct);
                if (sessionEntity != null)
                {
                    sessionEntity.Status = FileUploadStatus.Failed;
                    sessionEntity.QuotaReleasedAt = DateTimeOffset.UtcNow;
                }
                await db.SaveChangesAsync(ct);
                await tx.CommitAsync(ct);
            });
            return true;
        }
        var cancellations = new UploadSessionCancellation(db, quota);
        var aborted = await cancellations.CancelAsync(session, FileUploadStatus.Failed, ct);
        if (!aborted) return false;
        using var storage = await StorageAsync(session, ct);
        try { await cancellations.CleanupAsync(session, storage, ct); }
        catch { /* Cloud cleanup is retried independently of the committed logical refund. */ }
        return true;
    }

    private async Task<FileUploadSession> RequireSessionAsync(Guid id, CancellationToken ct)
    {
        var (ctx, usr, _) = await authorization.RequireAsync(null, null, ct);
        return await db.FileUploadSessions.IgnoreQueryFilters().AsNoTracking().SingleOrDefaultAsync(s =>
            s.Id == id && s.TenantId == ctx.TenantId && s.UserId == usr.Id, ct)
            ?? throw new UnauthorizedAccessException("Upload session is unavailable.");
    }

    private async Task<IMultipartObjectStorage> StorageAsync(FileUploadSession session, CancellationToken ct)
    {
        var provider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
            .SingleAsync(p => p.Id == session.ProviderId && p.IsActive, ct);
        return storageFactory.CreateService(provider) as IMultipartObjectStorage
            ?? throw new NotSupportedException("Provider does not support multipart upload.");
    }

    private static MultipartUploadSessionDto ToDto(FileUploadSession s, string protocol = "S3Multipart",
        string? directUploadUrl = null, int chunkSizeBytes = 3276800, int maxConcurrency = 1) =>
        new(s.Id, s.FileId, s.DocumentVersion, s.ExpiresAt, s.ReservedBytes, protocol, directUploadUrl, chunkSizeBytes,
            s.IsLargeFile, s.PartSizeBytes, s.TotalParts > 0 ? s.TotalParts : null, maxConcurrency,
            s.IsLargeFile ? s.ExpiresAt : default, s.IsLargeFile ? s.AbsoluteExpiresAt : default);
    private static string OperationKey(FileUploadSession s) => Hash($"multipart-complete:{s.Id:N}");
    private static string Hash(string value) => Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
    private static void ValidateKey(string key)
    {
        if (string.IsNullOrWhiteSpace(key) || key.Length > 128)
            throw new ArgumentException("A valid Idempotency-Key is required.");
    }

    // ── Provider limit detection ─────────────────────────────────────────────

    private bool IsProviderLimitException(Exception ex, out TimeSpan? retryAfter)
    {
        retryAfter = null;
        if (providerLimitDetector == null) return false;
        var (isLimit, ra) = providerLimitDetector.TryDetect(ex);
        retryAfter = ra;
        return isLimit;
    }

    private async Task RecordProviderLimitAuditAsync(Guid tenantId, string providerName, CancellationToken ct)
    {
        // Throttle: at most 1 audit log per provider per tenant per hour
        var cacheKey = $"StorageProviderLimited:{tenantId}:{providerName}";
        if (memoryCache != null && memoryCache.TryGetValue(cacheKey, out _))
            return;

        try
        {
            var auditLog = new AuditLog
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId,
                Action = "StorageProviderUploadLimited",
                EntityName = "StorageProvider",
                Details = $"Provider={providerName}"
                // Note: download URL and provider-specific error details are NOT logged
            };
            db.AuditLogs.Add(auditLog);
            await db.SaveChangesAsync(ct);

            if (memoryCache != null)
                memoryCache.Set(cacheKey, true, TimeSpan.FromHours(1));
        }
        catch
        {
            // Audit log failure must not mask the original provider limit error
        }
    }

    // ── GetSessionAsync ──────────────────────────────────────────────────────

    public async Task<CleanArchCqrs.Application.Features.Files.DTOs.UploadSessionStatusDto> GetSessionAsync(
        Guid sessionId, CancellationToken ct)
    {
        var session = await RequireSessionAsync(sessionId, ct);
        var opts = largeUploadOptions?.Value ?? new LargeUploadOptions();
        var now = DateTimeOffset.UtcNow;

        // Determine effective ExpiresAt
        DateTimeOffset effectiveExpiry = session.IsLargeFile
            ? UploadSessionLifecycle.ComputeExpiresAt(session, opts)
            : session.ExpiresAt;

        // Determine status string — if effectively expired but DB still Pending, reflect Expired
        var statusStr = session.Status == FileUploadStatus.Pending && effectiveExpiry <= now
            ? FileUploadStatus.Expired.ToString()
            : session.Status.ToString();

        // For non-expired pending sessions call provider for real progress
        List<int> completedPartNumbers = new();
        long receivedBytes = session.ReportedUploadedBytes;

        // MinIO sessions identified by MinioObjectKey != null; skip provider progress call
        if (session.MinioObjectKey == null && session.Status == FileUploadStatus.Pending && effectiveExpiry > now)
        {
            try
            {
                using var storage = await StorageAsync(session, ct);
                var progress = await storage.GetProgressAsync(
                    session.ObjectKey, session.MultipartUploadId, session.ReservedBytes, ct);
                receivedBytes = progress.ReceivedBytes;
                completedPartNumbers = progress.Parts.Select(p => p.Number).OrderBy(n => n).ToList();
            }
            catch (Exception ex) when (IsProviderLimitException(ex, out var limitRetryAfter))
            {
                var provider2 = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
                    .SingleOrDefaultAsync(p => p.Id == session.ProviderId, ct);
                await RecordProviderLimitAuditAsync(session.TenantId, provider2?.Type.ToString() ?? "Unknown", ct);
                throw new ProviderUploadLimitedException(limitRetryAfter);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // If provider call fails we fall back to ReportedUploadedBytes / empty parts
            }
        }

        // Derive protocol — MinIO sessions always use S3Multipart
        string protocol;
        if (session.MinioObjectKey != null)
        {
            protocol = "S3Multipart";
        }
        else
        {
            var provider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
                .SingleOrDefaultAsync(p => p.Id == session.ProviderId, ct);
            protocol = provider?.Type == StorageProviderType.S3 ? "S3Multipart" : "ResumableUri";
        }

        return new CleanArchCqrs.Application.Features.Files.DTOs.UploadSessionStatusDto(
            SessionId: session.Id,
            FileId: session.FileId,
            FileName: session.FileName,
            SizeBytes: session.ReservedBytes,
            Status: statusStr,
            Protocol: protocol,
            PartSizeBytes: session.PartSizeBytes,
            TotalParts: session.TotalParts > 0 ? session.TotalParts : null,
            CompletedPartNumbers: completedPartNumbers,
            ReceivedBytes: receivedBytes,
            ExpiresAt: effectiveExpiry,
            AbsoluteExpiresAt: session.AbsoluteExpiresAt,
            FolderId: session.FolderId
        );
    }

    // ── ListPendingAsync ─────────────────────────────────────────────────────

    public async Task<IReadOnlyList<CleanArchCqrs.Application.Features.Files.DTOs.UploadSessionStatusDto>> ListPendingAsync(
        CancellationToken ct)
    {
        var (ctx, user, _) = await authorization.RequireAsync(null, null, ct);
        var sessions = await db.FileUploadSessions.IgnoreQueryFilters().AsNoTracking()
            .Where(s => s.TenantId == ctx.TenantId && s.UserId == user.Id
                && s.IsLargeFile && s.Status == FileUploadStatus.Pending)
            .ToListAsync(ct);

        var opts = largeUploadOptions?.Value ?? new LargeUploadOptions();
        var now = DateTimeOffset.UtcNow;

        // Exclude sessions that are effectively expired (idle timeout elapsed)
        sessions = sessions.Where(s => UploadSessionLifecycle.ComputeExpiresAt(s, opts) > now).ToList();

        var result = new List<CleanArchCqrs.Application.Features.Files.DTOs.UploadSessionStatusDto>(sessions.Count);

        // Load providers in bulk
        var providerIds = sessions.Select(s => s.ProviderId).Distinct().ToList();
        var providers = providerIds.Count > 0
            ? await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
                .Where(p => providerIds.Contains(p.Id))
                .ToDictionaryAsync(p => p.Id, ct)
            : new Dictionary<Guid, StorageProvider>();

        foreach (var s in sessions)
        {
            var effectiveExpiry = UploadSessionLifecycle.ComputeExpiresAt(s, opts);
            var statusStr = s.Status.ToString();
            providers.TryGetValue(s.ProviderId.GetValueOrDefault(), out var prov);
            var protocol = prov?.Type == StorageProviderType.S3 ? "S3Multipart" : "ResumableUri";

            result.Add(new CleanArchCqrs.Application.Features.Files.DTOs.UploadSessionStatusDto(
                SessionId: s.Id,
                FileId: s.FileId,
                FileName: s.FileName,
                SizeBytes: s.ReservedBytes,
                Status: statusStr,
                Protocol: protocol,
                PartSizeBytes: s.PartSizeBytes,
                TotalParts: s.TotalParts > 0 ? s.TotalParts : null,
                CompletedPartNumbers: Array.Empty<int>(),
                ReceivedBytes: s.ReportedUploadedBytes,
                ExpiresAt: effectiveExpiry,
                AbsoluteExpiresAt: s.AbsoluteExpiresAt,
                FolderId: s.FolderId
            ));
        }
        return result;
    }

    // ── ResumeSessionAsync ───────────────────────────────────────────────────

    public async Task<CleanArchCqrs.Application.Features.Files.DTOs.ResumeUploadSessionDto> ResumeSessionAsync(
        Guid sessionId, CancellationToken ct)
    {
        var session = await RequireSessionAsync(sessionId, ct);
        var opts = largeUploadOptions?.Value ?? new LargeUploadOptions();
        var now = DateTimeOffset.UtcNow;
        var effectiveExpiry = session.IsLargeFile
            ? UploadSessionLifecycle.ComputeExpiresAt(session, opts)
            : session.ExpiresAt;
        if (effectiveExpiry <= now || session.Status != FileUploadStatus.Pending)
            throw new UploadSessionExpiredException("Phiên upload đã hết hạn.");

        var provider = await db.StorageProviders.IgnoreQueryFilters().AsNoTracking()
            .SingleOrDefaultAsync(p => p.Id == session.ProviderId, ct);
        var isS3 = provider?.Type == StorageProviderType.S3;
        var protocol = isS3 ? "S3Multipart" : "ResumableUri";
        string? directUrl = isS3 ? null : session.MultipartUploadId;
        var maxConcurrency = isS3
            ? (largeUploadOptions?.Value?.Upload?.S3PartConcurrency ?? 8)
            : 1;

        return new CleanArchCqrs.Application.Features.Files.DTOs.ResumeUploadSessionDto(
            DirectUploadUrl: directUrl,
            PartSizeBytes: session.PartSizeBytes,
            Protocol: protocol,
            MaxConcurrency: maxConcurrency
        );
    }
}
