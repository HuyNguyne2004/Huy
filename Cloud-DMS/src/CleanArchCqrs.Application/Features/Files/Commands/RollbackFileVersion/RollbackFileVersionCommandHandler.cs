using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Files.DTOs;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography;
using System.Text;

namespace CleanArchCqrs.Application.Features.Files.Commands.RollbackFileVersion;

public class RollbackFileVersionCommandHandler(
    IApplicationDbContext context,
    ICurrentUserService currentUserService,
    IAuthorizationMutationCoordinator coordinator,
    UploadQuota quota,
    ILogger<RollbackFileVersionCommandHandler> logger)
    : IRequestHandler<RollbackFileVersionCommand, Result<FileEntryDto>>
{
    public async Task<Result<FileEntryDto>> Handle(RollbackFileVersionCommand request, CancellationToken cancellationToken)
    {
        var userId = currentUserService.UserId;
        var tenantId = currentUserService.TenantId;

        if (!userId.HasValue || !tenantId.HasValue)
        {
            return Result<FileEntryDto>.Failure("Bạn cần đăng nhập để thực hiện thao tác này.");
        }

        var file = await context.FileEntries
            .Include(f => f.Metadata)
            .FirstOrDefaultAsync(f => f.Id == request.FileId && f.TenantId == tenantId.Value && !f.IsDeleted, cancellationToken);

        if (file is null)
        {
            return Result<FileEntryDto>.Failure("Tệp tin không tồn tại hoặc đã bị xóa.");
        }

        // STRICT OWNERSHIP: Tài liệu của ai tải lên thì chỉ người đó mới có quyền Khôi phục (Rollback)
        if (file.OwnerId != userId.Value)
        {
            return Result<FileEntryDto>.Failure("Bạn chỉ có quyền khôi phục phiên bản cho tệp tin do chính mình tải lên.");
        }

        if (request.TargetVersion == file.DocumentVersion)
        {
            return Result<FileEntryDto>.Failure("Tệp tin hiện tại đã ở phiên bản này rồi.");
        }

        // Kiểm tra xem file cần rollback về có tồn tại không 
        var targetVersionContent = await context.FileContentVersions
            .FirstOrDefaultAsync(v => v.FileId == file.Id && v.DocumentVersion == request.TargetVersion
                && v.TenantId == tenantId.Value, cancellationToken);

        if (targetVersionContent is null)
        {
            return Result<FileEntryDto>.Failure("Phiên bản cần khôi phục không tồn tại.");
        }

        if (targetVersionContent.PhysicalStorageDeletedAt != null)
        {
            return Result<FileEntryDto>.Failure("Phiên bản này đã bị giải phóng dung lượng vật lý khỏi hệ thống lưu trữ (sau 60 phút) và không thể khôi phục được nữa.");
        }

        var user = await context.Users.AsNoTracking()
            .FirstOrDefaultAsync(u => u.Id == userId.Value, cancellationToken);

        var provider = await context.StorageProviders.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == targetVersionContent.ProviderId && p.IsActive, cancellationToken);

        if (provider is null)
        {
            return Result<FileEntryDto>.Failure("Kho lưu trữ chứa phiên bản này không khả dụng hoặc đã bị vô hiệu hóa.");
        }

        var operationId = Guid.NewGuid();
        var operationKey = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes($"rollback-file:{operationId:N}"))).ToLowerInvariant();

        try
        {
            await coordinator.ExecuteAsync(new MutationRequest("global", operationKey, operationKey),
                userId.Value, async token =>
                {
                    // 1. Lưu snapshot của phiên bản hiện tại nếu chưa có
                    var currentSnapshot = await context.FileContentVersions
                        .FirstOrDefaultAsync(v => v.FileId == file.Id && v.DocumentVersion == file.DocumentVersion, token);

                    if (currentSnapshot == null)
                    {
                        context.FileContentVersions.Add(new FileContentVersion
                        {
                            TenantId = file.TenantId,
                            FileId = file.Id,
                            DocumentVersion = file.DocumentVersion,
                            Hash = file.Hash ?? string.Empty,
                            ObjectKey = file.StorageKey,
                            ProviderId = file.StorageProviderId ?? targetVersionContent.ProviderId,
                            ContentType = file.ContentType,
                            SizeBytes = file.SizeBytes,
                            RetainedStagingBytes = file.SizeBytes,
                            PhysicalStorageDeletedAt = null,
                            ScanStatus = FileScanStatus.Clean
                        });
                    }

                    // 2. Bù trừ Quota: Delta = targetVersionContent.SizeBytes - file.SizeBytes
                    long deltaBytes = targetVersionContent.SizeBytes - file.SizeBytes;
                    if (file.QuotaAllocationId.HasValue)
                    {
                        if (deltaBytes > 0)
                        {
                            await quota.ReserveAllocationAsync(file.QuotaAllocationId.Value, deltaBytes, token);
                        }
                        else if (deltaBytes < 0)
                        {
                            await quota.ReleaseAllocationAsync(file.QuotaAllocationId.Value, -deltaBytes, token);
                        }
                    }

                    // 3. Tăng DocumentVersion và trỏ nội dung sang target version
                    long newVersion = file.DocumentVersion + 1;
                    file.DocumentVersion = newVersion;
                    file.StorageKey = targetVersionContent.ObjectKey;
                    file.SizeBytes = targetVersionContent.SizeBytes;
                    file.Hash = targetVersionContent.Hash;
                    file.ContentType = targetVersionContent.ContentType;
                    file.StorageProviderId = targetVersionContent.ProviderId;
                    file.SetUpdatedAt();

                    // Khôi phục các thành phần nén & tên tệp nếu có từ target version
                    var targetMembers = await context.ArchiveMembers.AsNoTracking()
                        .Where(m => m.PackageFileId == file.Id && m.DocumentVersion == targetVersionContent.DocumentVersion && !m.IsDirectory)
                        .ToListAsync(token);
                    if (targetMembers.Count > 0)
                    {
                        file.OriginalSizeBytes = targetMembers.Sum(m => m.SizeBytes);
                        var firstMember = targetMembers.FirstOrDefault();
                        if (firstMember != null && file.ArchiveKind == "file" && !string.IsNullOrWhiteSpace(firstMember.Name))
                        {
                            file.Name = firstMember.Name;
                            if (file.Metadata != null)
                            {
                                file.Metadata.Title = firstMember.Name;
                                file.Metadata.UpdatedAt = DateTime.UtcNow;
                            }
                        }
                    }
                    else
                    {
                        file.OriginalSizeBytes = null;
                    }

                    // 4. Tạo bản ghi FileContentVersion mới cho newVersion
                    context.FileContentVersions.Add(new FileContentVersion
                    {
                        TenantId = file.TenantId,
                        FileId = file.Id,
                        DocumentVersion = newVersion,
                        Hash = targetVersionContent.Hash,
                        ObjectKey = targetVersionContent.ObjectKey,
                        ProviderId = targetVersionContent.ProviderId,
                        ContentType = targetVersionContent.ContentType,
                        SizeBytes = targetVersionContent.SizeBytes,
                        RetainedStagingBytes = 0,
                        PhysicalStorageDeletedAt = null,
                        ScanStatus = FileScanStatus.Clean
                    });

                    // 5. Thêm outbox message
                    context.DocumentOutboxMessages.Add(new DocumentOutboxMessage
                    {
                        TenantId = file.TenantId,
                        FileId = file.Id,
                        DocumentVersion = newVersion,
                        EventType = "DocumentContentChanged",
                        IdempotencyKey = operationKey,
                        Payload = "{}"
                    });

                    // 6. Ghi AuditLog
                    context.AuditLogs.Add(new AuditLog
                    {
                        TenantId = file.TenantId,
                        UserId = userId.Value,
                        Action = "RollbackVersion",
                        EntityName = "FileEntry",
                        EntityId = file.Id,
                        Details = $"Khôi phục tệp tin '{file.Name}' về nội dung phiên bản {request.TargetVersion} (tạo phiên bản mới {newVersion})."
                    });
                }, cancellationToken);
        }
        catch (UploadQuotaExceededException ex)
        {
            return Result<FileEntryDto>.Failure(ex.Message);
        }

        logger.LogInformation("Successfully rolled back file {FileName} ({FileId}) to version {TargetVersion} as version {NewVersion}",
            file.Name, file.Id, request.TargetVersion, file.DocumentVersion);

        var dto = new FileEntryDto(
            file.Id,
            file.TenantId,
            file.OwnerId,
            user?.FullName ?? "Unknown",
            file.FolderId,
            file.Name,
            file.StorageKey,
            file.ContentType,
            file.SizeBytes,
            file.Hash,
            file.ScanStatus,
            provider.Id,
            provider.Name,
            provider.Type.ToString(),
            file.CreatedAt,
            ExpiresAt: file.ExpiresAt,
            ArchiveKind: file.ArchiveKind,
            OriginalSizeBytes: file.OriginalSizeBytes
        );

        return Result<FileEntryDto>.Success(dto);
    }
}
