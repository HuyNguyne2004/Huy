using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Common.Models.Files;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Files.DTOs;
using CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;
using CleanArchCqrs.Application.Features.Quota;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.Files.Commands.UploadFile;

public class UploadFileCommandHandler : IRequestHandler<UploadFileCommand, Result<FileEntryDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly IStorageServiceFactory _storageServiceFactory;
    private readonly IVirusScannerService _virusScannerService;
    private readonly ICurrentUserService _currentUserService;
    private readonly ILogger<UploadFileCommandHandler> _logger;
    private readonly UploadAuthorization _authorization;
    private readonly UploadQuota _quota;
    private readonly IAuthorizationMutationCoordinator _coordinator;
    private readonly IDriveAccessService _driveAccess;
    private readonly IQuotaPlacementService _quotaPlacement;
    private readonly IExternalFolderService _externalFolderService;
    private readonly IHandoverLockGuard _lockGuard;

    public UploadFileCommandHandler(
        IApplicationDbContext context,
        IStorageServiceFactory storageServiceFactory,
        IVirusScannerService virusScannerService,
        ICurrentUserService currentUserService,
        ILogger<UploadFileCommandHandler> logger,
        UploadAuthorization authorization,
        UploadQuota quota,
        IAuthorizationMutationCoordinator coordinator,
        IDriveAccessService driveAccess,
        IQuotaPlacementService quotaPlacement,
        IExternalFolderService externalFolderService,
        IHandoverLockGuard? lockGuard = null, IZipPackageBuilder? zipPackageBuilder = null,
        Microsoft.Extensions.Configuration.IConfiguration? configuration = null,
        IMinioBufferService? minioBuffer = null)
    {
        _configuration = configuration;
        _context = context;
        _storageServiceFactory = storageServiceFactory;
        _virusScannerService = virusScannerService;
        _currentUserService = currentUserService;
        _logger = logger;
        _authorization = authorization;
        _quota = quota;
        _coordinator = coordinator;
        _driveAccess = driveAccess;
        _quotaPlacement = quotaPlacement;
        _externalFolderService = externalFolderService;
        _lockGuard = lockGuard;
        _zipPackageBuilder = zipPackageBuilder;
        _minioBuffer = minioBuffer;
    }

    private readonly IZipPackageBuilder? _zipPackageBuilder;
    private readonly Microsoft.Extensions.Configuration.IConfiguration? _configuration;
    private readonly IMinioBufferService? _minioBuffer;

    public async Task<Result<FileEntryDto>> Handle(UploadFileCommand request, CancellationToken cancellationToken)
    {
        if (request.ArchiveManifest is not null)
            return await HandleZipAsync(request, cancellationToken);
        await _authorization.RequireAsync(request.FolderId, null, cancellationToken);
        if (_zipPackageBuilder is null) throw new InvalidOperationException("ZIP package builder is required.");
        if (!UploadFileCommandValidator.IsAllowedExtension(request.FileName))
            return Result<FileEntryDto>.Failure("Loại tệp này không được phép tải lên.");
        var built = await _zipPackageBuilder.BuildAsync(
            new[] { new ArchiveSource(request.FileName, request.FileStream, request.FileSize) }, Array.Empty<string>(), false, cancellationToken);
        await using var content = built.Content;
        return await HandleZipAsync(request with { FileStream = content, FileSize = content.Length,
            FileName = Guid.NewGuid().ToString("N") + ".zip", ContentType = "application/zip",
            ArchiveKind = "file", ArchiveManifest = built.Members,
            LogicalName = FileNameRules.NormalizeAndSanitize(request.FileName),
            LogicalContentType = request.ContentType }, cancellationToken);
    }

    private async Task<Result<FileEntryDto>> HandleZipAsync(UploadFileCommand request, CancellationToken cancellationToken)
    {
        if (!CleanArchCqrs.Application.Features.Files.Archives.ZipStoragePolicy.IsKind(request.ArchiveKind)
            || request.ArchiveManifest is null || request.ContentType != "application/zip")
            return Result<FileEntryDto>.Failure("Validated ZIP payload and manifest are required.");
        var (uploadContext, authorizedUser, scopeStamps) = await _authorization.RequireAsync(
            request.FolderId, null, cancellationToken);
        if (request.FileSize <= 0 || request.FileName.Length > 255)
            return Result<FileEntryDto>.Failure("Kích thước hoặc tên tệp không hợp lệ.");
        if (!request.FileStream.CanSeek || request.FileStream.Length != request.FileSize)
            return Result<FileEntryDto>.Failure("Luồng tệp không hỗ trợ xác minh kích thước.");
        Guid? currentUserId = _currentUserService.UserId;
        if (!currentUserId.HasValue)
        {
            return Result<FileEntryDto>.Failure("Yêu cầu không hợp lệ: Chưa xác thực danh tính người dùng.");
        }

        Guid? currentTenantId = _currentUserService.TenantId;

        // BẢO MẬT: Chống giả mạo UserId
        if (request.UserIdOverride.HasValue && request.UserIdOverride != currentUserId)
        {
            _logger.LogWarning("Security Alert: User {UserId} attempted unauthorized UserIdOverride to {OverrideId}", currentUserId, request.UserIdOverride);
            _context.AuditLogs.Add(new AuditLog
            {
                Id = Guid.NewGuid(),
                TenantId = currentTenantId ?? Guid.Empty,
                UserId = currentUserId.Value,
                Action = "SecurityTamperingAttempt",
                EntityName = "FileEntry",
                Details = $"CẢNH BÁO BẢO MẬT: Người dùng cố gắng thay đổi UserId thành '{request.UserIdOverride}' khi tải lên tệp tin.",
                CreatedAt = DateTime.UtcNow
            });
            await _context.SaveChangesAsync(cancellationToken);
            return Result<FileEntryDto>.Failure("Không được phép thay đổi người dùng tải lên.");
        }

        currentTenantId = uploadContext.TenantId;
        var user = await _context.Users
            .Include(u => u.Tenant)
            .FirstOrDefaultAsync(u => u.Id == currentUserId.Value && u.IsActive, cancellationToken);

        if (user == null)
        {
            return Result<FileEntryDto>.Failure("Người dùng hiện tại không hợp lệ hoặc đã bị vô hiệu hóa.");
        }

        Guid? tenantId = currentTenantId;
        if (!tenantId.HasValue)
        {
            return Result<FileEntryDto>.Failure("Người dùng hiện tại chưa được liên kết với bất kỳ Tổ chức/Tenant nào.");
        }

        // BẢO MẬT: Chống giả mạo TenantId
        if (request.TenantIdOverride.HasValue && request.TenantIdOverride != tenantId)
        {
            _logger.LogWarning("Security Alert: User {UserId} attempted unauthorized TenantIdOverride to {OverrideTenantId}", currentUserId, request.TenantIdOverride);
            _context.AuditLogs.Add(new AuditLog
            {
                Id = Guid.NewGuid(),
                TenantId = tenantId.Value,
                UserId = currentUserId.Value,
                Action = "SecurityTamperingAttempt",
                EntityName = "FileEntry",
                Details = $"CẢNH BÁO BẢO MẬT: Người dùng cố gắng thay đổi TenantId thành '{request.TenantIdOverride}' khi tải lên tệp tin.",
                CreatedAt = DateTime.UtcNow
            });
            await _context.SaveChangesAsync(cancellationToken);
            return Result<FileEntryDto>.Failure("Không được phép thay đổi tenant tải lên.");
        }

        Guid userId = currentUserId.Value;

        // Kiểm tra Tenant còn hoạt động (IsActive)
        var tenant = await _context.Tenants
            .FirstOrDefaultAsync(t => t.Id == tenantId.Value && t.IsActive, cancellationToken);

        if (tenant == null)
        {
            return Result<FileEntryDto>.Failure("Tổ chức/Tenant không tồn tại hoặc đã bị khóa/vô hiệu hóa.");
        }

        // Drive resolution: FolderId → EnsureCanManageAsync; else → ResolveAsync
        // STRICT OWNERSHIP & REPLACE VALIDATION
        FileEntry? replaceTargetFile = null;
        if (request.ReplaceFileId.HasValue)
        {
            replaceTargetFile = await _context.FileEntries
                .Include(f => f.Metadata)
                .FirstOrDefaultAsync(f => f.Id == request.ReplaceFileId.Value && f.TenantId == tenant.Id && !f.IsDeleted, cancellationToken);
            if (replaceTargetFile == null)
            {
                return Result<FileEntryDto>.Failure("Tệp tin cần thay thế không tồn tại hoặc đã bị xóa.");
            }

            // STRICT OWNERSHIP: Tài liệu của ai tải lên thì chỉ người đó mới có quyền thay thế
            if (replaceTargetFile.OwnerId != userId)
            {
                return Result<FileEntryDto>.Failure("Bạn chỉ có quyền thay thế tệp tin do chính mình tải lên.");
            }

            if (replaceTargetFile.FolderId != request.FolderId)
            {
                return Result<FileEntryDto>.Failure("Tệp tin cần thay thế không nằm trong thư mục đích.");
            }
        }

        DriveRef driveRef;
        Folder? targetFolder = null;
        if (request.FolderId.HasValue)
        {
            targetFolder = await _context.Folders.AsNoTracking()
                .FirstOrDefaultAsync(f => f.Id == request.FolderId.Value && !f.IsDeleted, cancellationToken);
            if (targetFolder == null)
                return Result<FileEntryDto>.Failure("Thư mục đích không tồn tại hoặc bạn không có quyền truy cập.");

            // STRICT OWNERSHIP: Thư mục cá nhân của ai thì chỉ người đó mới được upload vào
            bool isPersonalFolder = targetFolder.DriveKind == DriveKind.Personal;
            bool isFolderOwner = (targetFolder.OwnerId.HasValue && targetFolder.OwnerId.Value == userId)
                || (targetFolder.DriveOwnerId == userId);

            if (isPersonalFolder && !isFolderOwner)
            {
                return Result<FileEntryDto>.Failure("Bạn chỉ có quyền tải tệp tin vào thư mục do chính mình tạo.");
            }

            try
            {
                driveRef = await _driveAccess.EnsureCanManageAsync(targetFolder.DriveKind, targetFolder.DriveOwnerId, cancellationToken);
            }
            catch (DriveAccessDeniedException ex)
            {
                return Result<FileEntryDto>.Failure(ex.Message);
            }
        }
        else if (replaceTargetFile != null)
        {
            // Tệp tin đang được thay thế: Giữ nguyên DriveKind và DriveOwnerId của tệp tin đó
            try
            {
                driveRef = await _driveAccess.EnsureCanManageAsync(replaceTargetFile.DriveKind, replaceTargetFile.DriveOwnerId, cancellationToken);
            }
            catch (DriveAccessDeniedException ex)
            {
                return Result<FileEntryDto>.Failure(ex.Message);
            }
        }
        else
        {
            try
            {
                driveRef = await _driveAccess.ResolveAsync(request.Drive, request.DepartmentId, cancellationToken);
            }
            catch (DriveAccessDeniedException ex)
            {
                return Result<FileEntryDto>.Failure(ex.Message);
            }
        }

        // Guard handover lock for destination folder
        try { await _lockGuard.EnsureNotLockedAsync(request.FolderId, cancellationToken); }
        catch (CleanArchCqrs.Application.Common.Exceptions.BusinessRuleException ex)
        {
            return Result<FileEntryDto>.Failure(ex.Message);
        }

        // Pick quota allocation (validates quota / locks)
        // PickAsync now returns ChunkPlan; extract first entry for single-chunk small-file uploads.
        QuotaAllocation allocation;
        StorageProvider provider;
        ChunkPlan? pickedChunkPlan = null;
        if (replaceTargetFile != null)
        {
            if (await _quotaPlacement.IsUploadLockedAsync(driveRef, cancellationToken))
            {
                return Result<FileEntryDto>.Failure(QuotaMessages.Locked);
            }

            QuotaAllocation? existingAlloc = null;
            if (replaceTargetFile.QuotaAllocationId.HasValue)
            {
                existingAlloc = await _context.QuotaAllocations.IgnoreQueryFilters().AsNoTracking()
                    .FirstOrDefaultAsync(a => a.Id == replaceTargetFile.QuotaAllocationId.Value, cancellationToken);
            }

            if (existingAlloc != null)
            {
                allocation = existingAlloc;
            }
            else
            {
                ChunkPlan chunkPlanReplace;
                try
                {
                    chunkPlanReplace = await _quotaPlacement.PickAsync(driveRef, request.FileSize, cancellationToken);
                }
                catch (UploadQuotaExceededException ex)
                {
                    return Result<FileEntryDto>.Failure(ex.Message);
                }
                var allocIdReplace = chunkPlanReplace.Entries[0].AllocationId;
                var alloc = await _context.QuotaAllocations.IgnoreQueryFilters().AsNoTracking()
                    .FirstOrDefaultAsync(a => a.Id == allocIdReplace, cancellationToken);
                if (alloc == null) return Result<FileEntryDto>.Failure("Không tìm thấy phần quota được phân bổ.");
                allocation = alloc;
            }

            var providerId = replaceTargetFile.StorageProviderId ?? allocation.StorageProviderId;
            var prov = await _context.StorageProviders.AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == providerId && p.IsActive, cancellationToken);
            if (prov == null)
                return Result<FileEntryDto>.Failure("Nhà cung cấp lưu trữ được phân bổ không tồn tại hoặc đã bị vô hiệu hóa.");
            provider = prov;
        }
        else
        {
            ChunkPlan chunkPlanNew;
            try
            {
                chunkPlanNew = await _quotaPlacement.PickAsync(driveRef, request.FileSize, cancellationToken);
            }
            catch (UploadQuotaExceededException ex)
            {
                return Result<FileEntryDto>.Failure(ex.Message);
            }
            pickedChunkPlan = chunkPlanNew;
            var allocIdNew = chunkPlanNew.Entries[0].AllocationId;
            var allocNew = await _context.QuotaAllocations.IgnoreQueryFilters().AsNoTracking()
                .FirstOrDefaultAsync(a => a.Id == allocIdNew, cancellationToken);
            if (allocNew == null) return Result<FileEntryDto>.Failure("Không tìm thấy phần quota được phân bổ.");
            allocation = allocNew;

            var prov = await _context.StorageProviders.AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == allocation.StorageProviderId && p.IsActive, cancellationToken);
            if (prov == null)
                return Result<FileEntryDto>.Failure("Nhà cung cấp lưu trữ được phân bổ không tồn tại hoặc đã bị vô hiệu hóa.");
            provider = prov;
        }

        // Làm sạch và chuẩn hóa Unicode NFC cho tên tệp tin chống Path Traversal
        var safeFileName = FileNameRules.NormalizeAndSanitize(request.FileName);

        // BƯỚC 2: Quét Virus (ClamAV)
        _logger.LogInformation("Scanning file {FileName} ({SizeBytes} bytes) with ClamAV...", safeFileName, request.FileSize);
        var scanResult = await _virusScannerService.ScanStreamAsync(request.FileStream, cancellationToken);

        if (!scanResult.ScanSucceeded || scanResult.IsInfected)
        {
            _logger.LogWarning("Malware detected in upload: {ThreatName}", scanResult.ThreatName);

            var malwareAuditLog = new AuditLog
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.Id,
                UserId = userId,
                Action = scanResult.ThreatName?.StartsWith("SCAN_", StringComparison.Ordinal) == true
                    ? "VirusScanFailed" : "VirusDetected",
                EntityName = "FileEntry",
                Details = $"CẢNH BÁO BẢO MẬT: Phát hiện mã độc '{scanResult.ThreatName}' trong tệp tin '{safeFileName}'. Đã chặn tải lên.",
                CreatedAt = DateTime.UtcNow
            };
            _context.AuditLogs.Add(malwareAuditLog);
            await _context.SaveChangesAsync(cancellationToken);

            return Result<FileEntryDto>.Failure(
                scanResult.ThreatName?.StartsWith("SCAN_", StringComparison.Ordinal) == true
                    ? $"Dịch vụ quét mã độc chưa sẵn sàng hoặc gặp sự cố ({scanResult.ThreatName}). Quá trình tải lên bị chặn để đảm bảo an toàn."
                    : $"Phát hiện mã độc trong tệp tin: {scanResult.ThreatName}! Quá trình tải lên đã bị chặn.");
        }

        // BƯỚC 3: Tính Hash SHA-256
        if (request.FileStream.CanSeek)
        {
            request.FileStream.Position = 0;
        }

        using var sha256 = SHA256.Create();
        var hashBytes = await sha256.ComputeHashAsync(request.FileStream, cancellationToken);
        var hashHex = Convert.ToHexString(hashBytes).ToLowerInvariant();

        if (request.FileStream.CanSeek)
        {
            request.FileStream.Position = 0;
        }

        // MinIO buffer path: upload to staging instead of direct cloud provider
        if (_minioBuffer != null && _minioBuffer.IsEnabled)
        {
            // Use the full chunk plan from PickAsync so multi-provider splits are recorded correctly.
            // For replace-file path pickedChunkPlan is null; fall back to single-chunk using existing allocation.
            var minioChunkPlan = pickedChunkPlan
                ?? new ChunkPlan([new ChunkPlanEntry(0, 0, request.FileSize, allocation.Id, null)]);
            return await HandleMinioAsync(request, uploadContext, authorizedUser, scopeStamps,
                userId, tenant, driveRef, allocation, minioChunkPlan, replaceTargetFile, safeFileName, hashHex, cancellationToken);
        }

        // BƯỚC 4: Định tuyến đến đúng Cloud Provider qua StorageServiceFactory
        _logger.LogInformation("Routing upload to provider: {ProviderName} ({ProviderType})", provider.Name, provider.Type);
        IStorageService storageService;
        try
        {
            storageService = _storageServiceFactory.CreateService(provider);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khởi tạo dịch vụ lưu trữ cho nhà cung cấp {ProviderName} ({ProviderType})", provider.Name, provider.Type);
            return Result<FileEntryDto>.Failure($"Lỗi cấu hình nhà cung cấp lưu trữ ({provider.Name}): {ex.Message}");
        }

        using var storageLease = storageService as IDisposable;
        if (request.ArchiveManifest is not null && storageService is not IRangeObjectStorage)
            return Result<FileEntryDto>.Failure("The selected provider does not support ZIP byte ranges.");

        var storageNode = request.FolderId.HasValue
            ? StorageNode.ForFolder(request.FolderId.Value)
            : StorageNode.DriveRoot(driveRef.Kind, driveRef.OwnerId);

        string destinationFolderId;
        try
        {
            destinationFolderId = await _externalFolderService.EnsureFolderAsync(
                provider, storageService, storageNode, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi kiểm tra/tạo thư mục lưu trữ trên nhà cung cấp {ProviderName}", provider.Name);
            var isTokenError = ex.Message.Contains("invalid_grant", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("expired", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("revoked", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("unauthorized", StringComparison.OrdinalIgnoreCase)
                || ex.GetType().Name.Contains("TokenResponse", StringComparison.OrdinalIgnoreCase);

            if (isTokenError)
            {
                return Result<FileEntryDto>.Failure($"Lỗi kết nối nhà cung cấp lưu trữ ({provider.Name}): Mã ủy quyền đã hết hạn hoặc bị thu hồi. Vui lòng kết nối lại tài khoản lưu trữ.");
            }

            return Result<FileEntryDto>.Failure($"Lỗi kết nối nhà cung cấp lưu trữ ({provider.Name}): {ex.Message}");
        }

        if (storageService is not IIntentObjectStorage intentStorage)
            return Result<FileEntryDto>.Failure("Nhà cung cấp lưu trữ không hỗ trợ upload có thể khôi phục.");
        var fileId = Guid.NewGuid();
        var intent = new LegacyUploadIntent
        {
            TenantId = tenant.Id, UserId = userId, ProviderId = provider.Id,
            FileId = fileId, ParentFolderId = destinationFolderId,
            QuotaAllocationId = allocation.Id,
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(30)
        };
        _context.LegacyUploadIntents.Add(intent);
        await _context.SaveChangesAsync(cancellationToken);
        string storageKey;
        try
        {
            storageKey = await intentStorage.UploadForIntentAsync(
                request.FileStream,
                intent.Id,
                request.ContentType,
                destinationFolderId,
                cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to upload file to cloud provider {ProviderName}", provider.Name);
            var isTokenError = ex.Message.Contains("invalid_grant", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("expired", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("revoked", StringComparison.OrdinalIgnoreCase)
                || ex.Message.Contains("unauthorized", StringComparison.OrdinalIgnoreCase)
                || ex.GetType().Name.Contains("TokenResponse", StringComparison.OrdinalIgnoreCase);

            if (isTokenError)
            {
                return Result<FileEntryDto>.Failure($"Lỗi kết nối nhà cung cấp lưu trữ ({provider.Name}): Mã ủy quyền đã hết hạn hoặc bị thu hồi. Vui lòng kết nối lại tài khoản lưu trữ.");
            }

            return Result<FileEntryDto>.Failure($"Lỗi khi tải tệp tin lên nhà cung cấp lưu trữ ({provider.Name}): {ex.Message}");
        }

        // Uploader-Driven Retention: Người tải lên tự quyết định thời hạn lưu trữ
        // (hoặc fallback giá trị mặc định cấu hình RetentionSettings:DefaultRetentionDays, mặc định 30 ngày).
        int retentionDays = CleanArchCqrs.Application.Features.Files.Retention.FileRetentionPolicy.ResolveDays(request.RetentionDays, _configuration);
        var expiresAt = CleanArchCqrs.Application.Features.Files.Retention.FileRetentionPolicy.ComputeExpiresAt(retentionDays);

        // BƯỚC 5: Cập nhật CSDL trong Transaction an toàn & Bồi hoàn nếu thất bại
        var operationId = Guid.NewGuid();
        var operationKey = Convert.ToHexString(SHA256.HashData(
            Encoding.UTF8.GetBytes($"legacy-upload:{operationId:N}"))).ToLowerInvariant();

        FileEntry? committedFile = null;

        if (replaceTargetFile != null)
        {
            try
            {
                await _coordinator.ExecuteAsync(new MutationRequest("global", operationKey, operationKey),
                    userId, async token =>
                    {
                        await _authorization.AssertCurrentAsync(uploadContext, authorizedUser, scopeStamps, token);
                        int claimed;
                        if (_context.Database.IsRelational())
                        {
                            claimed = await _context.LegacyUploadIntents.IgnoreQueryFilters()
                                .Where(i => i.Id == intent.Id && i.Status == "Pending"
                                    && i.ExpiresAt > DateTimeOffset.UtcNow)
                                .ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, "Committed"), token);
                        }
                        else
                        {
                            var intentEntity = await _context.LegacyUploadIntents.IgnoreQueryFilters()
                                .FirstOrDefaultAsync(i => i.Id == intent.Id && i.Status == "Pending"
                                    && i.ExpiresAt > DateTimeOffset.UtcNow, token);
                            if (intentEntity != null)
                            {
                                intentEntity.Status = "Committed";
                                claimed = 1;
                            }
                            else
                            {
                                claimed = 0;
                            }
                        }
                        if (claimed != 1)
                            throw new InvalidOperationException("Upload intent has expired.");

                        // Bù trừ Quota theo Delta (New - Old)
                        long deltaBytes = request.FileSize - replaceTargetFile.SizeBytes;
                        if (deltaBytes > 0)
                        {
                            await _quota.ReserveAllocationAsync(allocation.Id, deltaBytes, token);
                        }
                        else if (deltaBytes < 0)
                        {
                            await _quota.ReleaseAllocationAsync(allocation.Id, -deltaBytes, token);
                        }

                        // Lưu snapshot của version cũ nếu chưa tồn tại
                        var existingSnapshot = await _context.FileContentVersions
                            .FirstOrDefaultAsync(v => v.FileId == replaceTargetFile.Id && v.DocumentVersion == replaceTargetFile.DocumentVersion, token);
                        if (existingSnapshot == null)
                        {
                            _context.FileContentVersions.Add(new FileContentVersion
                            {
                                TenantId = tenant.Id,
                                FileId = replaceTargetFile.Id,
                                DocumentVersion = replaceTargetFile.DocumentVersion,
                                Hash = replaceTargetFile.Hash ?? string.Empty,
                                ObjectKey = replaceTargetFile.StorageKey,
                                ProviderId = replaceTargetFile.StorageProviderId ?? provider.Id,
                                ContentType = replaceTargetFile.ContentType,
                                SizeBytes = replaceTargetFile.SizeBytes,
                                RetainedStagingBytes = replaceTargetFile.SizeBytes,
                                PhysicalStorageDeletedAt = null,
                                ScanStatus = CleanArchCqrs.Domain.Enums.FileScanStatus.Clean
                            });
                        }

                        // Tăng DocumentVersion và cập nhật metadata của file hiện tại
                        long newVersion = replaceTargetFile.DocumentVersion + 1;
                        var oldFileName = replaceTargetFile.Name;
                        var newFileName = FileNameRules.NormalizeAndSanitize(request.LogicalName ?? safeFileName);

                        // Server-Side Auto-Rename Guard: Chống trùng tên với các tệp khác trong cùng thư mục & Drive
                        var siblingNames = await _context.FileEntries
                            .Where(f => f.TenantId == tenant.Id
                                        && f.DriveKind == replaceTargetFile.DriveKind
                                        && f.DriveOwnerId == replaceTargetFile.DriveOwnerId
                                        && f.FolderId == replaceTargetFile.FolderId
                                        && f.Id != replaceTargetFile.Id
                                        && !f.IsDeleted)
                            .Select(f => f.Name)
                            .ToListAsync(token);
                        var finalFileName = FileNameRules.AutoRenameCandidate(newFileName, siblingNames);

                        replaceTargetFile.Name = finalFileName;
                        replaceTargetFile.ArchiveKind = request.ArchiveKind;
                        replaceTargetFile.OriginalSizeBytes = request.ArchiveKind is null
                            ? null
                            : (request.ArchiveManifest != null
                                ? request.ArchiveManifest.Where(m => !m.IsDirectory).Sum(m => m.SizeBytes)
                                : request.FileSize);

                        replaceTargetFile.DocumentVersion = newVersion;
                        replaceTargetFile.StorageKey = storageKey;
                        replaceTargetFile.SizeBytes = request.FileSize;
                        replaceTargetFile.Hash = hashHex;
                        replaceTargetFile.ContentType = request.ArchiveKind == "file" ? request.LogicalContentType ?? "application/octet-stream"
                            : request.ArchiveKind is not null ? "application/x-clouddms-folder" : "application/octet-stream";
                        replaceTargetFile.StorageProviderId = provider.Id;
                        replaceTargetFile.QuotaAllocationId = allocation.Id;
                        if (request.RetentionDays.HasValue && request.RetentionDays.Value > 0)
                        {
                            replaceTargetFile.ExpiresAt = CleanArchCqrs.Application.Features.Files.Retention.FileRetentionPolicy.ComputeExpiresAt(request.RetentionDays.Value);
                            replaceTargetFile.ExpiryReminderStage = null;
                            replaceTargetFile.ExpiryWarningSentAt = null;
                        }
                        replaceTargetFile.SetUpdatedAt();

                        // Nếu tài liệu có FileMetadata mà tiêu đề đang trùng với tên tệp cũ thì đồng bộ sang tên tệp mới
                        if (replaceTargetFile.Metadata != null && (string.IsNullOrWhiteSpace(replaceTargetFile.Metadata.Title) || replaceTargetFile.Metadata.Title == oldFileName))
                        {
                            replaceTargetFile.Metadata.Title = finalFileName;
                            replaceTargetFile.Metadata.UpdatedAt = DateTime.UtcNow;
                        }

                        // Thêm snapshot cho phiên bản mới
                        _context.FileContentVersions.Add(new FileContentVersion
                        {
                            TenantId = tenant.Id,
                            FileId = replaceTargetFile.Id,
                            DocumentVersion = newVersion,
                            Hash = hashHex,
                            ObjectKey = storageKey,
                            ProviderId = provider.Id,
                            ContentType = replaceTargetFile.ContentType,
                            SizeBytes = request.FileSize,
                            RetainedStagingBytes = 0,
                            PhysicalStorageDeletedAt = null,
                            ScanStatus = CleanArchCqrs.Domain.Enums.FileScanStatus.Clean
                        });

                        if (request.ArchiveManifest is not null)
                        {
                            _context.ArchiveMembers.AddRange(request.ArchiveManifest.Select(m => new ArchiveMember
                            {
                                TenantId = tenant.Id,
                                PackageFileId = replaceTargetFile.Id,
                                DocumentVersion = newVersion,
                                Path = m.Path,
                                ParentPath = m.ParentPath,
                                Name = m.Name,
                                IsDirectory = m.IsDirectory,
                                SizeBytes = m.SizeBytes
                            }));
                        }

                        _context.DocumentOutboxMessages.Add(new DocumentOutboxMessage
                        {
                            TenantId = tenant.Id,
                            FileId = replaceTargetFile.Id,
                            DocumentVersion = newVersion,
                            EventType = "DocumentContentChanged",
                            IdempotencyKey = operationKey,
                            Payload = "{}"
                        });

                        _context.AuditLogs.Add(new AuditLog
                        {
                            TenantId = tenant.Id,
                            UserId = userId,
                            Action = "ReplaceVersion",
                            EntityName = "FileEntry",
                            EntityId = replaceTargetFile.Id,
                            Details = $"Cập nhật tệp tin '{replaceTargetFile.Name}' lên phiên bản {newVersion} ({FormatBytes(request.FileSize)})."
                        });
                    }, cancellationToken);

                committedFile = replaceTargetFile;
            }
            catch (UploadQuotaExceededException ex)
            {
                await _context.LegacyUploadIntents.IgnoreQueryFilters()
                    .Where(i => i.Id == intent.Id && i.Status == "Pending")
                    .ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, "Abandoned"), CancellationToken.None);
                return Result<FileEntryDto>.Failure(ex.Message);
            }
        }
        else
        {
            // Server-Side Auto-Rename Guard: Chống trùng tên file trong cùng thư mục & Drive
            var targetLogicalName = FileNameRules.NormalizeAndSanitize(request.LogicalName ?? safeFileName);
            var existingNames = await _context.FileEntries
                .Where(f => f.TenantId == tenant.Id
                            && f.DriveKind == driveRef.Kind
                            && f.DriveOwnerId == driveRef.OwnerId
                            && f.FolderId == request.FolderId
                            && !f.IsDeleted)
                .Select(f => f.Name)
                .ToListAsync(cancellationToken);
            var finalFileName = FileNameRules.AutoRenameCandidate(targetLogicalName, existingNames);

            var fileEntry = new FileEntry
            {
                ArchiveKind = request.ArchiveKind,
                OriginalSizeBytes = request.ArchiveKind is null ? null : request.ArchiveManifest!.Where(m => !m.IsDirectory).Sum(m => m.SizeBytes),
                Id = fileId,
                TenantId = tenant.Id,
                DepartmentId = user.DepartmentId,
                OwningDepartmentId = user.DepartmentId,
                OwnerId = userId,
                FolderId = request.FolderId,
                Name = finalFileName,
                StorageKey = storageKey,
                ContentType = request.ArchiveKind == "file" ? request.LogicalContentType ?? "application/octet-stream"
                    : request.ArchiveKind is not null ? "application/x-clouddms-folder" : "application/octet-stream",
                SizeBytes = request.FileSize,
                Hash = hashHex,
                ScanStatus = "Clean",
                StorageProviderId = provider.Id,
                QuotaAllocationId = allocation.Id,
                DriveKind = driveRef.Kind,
                DriveOwnerId = driveRef.OwnerId,
                ExpiresAt = expiresAt,
                ExpiryWarningSentAt = null,
                IsDeleted = false,
                CreatedAt = DateTime.UtcNow
            };

            try
            {
                await _coordinator.ExecuteAsync(new MutationRequest("global", operationKey, operationKey),
                    userId, async token =>
                    {
                        await _authorization.AssertCurrentAsync(uploadContext, authorizedUser, scopeStamps, token);
                        int claimed;
                        if (_context.Database.IsRelational())
                        {
                            claimed = await _context.LegacyUploadIntents.IgnoreQueryFilters()
                                .Where(i => i.Id == intent.Id && i.Status == "Pending"
                                    && i.ExpiresAt > DateTimeOffset.UtcNow)
                                .ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, "Committed"), token);
                        }
                        else
                        {
                            var intentEntity = await _context.LegacyUploadIntents.IgnoreQueryFilters()
                                .FirstOrDefaultAsync(i => i.Id == intent.Id && i.Status == "Pending"
                                    && i.ExpiresAt > DateTimeOffset.UtcNow, token);
                            if (intentEntity != null)
                            {
                                intentEntity.Status = "Committed";
                                claimed = 1;
                            }
                            else
                            {
                                claimed = 0;
                            }
                        }
                        if (claimed != 1)
                            throw new InvalidOperationException("Upload intent has expired.");
                        await _quota.ReserveAllocationAsync(allocation.Id, request.FileSize, token);
                        _context.FileEntries.Add(fileEntry);
                        if (request.ArchiveManifest is not null)
                        {
                            if (request.ArchiveKind is null) fileEntry.ContentType = "application/zip";
                            _context.ArchiveMembers.AddRange(request.ArchiveManifest.Select(m => new ArchiveMember
                            {
                                TenantId = tenant.Id, PackageFileId = fileEntry.Id, DocumentVersion = 1,
                                Path = m.Path, ParentPath = m.ParentPath, Name = m.Name,
                                IsDirectory = m.IsDirectory, SizeBytes = m.SizeBytes
                            }));
                        }
                        _context.FileContentVersions.Add(new FileContentVersion
                        {
                            TenantId = tenant.Id, FileId = fileEntry.Id, DocumentVersion = 1,
                            ObjectKey = storageKey, ProviderId = provider.Id,
                            ContentType = request.ArchiveManifest is null ? "application/octet-stream" : "application/zip", SizeBytes = request.FileSize,
                            Hash = hashHex, ScanStatus = CleanArchCqrs.Domain.Enums.FileScanStatus.Clean
                        });
                        // Gói nén cũng phải vào hàng đợi lập chỉ mục.
                        _context.DocumentOutboxMessages.Add(new DocumentOutboxMessage
                        {
                            TenantId = tenant.Id, FileId = fileEntry.Id, DocumentVersion = 1,
                            EventType = "DocumentCreated", IdempotencyKey = operationKey,
                            Payload = "{}"
                        });
                        _context.AuditLogs.Add(new AuditLog
                        {
                            TenantId = tenant.Id, UserId = userId, Action = "Upload",
                            EntityName = "FileEntry", EntityId = fileEntry.Id,
                            Details = $"Tải lên '{request.FileName}' ({FormatBytes(request.FileSize)})."
                        });
                    }, cancellationToken);

                committedFile = fileEntry;
            }
            catch (UploadQuotaExceededException ex)
            {
                await _context.LegacyUploadIntents.IgnoreQueryFilters()
                    .Where(i => i.Id == intent.Id && i.Status == "Pending")
                    .ExecuteUpdateAsync(s => s.SetProperty(i => i.Status, "Abandoned"), CancellationToken.None);
                return Result<FileEntryDto>.Failure(ex.Message);
            }
        }

        _logger.LogInformation("Successfully processed file {FileName} with ID {FileId} on {ProviderType}",
            committedFile!.Name, committedFile.Id, provider.Type);

        var dto = new FileEntryDto(
            committedFile.Id,
            committedFile.TenantId,
            committedFile.OwnerId,
            user.FullName,
            committedFile.FolderId,
            committedFile.Name,
            committedFile.StorageKey,
            committedFile.ContentType,
            committedFile.SizeBytes,
            committedFile.Hash,
            committedFile.ScanStatus,
            provider.Id,
            provider.Name,
            provider.Type.ToString(),
            committedFile.CreatedAt,
            ExpiresAt: committedFile.ExpiresAt, ArchiveKind: committedFile.ArchiveKind, OriginalSizeBytes: committedFile.OriginalSizeBytes
        );

        return Result<FileEntryDto>.Success(dto);
    }

    // MinIO buffer path: upload small file to staging bucket; ChunkDistributionWorker will move to drives later.
    private async Task<Result<FileEntryDto>> HandleMinioAsync(
        UploadFileCommand request,
        FileAccessContext uploadContext,
        CleanArchCqrs.Domain.Entities.User authorizedUser,
        UploadAuthorizationProof scopeStamps,
        Guid userId,
        CleanArchCqrs.Domain.Entities.Tenant tenant,
        DriveRef driveRef,
        QuotaAllocation allocation,
        ChunkPlan chunkPlan,
        FileEntry? replaceTargetFile,
        string safeFileName,
        string hashHex,
        CancellationToken cancellationToken)
    {
        var objectKey = $"uploads/{Guid.NewGuid():N}";
        if (request.FileStream.CanSeek) request.FileStream.Position = 0;
        await _minioBuffer!.PutAsync(objectKey, request.FileStream, request.ContentType ?? "application/octet-stream", cancellationToken);

        int retentionDays = CleanArchCqrs.Application.Features.Files.Retention.FileRetentionPolicy
            .ResolveDays(request.RetentionDays, _configuration);
        var expiresAt = CleanArchCqrs.Application.Features.Files.Retention.FileRetentionPolicy.ComputeExpiresAt(retentionDays);
        var operationKey = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"minio-upload:{Guid.NewGuid():N}"))).ToLowerInvariant();
        var user = authorizedUser;

        FileEntry? committedFile = null;

        if (replaceTargetFile != null)
        {
            long newVersion = replaceTargetFile.DocumentVersion + 1;
            var siblingNames = await _context.FileEntries
                .Where(f => f.TenantId == tenant.Id
                            && f.DriveKind == replaceTargetFile.DriveKind
                            && f.DriveOwnerId == replaceTargetFile.DriveOwnerId
                            && f.FolderId == replaceTargetFile.FolderId
                            && f.Id != replaceTargetFile.Id && !f.IsDeleted)
                .Select(f => f.Name).ToListAsync(cancellationToken);
            var finalFileName = FileNameRules.AutoRenameCandidate(
                FileNameRules.NormalizeAndSanitize(request.LogicalName ?? safeFileName), siblingNames);

            await _coordinator.ExecuteAsync(new MutationRequest("global", operationKey, operationKey),
                userId, async token =>
                {
                    await _authorization.AssertCurrentAsync(uploadContext, authorizedUser, scopeStamps, token);
                    // C4: quota already reserved by PickAsync upstream; no second reservation here.

                    var existingSnapshot = await _context.FileContentVersions
                        .FirstOrDefaultAsync(v => v.FileId == replaceTargetFile.Id
                            && v.DocumentVersion == replaceTargetFile.DocumentVersion, token);
                    if (existingSnapshot == null)
                    {
                        _context.FileContentVersions.Add(new FileContentVersion
                        {
                            TenantId = tenant.Id, FileId = replaceTargetFile.Id,
                            DocumentVersion = replaceTargetFile.DocumentVersion,
                            Hash = replaceTargetFile.Hash ?? string.Empty,
                            ObjectKey = replaceTargetFile.StorageKey,
                            ProviderId = replaceTargetFile.StorageProviderId,
                            ContentType = replaceTargetFile.ContentType,
                            SizeBytes = replaceTargetFile.SizeBytes, RetainedStagingBytes = replaceTargetFile.SizeBytes,
                            PhysicalStorageDeletedAt = null, ScanStatus = CleanArchCqrs.Domain.Enums.FileScanStatus.Clean
                        });
                    }

                    replaceTargetFile.Name = finalFileName;
                    replaceTargetFile.ArchiveKind = request.ArchiveKind;
                    replaceTargetFile.OriginalSizeBytes = ResolveOriginalSizeBytes(request);
                    replaceTargetFile.DocumentVersion = newVersion;
                    replaceTargetFile.StorageKey = objectKey;
                    replaceTargetFile.SizeBytes = request.FileSize;
                    replaceTargetFile.Hash = hashHex;
                    replaceTargetFile.ContentType = ResolveFileEntryContentType(request);
                    replaceTargetFile.ScanStatus = "Pending";
                    // MinIO sessions identified by MinioObjectKey != null; ProviderId is null until distributed.
                    replaceTargetFile.StorageProviderId = null;
                    replaceTargetFile.QuotaAllocationId = allocation.Id;
                    replaceTargetFile.SetUpdatedAt();

                    var newVersionEntity = new FileContentVersion
                    {
                        TenantId = tenant.Id, FileId = replaceTargetFile.Id, DocumentVersion = newVersion,
                        Hash = hashHex, ObjectKey = objectKey,
                        // MinIO sessions identified by MinioObjectKey != null; ProviderId is null until distributed.
                        ProviderId = null,
                        MinioObjectKey = objectKey, PersistStatus = PersistStatus.Staging,
                        ContentType = request.ArchiveManifest is null ? "application/octet-stream" : "application/zip",
                        SizeBytes = request.FileSize,
                        RetainedStagingBytes = 0, PhysicalStorageDeletedAt = null,
                        ScanStatus = CleanArchCqrs.Domain.Enums.FileScanStatus.Pending
                    };
                    _context.FileContentVersions.Add(newVersionEntity);
                    AddArchiveMembers(tenant.Id, replaceTargetFile.Id, newVersion, request.ArchiveManifest);
                    _context.FileChunks.AddRange(chunkPlan.Entries.Select(e => new FileChunk
                    {
                        Id = Guid.NewGuid(), FileContentVersionId = newVersionEntity.Id,
                        SequenceNumber = e.SequenceNumber, Offset = e.Offset, SizeBytes = e.SizeBytes,
                        ObjectKey = objectKey, StorageProviderId = null, AllocationId = e.AllocationId,
                        Status = CleanArchCqrs.Domain.Enums.ChunkStatus.Pending
                    }));
                    _context.DocumentOutboxMessages.Add(new DocumentOutboxMessage
                    {
                        TenantId = tenant.Id, FileId = replaceTargetFile.Id, DocumentVersion = newVersion,
                        EventType = "DocumentContentChanged", IdempotencyKey = operationKey, Payload = "{}"
                    });
                    _context.AuditLogs.Add(new AuditLog
                    {
                        TenantId = tenant.Id, UserId = userId, Action = "ReplaceVersion",
                        EntityName = "FileEntry", EntityId = replaceTargetFile.Id,
                        Details = $"Cập nhật tệp '{replaceTargetFile.Name}' lên phiên bản {newVersion} qua MinIO buffer ({FormatBytes(request.FileSize)})."
                    });
                }, cancellationToken);

            committedFile = replaceTargetFile;
        }
        else
        {
            var existingNames = await _context.FileEntries
                .Where(f => f.TenantId == tenant.Id
                            && f.DriveKind == driveRef.Kind
                            && f.DriveOwnerId == driveRef.OwnerId
                            && f.FolderId == request.FolderId && !f.IsDeleted)
                .Select(f => f.Name).ToListAsync(cancellationToken);
            var finalFileName = FileNameRules.AutoRenameCandidate(
                FileNameRules.NormalizeAndSanitize(request.LogicalName ?? safeFileName), existingNames);
            var fileId = Guid.NewGuid();
            var fileEntry = new FileEntry
            {
                ArchiveKind = request.ArchiveKind,
                OriginalSizeBytes = ResolveOriginalSizeBytes(request),
                Id = fileId, TenantId = tenant.Id, DepartmentId = user.DepartmentId,
                OwningDepartmentId = user.DepartmentId, OwnerId = userId,
                FolderId = request.FolderId, Name = finalFileName,
                StorageKey = objectKey, ContentType = ResolveFileEntryContentType(request),
                SizeBytes = request.FileSize, Hash = hashHex, ScanStatus = "Pending",
                // MinIO sessions identified by MinioObjectKey != null; ProviderId is null until distributed.
                StorageProviderId = null,
                QuotaAllocationId = allocation.Id,
                DriveKind = driveRef.Kind, DriveOwnerId = driveRef.OwnerId,
                ExpiresAt = expiresAt, IsDeleted = false, CreatedAt = DateTime.UtcNow
            };

            await _coordinator.ExecuteAsync(new MutationRequest("global", operationKey, operationKey),
                userId, async token =>
                {
                    await _authorization.AssertCurrentAsync(uploadContext, authorizedUser, scopeStamps, token);
                    // C4: quota already reserved by PickAsync upstream; no second reservation here.
                    _context.FileEntries.Add(fileEntry);
                    AddArchiveMembers(tenant.Id, fileEntry.Id, 1, request.ArchiveManifest);
                    var newFileVersionEntity = new FileContentVersion
                    {
                        TenantId = tenant.Id, FileId = fileEntry.Id, DocumentVersion = 1,
                        Hash = hashHex, ObjectKey = objectKey,
                        // MinIO sessions identified by MinioObjectKey != null; ProviderId is null until distributed.
                        ProviderId = null,
                        MinioObjectKey = objectKey, PersistStatus = PersistStatus.Staging,
                        ContentType = request.ArchiveManifest is null ? "application/octet-stream" : "application/zip",
                        SizeBytes = request.FileSize,
                        RetainedStagingBytes = 0, PhysicalStorageDeletedAt = null,
                        ScanStatus = CleanArchCqrs.Domain.Enums.FileScanStatus.Pending
                    };
                    _context.FileContentVersions.Add(newFileVersionEntity);
                    _context.FileChunks.AddRange(chunkPlan.Entries.Select(e => new FileChunk
                    {
                        Id = Guid.NewGuid(), FileContentVersionId = newFileVersionEntity.Id,
                        SequenceNumber = e.SequenceNumber, Offset = e.Offset, SizeBytes = e.SizeBytes,
                        ObjectKey = objectKey, StorageProviderId = null, AllocationId = e.AllocationId,
                        Status = CleanArchCqrs.Domain.Enums.ChunkStatus.Pending
                    }));
                    _context.DocumentOutboxMessages.Add(new DocumentOutboxMessage
                    {
                        TenantId = tenant.Id, FileId = fileEntry.Id, DocumentVersion = 1,
                        EventType = "DocumentCreated", IdempotencyKey = operationKey, Payload = "{}"
                    });
                    _context.AuditLogs.Add(new AuditLog
                    {
                        TenantId = tenant.Id, UserId = userId, Action = "Upload",
                        EntityName = "FileEntry", EntityId = fileEntry.Id,
                        Details = $"Tải lên '{request.FileName}' qua MinIO buffer ({FormatBytes(request.FileSize)})."
                    });
                }, cancellationToken);

            committedFile = fileEntry;
        }

        _logger.LogInformation("MinIO buffer upload complete: {FileName} -> {ObjectKey}", committedFile!.Name, objectKey);

        return Result<FileEntryDto>.Success(new FileEntryDto(
            committedFile.Id, committedFile.TenantId, committedFile.OwnerId, user.FullName,
            committedFile.FolderId, committedFile.Name, committedFile.StorageKey,
            committedFile.ContentType, committedFile.SizeBytes, committedFile.Hash,
            committedFile.ScanStatus, committedFile.StorageProviderId ?? Guid.Empty,
            "MinIO Buffer", "MinIO",
            committedFile.CreatedAt, ExpiresAt: committedFile.ExpiresAt,
            ArchiveKind: committedFile.ArchiveKind, OriginalSizeBytes: committedFile.OriginalSizeBytes));
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "0 B";
        string[] sizes = { "B", "KB", "MB", "GB", "TB" };
        int order = 0;
        double len = bytes;
        while (len >= 1024 && order < sizes.Length - 1)
        {
            order++;
            len /= 1024;
        }
        return $"{len:0.##} {sizes[order]}";
    }

    private static string ResolveFileEntryContentType(UploadFileCommand request)
        => request.ArchiveKind == "file" ? request.LogicalContentType ?? "application/octet-stream"
            : request.ArchiveKind is not null ? "application/x-clouddms-folder"
            : request.ArchiveManifest is not null ? "application/zip"
            : "application/octet-stream";

    private static long? ResolveOriginalSizeBytes(UploadFileCommand request)
        => request.ArchiveKind is null
            ? null
            : (request.ArchiveManifest != null
                ? request.ArchiveManifest.Where(m => !m.IsDirectory).Sum(m => m.SizeBytes)
                : request.FileSize);

    private void AddArchiveMembers(Guid tenantId, Guid fileId, long documentVersion, IReadOnlyList<ArchiveManifestItem>? manifest)
    {
        if (manifest is null) return;
        _context.ArchiveMembers.AddRange(manifest.Select(m => new ArchiveMember
        {
            TenantId = tenantId,
            PackageFileId = fileId,
            DocumentVersion = documentVersion,
            Path = m.Path,
            ParentPath = m.ParentPath,
            Name = m.Name,
            IsDirectory = m.IsDirectory,
            SizeBytes = m.SizeBytes
        }));
    }

    private static string AutoRenameCandidate(string fileName, IEnumerable<string> existingNames)
        => FileNameRules.AutoRenameCandidate(fileName, existingNames);
}
