using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Locking;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using System.Data;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CleanArchCqrs.Application.Features.Files.Commands.BeginMultipartUpload;

namespace CleanArchCqrs.Application.Features.UserLifecycle.Commands.OffboardEmployee;

/// <summary>
/// Handler xử lý quy trình vô hiệu hóa Nhân viên (Employee), thu hồi token tức thì,
/// chuyển giao tài sản số về Kho chung phòng ban (DepartmentShared) dưới dạng Bản chụp Chỉ đọc (Read-only Snapshot),
/// và thu hồi 100% Quota cá nhân hoàn trả về Quỹ phòng ban.
/// </summary>
public class OffboardEmployeeCommandHandler : IRequestHandler<OffboardEmployeeCommand, Result<OffboardEmployeeResultDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IQuotaAllocationService _quotaAllocationService;
    private readonly IPhysicalMoveService _physicalMoveService;
    private readonly IStorageServiceFactory _storageServiceFactory;
    private readonly IDataHandoverEngine _dataHandoverEngine;
    private readonly IQuotaLockMonitor? _lockMonitor;
    private readonly ILogger<OffboardEmployeeCommandHandler> _logger;
    private readonly IIdentitySync _identitySync;
    private readonly IAuthorizationMutationCoordinator? _coordinator;
    private readonly ISystemNotifier? _systemNotifier;
    private readonly IStoragePlacementRecovery? _storageRecovery;

    public OffboardEmployeeCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IEmailService emailService,
        IQuotaAllocationService quotaAllocationService,
        IPhysicalMoveService physicalMoveService,
        IStorageServiceFactory storageServiceFactory,
        IDataHandoverEngine dataHandoverEngine,
        ILogger<OffboardEmployeeCommandHandler> logger)
        : this(context, currentUserService, emailService, quotaAllocationService, physicalMoveService, storageServiceFactory, dataHandoverEngine, null, logger, null, null, null, null) { }

    public OffboardEmployeeCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IEmailService emailService,
        IQuotaAllocationService quotaAllocationService,
        IPhysicalMoveService physicalMoveService,
        IStorageServiceFactory storageServiceFactory,
        IDataHandoverEngine dataHandoverEngine,
        IQuotaLockMonitor? lockMonitor = null,
        ILogger<OffboardEmployeeCommandHandler>? logger = null,
        IIdentitySync? identitySync = null,
        IInvitationIssuer? invitationIssuer = null,
        IAuthorizationMutationCoordinator? coordinator = null,
        ISystemNotifier? systemNotifier = null, IStoragePlacementRecovery? storageRecovery = null)
    {
        _context = context;
        _currentUserService = currentUserService;
        _quotaAllocationService = quotaAllocationService;
        _physicalMoveService = physicalMoveService;
        _storageServiceFactory = storageServiceFactory;
        _dataHandoverEngine = dataHandoverEngine;
        _lockMonitor = lockMonitor;
        _identitySync = identitySync ?? new NoOpIdentitySync();
        _logger = logger ?? Microsoft.Extensions.Logging.Abstractions.NullLogger<OffboardEmployeeCommandHandler>.Instance;
        _coordinator = coordinator;
        _systemNotifier = systemNotifier;
        _storageRecovery = storageRecovery;
    }

    public async Task<Result<OffboardEmployeeResultDto>> Handle(OffboardEmployeeCommand request, CancellationToken ct)
    {
        // =========================================================================
        // PREFLIGHT 1: BẢO MẬT MULTI-TENANT & QUYỀN CALLER
        // =========================================================================
        if (!_currentUserService.IsAuthenticated || !_currentUserService.UserId.HasValue)
        {
            return Result<OffboardEmployeeResultDto>.Failure("Yêu cầu chưa được xác thực.");
        }

        var callerUserId = _currentUserService.UserId.Value;
        var callerTenantId = _currentUserService.TenantId;

        if (callerTenantId.HasValue && callerTenantId.Value != request.TenantId)
        {
            _logger.LogWarning("Security Alert: User {UserId} attempted cross-tenant offboard to Tenant {TenantId}", callerUserId, request.TenantId);
            return Result<OffboardEmployeeResultDto>.Failure("Không có quyền thao tác trên tổ chức khác.");
        }

        // =========================================================================
        // PREFLIGHT 2: TỐI ƯU EF CORE [ROUNDTRIP] - NẠP ĐỒNG THỜI CALLER, EMPLOYEE & TARGET
        // =========================================================================

        //Load 2 người người thực hiện thao tác và Employee
        var userIdsToLoad = new HashSet<Guid> { callerUserId, request.EmployeeId };
        // Nếu có thêm target user thì thêm vào
        if (request.TargetUserId.HasValue && request.TargetUserId.Value != Guid.Empty)
        {
            userIdsToLoad.Add(request.TargetUserId.Value);
        }

        // Nạp các thông tin cần thiết của user 
        var loadedUsers = await _context.Users
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
            .Include(u => u.Department)
            .Where(u => u.TenantId == request.TenantId && userIdsToLoad.Contains(u.Id))
            .ToListAsync(ct);

        var callerUser = loadedUsers.FirstOrDefault(u => u.Id == callerUserId);
        if (callerUser == null || !callerUser.IsActive)
        {
            return Result<OffboardEmployeeResultDto>.Failure("Người thực hiện không hợp lệ hoặc đã bị vô hiệu hóa.");
        }

        var isCallerTenantAdmin = callerUser.UserRoles.Any(ur => ur.Role != null && (ur.Role.Name == "TenantAdmin" || ur.Role.Name == "Admin"));
        var isCallerDeptAdmin = callerUser.UserRoles.Any(ur => ur.Role != null && ur.Role.Name == "DepartmentAdmin");

        if (!isCallerTenantAdmin && !isCallerDeptAdmin)
        {
            return Result<OffboardEmployeeResultDto>.Failure("Bạn không có quyền thực hiện chức năng vô hiệu hóa nhân viên.");
        }

        // =========================================================================
        // PREFLIGHT 3: KIỂM TRA NHÂN VIÊN CẦN OFFBOARD
        // =========================================================================
        var employee = loadedUsers.FirstOrDefault(u => u.Id == request.EmployeeId);
        if (employee == null)
        {
            return Result<OffboardEmployeeResultDto>.Failure("Nhân viên cần vô hiệu hóa không tồn tại.");
        }

        var isTargetDeptAdmin = employee.UserRoles.Any(ur => ur.Role != null && ur.Role.Name == "DepartmentAdmin");
        var isTargetTenantAdmin = employee.UserRoles.Any(ur => ur.Role != null && (ur.Role.Name == "TenantAdmin" || ur.Role.Name == "Admin"));

        if (isTargetDeptAdmin || isTargetTenantAdmin)
        {
            return Result<OffboardEmployeeResultDto>.Failure("Tài khoản chỉ định không phải là Nhân viên (Employee). Vui lòng sử dụng chức năng bàn giao Trưởng phòng tương ứng.");
        }

        var isEmployeeRole = employee.UserRoles.Any(ur => ur.Role != null && ur.Role.Name == "Employee");
        if (!isEmployeeRole)
        {
            return Result<OffboardEmployeeResultDto>.Failure("Tài khoản chỉ định không phải là Nhân viên (Employee).");
        }

        // Kiểm tra thẩm quyền phòng ban của Trưởng phòng (Cross-Department IDOR Prevention)
        if (isCallerDeptAdmin && !isCallerTenantAdmin)
        {
            if (callerUser.DepartmentId != employee.DepartmentId)
            {
                return Result<OffboardEmployeeResultDto>.Failure("Trưởng phòng chỉ có quyền vô hiệu hóa nhân viên thuộc phòng ban của mình.");
            }
        }

        var deptId = employee.DepartmentId;
        if (!deptId.HasValue)
        {
            return Result<OffboardEmployeeResultDto>.Failure("Nhân viên chưa được liên kết với phòng ban nào.");
        }

        if (request.IdempotencyKey?.Length > 200 || request.IdempotencyKey is not null && string.IsNullOrWhiteSpace(request.IdempotencyKey))
            return Result<OffboardEmployeeResultDto>.Failure("Idempotency-Key không hợp lệ.");
        var keyHash = ComputeHash256(request.IdempotencyKey ?? Guid.NewGuid().ToString("N"));
        var payloadHash = ComputeHash256(JsonSerializer.Serialize(request with { IdempotencyKey = null }));
        var operation = await FindOperationAsync(request.TenantId, callerUserId, keyHash, ct);
        if (operation is not null)
            return await ReplayAsync(operation, payloadHash, employee, callerUserId, deptId.Value, ct);
        if (!employee.IsActive)
            return Result<OffboardEmployeeResultDto>.Failure("Tài khoản nhân viên cần vô hiệu hóa không tồn tại hoặc đã bị khóa trước đó.");

        // =========================================================================
        // PREFLIGHT 4: XÁC ĐỊNH KỊCH BẢN & NGƯỜI TIẾP NHẬN
        // =========================================================================
        User? targetUser = null;
        EmployeeHandoverScenario scenario;
        bool hasNewEmployeeEmail = !string.IsNullOrWhiteSpace(request.NewEmployeeEmail);
        User? existingNewEmployee = null;

        // Trường hợp mời người mới 
        if (hasNewEmployeeEmail)
        {
            scenario = EmployeeHandoverScenario.InviteNewEmployee;
            var normalizedEmail = request.NewEmployeeEmail!.Trim().ToLowerInvariant();

            // Kiểm tra trùng email người mới và tái sử dụng danh tính (Reactivation)
            existingNewEmployee = await _context.Users
                .IgnoreQueryFilters()
                .Include(u => u.UserRoles)
                .FirstOrDefaultAsync(u => u.Email.ToLower() == normalizedEmail, ct);

            if (existingNewEmployee != null && existingNewEmployee.IsActive)
            {
                return Result<OffboardEmployeeResultDto>.Failure($"Email '{request.NewEmployeeEmail}' đã tồn tại trong hệ thống. Vui lòng chọn người dùng có sẵn hoặc sử dụng email khác.");
            }
        }
        else
        {
            targetUser = loadedUsers.FirstOrDefault(u => u.Id == request.TargetUserId!.Value);
            if (targetUser == null || !targetUser.IsActive)
            {
                return Result<OffboardEmployeeResultDto>.Failure("Người tiếp nhận bàn giao không tồn tại hoặc đang bị vô hiệu hóa.");
            }

            // A lifecycle administrator may initiate offboarding but cannot become a sharing recipient.
            if (targetUser.UserRoles.Any(ur => ur.Role != null &&
                (ur.Role.Name == "TenantAdmin" || ur.Role.Name == "Admin" || ur.Role.Name == "SystemAdmin")))
                return Result<OffboardEmployeeResultDto>.Failure("Tài khoản quản trị tổ chức hoặc hệ thống không tham gia nhận chia sẻ.");

            if (!targetUser.UserRoles.Any(ur => ur.Role != null &&
                (ur.Role.Name == "Employee" || ur.Role.Name == "DepartmentAdmin")))
                return Result<OffboardEmployeeResultDto>.Failure("Người tiếp nhận phải là Nhân viên hoặc Trưởng phòng.");

            var isTargetLead = targetUser.UserRoles.Any(ur => ur.Role != null && ur.Role.Name == "DepartmentAdmin");
            if (isTargetLead)
            {
                // Kịch bản 2: Trưởng phòng Custody
                scenario = EmployeeHandoverScenario.DepartmentAdminCustody;
                if (targetUser.DepartmentId != deptId.Value)
                {
                    return Result<OffboardEmployeeResultDto>.Failure("Trưởng phòng tiếp nhận bàn giao phải thuộc cùng phòng ban với người nghỉ việc.");
                }
            }
            else
            {
                // Kịch bản 1: Đồng nghiệp cùng phòng
                scenario = EmployeeHandoverScenario.DesignatedColleague;
                if (targetUser.DepartmentId != deptId.Value)
                {
                    return Result<OffboardEmployeeResultDto>.Failure("Đồng nghiệp tiếp nhận bàn giao phải thuộc cùng phòng ban với người nghỉ việc.");
                }
            }
        }

        // =========================================================================
        // THỰC THI GIAO DỊCH ATOMIC TRONG TRANSACTION
        // =========================================================================
        OffboardEmployeeResultDto? resultDto = null;
        string? errorMessage = null;
        IReadOnlyList<Folder> rootFoldersToMove = Array.Empty<Folder>();
        IReadOnlyList<FileEntry> looseFilesToMove = Array.Empty<FileEntry>();
        Guid handoverFolderId = Guid.Empty;
        List<Notification> handoverNotifications = [];

        // Replays use the durable receipt, not an automatic replay of tracked entities/external work.
        var strategy = new SingleAttemptStrategy(_context.Database.GetService<ExecutionStrategyDependencies>());
        try
        {
            await strategy.ExecuteAsync(async () =>
            {
                await using var transaction = await _context.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
                try
                {
                    // Serialize both the same employee and reuse of one actor's key across employees.
                    // Every retry rechecks committed state after obtaining the database row locks.
                    foreach (var id in new[] { callerUserId, employee.Id }.Distinct().OrderBy(id => id))
                        await UploadLifecycleFence.AcquireAsync(_context, id, ct, allowInactive: true);
                    if (_context.Database.IsRelational())
                    {
                        await _context.ChangeTracker.Entries<User>().Single(e => e.Entity == employee).ReloadAsync(ct);
                        await _context.ChangeTracker.Entries<User>().Single(e => e.Entity == callerUser).ReloadAsync(ct);
                    }
                    var liveRoles = await _context.UserRoles.IgnoreQueryFilters().Where(r => r.UserId == callerUserId)
                        .Select(r => r.Role.Name).ToListAsync(ct);
                    isCallerTenantAdmin = liveRoles.Any(r => r is "TenantAdmin" or "Admin");
                    isCallerDeptAdmin = liveRoles.Contains("DepartmentAdmin");
                    if (!callerUser.IsActive || callerUser.TenantId != request.TenantId
                        || !isCallerTenantAdmin && !isCallerDeptAdmin
                        || employee.TenantId != request.TenantId || employee.DepartmentId != deptId
                        || isCallerDeptAdmin && !isCallerTenantAdmin && callerUser.DepartmentId != deptId)
                        throw new AuthorizationChangedException();
                    operation = await FindOperationAsync(request.TenantId, callerUserId, keyHash, ct);
                    if (operation is not null)
                    {
                        resultDto = JsonSerializer.Deserialize<OffboardEmployeeResultDto>(operation.ResultJson);
                        await transaction.CommitAsync(ct);
                        return;
                    }
                    if (!employee.IsActive)
                        throw new BusinessRuleException("Tài khoản nhân viên cần vô hiệu hóa không tồn tại hoặc đã bị khóa trước đó.");
                    // -----------------------------------------------------------------
                    // BƯỚC 1: KHÓA QUYỀN TỨC THÌ (Zero-Day Revocation qua Core Engine)
                    // -----------------------------------------------------------------
                    var revokeResult = await _dataHandoverEngine.RevokeUserAccessAsync(employee.Id, ct);

                    // -----------------------------------------------------------------
                    // Retain charged data quota; return unused allocation to the department pool.
                    // -----------------------------------------------------------------
                    var reclamation = await _quotaAllocationService.ReclaimEmployeeAsync(employee.Id, deptId.Value, ct);

                    // -----------------------------------------------------------------
                    // BƯỚC 3: BÀN GIAO TÀI SẢN VỀ KHO CHUNG PHÒNG BAN (DepartmentShared)
                    // -----------------------------------------------------------------
                    var transferRequest = new TransferAssetsRequest(
                        TenantId: request.TenantId,
                        SourceUserId: employee.Id,
                        SourceUserFullName: employee.FullName,
                        DestinationDriveKind: DriveKind.DepartmentShared,
                        DestinationDriveOwnerId: deptId.Value,
                        OwningDepartmentId: deptId.Value,
                        MarkPendingHandover: true
                    );

                    // Keep asset transfer, invitation, folder grant and audit in the caller's transaction.
                    var transferResult = await _dataHandoverEngine.TransferUserAssetsAsync(transferRequest, ct, autoSaveChanges: false);
                    handoverFolderId = transferResult.HandoverFolderId;
                    rootFoldersToMove = transferResult.RootFoldersToMove;
                    looseFilesToMove = transferResult.LooseFilesToMove;

                    // -----------------------------------------------------------------
                    // BƯỚC 4: ĐIỀU PHỐI KỊCH BẢN & PHÂN QUYỀN CHỈ ĐỌC (Phương án A)
                    // -----------------------------------------------------------------
                    if (scenario == EmployeeHandoverScenario.InviteNewEmployee)
                    {
                        var employeeRole = await _context.Roles.FirstOrDefaultAsync(r => r.Name == "Employee", ct);
                        if (employeeRole == null)
                        {
                            errorMessage = "Không tìm thấy cấu hình vai trò Nhân viên (Employee).";
                            await transaction.RollbackAsync(ct);
                            return;
                        }

                        if (existingNewEmployee != null)
                        {
                            targetUser = existingNewEmployee;
                            targetUser.FirstName = request.NewEmployeeFirstName!.Trim();
                            targetUser.LastName = request.NewEmployeeLastName!.Trim();
                            targetUser.PhoneNumber = string.IsNullOrWhiteSpace(request.NewEmployeePhoneNumber) ? null : request.NewEmployeePhoneNumber.Trim();
                            targetUser.TenantId = request.TenantId;
                            targetUser.DepartmentId = deptId.Value;
                            targetUser.IsActive = true;
                            targetUser.EmailConfirmed = false;
                            targetUser.CreatedByUserId = callerUserId;
                            targetUser.AuthorizationVersion = checked(targetUser.AuthorizationVersion + 1);
                            targetUser.UpdatedAt = DateTime.UtcNow;
                        }
                        else
                        {
                            targetUser = new User
                            {
                                Id = Guid.NewGuid(),
                                Email = request.NewEmployeeEmail!.Trim(),
                                FirstName = request.NewEmployeeFirstName!.Trim(),
                                LastName = request.NewEmployeeLastName!.Trim(),
                                PhoneNumber = string.IsNullOrWhiteSpace(request.NewEmployeePhoneNumber) ? null : request.NewEmployeePhoneNumber.Trim(),
                                TenantId = request.TenantId,
                                DepartmentId = deptId.Value,
                                IsActive = true,
                                EmailConfirmed = false,
                                CreatedByUserId = callerUserId
                            };
                            await _context.Users.AddAsync(targetUser, ct);
                        }

                        var hasEmployeeRole = targetUser.UserRoles.Any(ur => ur.RoleId == employeeRole.Id);
                        if (!hasEmployeeRole)
                        {
                            var newUserRole = new UserRole
                            {
                                Id = Guid.NewGuid(),
                                UserId = targetUser.Id,
                                RoleId = employeeRole.Id,
                                User = targetUser,
                                Role = employeeRole
                            };
                            targetUser.UserRoles.Add(newUserRole);
                            _context.UserRoles.Add(newUserRole);
                        }

                        // The worker obtains an Auth-owned invitation only when delivering the email.
                        _context.EmailDeliveries.Add(new EmailDelivery { TenantId = request.TenantId,
                            RecipientUserId = targetUser.Id, IsEmployeeActivation = true });
                    }

                    // Share the handover container using the existing inheritable folder ACL model.
                    // The transfer engine already emits per-file permission events in this transaction.
                    if (targetUser != null && scenario != EmployeeHandoverScenario.DepartmentAdminCustody)
                    {
                        var handoverFolder = _context.Folders.Local.Single(f => f.Id == handoverFolderId);
                        handoverFolder.AuthorizationVersion = checked(handoverFolder.AuthorizationVersion + 1);
                        _context.ResourceGrants.Add(new ResourceGrant
                        {
                            Id = Guid.NewGuid(),
                            TenantId = request.TenantId,
                            ResourceKind = ResourceKind.Folder,
                            ResourceId = handoverFolderId,
                            PrincipalKind = PrincipalKind.User,
                            PrincipalId = targetUser.Id,
                            Role = ResourceRole.Viewer,
                            ExpiresAt = null
                        });
                    }

                    // -----------------------------------------------------------------
                    // BƯỚC 5: AUDIT LOG
                    // -----------------------------------------------------------------
                    var auditLog = new AuditLog
                    {
                        Id = Guid.NewGuid(),
                        TenantId = request.TenantId,
                        UserId = callerUserId,
                        Action = "OFFBOARD_EMPLOYEE",
                        EntityName = "User",
                        EntityId = employee.Id,
                        Details = $"Vô hiệu hóa Nhân viên '{employee.FullName}' ({employee.Email}). Kịch bản: {scenario}. Đã chuyển {transferResult.TransferredFilesCount} files ({transferResult.TransferredBytes} bytes) vào Kho chung phòng ban. Thư mục bàn giao: '{transferResult.HandoverFolderName}'. Chế độ: Read-Only Snapshot (Viewer). Lý do: {request.HandoverReason ?? "N/A"}",
                        CreatedAt = DateTime.UtcNow
                    };
                    _context.AuditLogs.Add(auditLog);


                    // Identity deactivation outbox is written via coordinator after the transaction commits
                    // (spec §7.2: block Redis first, then write outbox). IsActive=false and AuthorizationVersion++
                    // are already applied by DataHandoverEngine.TransferUserAssetsAsync above.
                    resultDto = new OffboardEmployeeResultDto(
                        OffboardedUserId: employee.Id,
                        TargetUserId: targetUser!.Id,
                        TargetUserName: targetUser.FullName,
                        Scenario: scenario,
                        HandoverFolderId: transferResult.HandoverFolderId,
                        HandoverFolderName: transferResult.HandoverFolderName,
                        TransferredFilesCount: transferResult.TransferredFilesCount,
                        TransferredBytes: transferResult.TransferredBytes,
                        TransferredFoldersCount: transferResult.TransferredFoldersCount,
                        AbortedUploadSessionsCount: revokeResult.AbortedUploadSessionsCount,
                        ReclaimedQuotaBytes: revokeResult.ReclaimedQuotaBytes,
                        OffboardedAt: DateTime.UtcNow,
                        ReturnedQuotaBytes: reclamation.ReturnedQuotaBytes,
                        RetainedQuotaBytes: reclamation.RetainedQuotaBytes,
                        ReleasedUploadReservationBytes: revokeResult.ReleasedUploadReservationBytes
                    );

                    operation = new EmployeeOffboardingOperation { TenantId = request.TenantId, ActorUserId = callerUserId,
                        EmployeeId = employee.Id, EmployeeAuthorizationVersion = employee.AuthorizationVersion,
                        KeyHash = keyHash, PayloadHash = payloadHash, ResultJson = JsonSerializer.Serialize(resultDto) };
                    _context.EmployeeOffboardingOperations.Add(operation);
                    var accessDesc = scenario == EmployeeHandoverScenario.DepartmentAdminCustody ? "Trưởng phòng lưu giữ" : "Chỉ xem";
                    handoverNotifications = NotificationQueue.Stage(_context, new[] { targetUser! }, "Bạn được bàn giao tài liệu",
                        $"Tài liệu của {employee.FullName} đã được bàn giao vào Kho chung phòng ban trong thư mục \"{resultDto.HandoverFolderName}\" ({accessDesc}).",
                        NotificationType.HandoverReceived, scenario != EmployeeHandoverScenario.InviteNewEmployee);
                    await _context.SaveChangesAsync(ct);
                    await transaction.CommitAsync(ct);

                }
                catch (BusinessRuleException)
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    throw;
                }
                catch
                {
                    await transaction.RollbackAsync(CancellationToken.None);
                    throw;
                }
            });
        }
        catch (BusinessRuleException ex)
        {
            _logger.LogWarning(ex, "BusinessRule violation during offboard employee {EmployeeId}", request.EmployeeId);
            return Result<OffboardEmployeeResultDto>.Failure(ex.Message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi xảy ra trong quá trình Offboard Nhân viên: {EmployeeId}", request.EmployeeId);
            throw;
        }

        if (resultDto == null)
        {
            return Result<OffboardEmployeeResultDto>.Failure(errorMessage ?? "Dữ liệu không hợp lệ hoặc không đủ quyền thực hiện.");
        }

        // Cloud work is outside the EF retry delegate: never repeat a committed handover.
        // -----------------------------------------------------------------
        // PHYSICAL MOVE BEST-EFFORT NGOÀI TRANSACTION
        // -----------------------------------------------------------------
        var driveRef = new DriveRef(DriveKind.DepartmentShared, deptId.Value, request.TenantId, deptId);
        foreach (var rootFolder in rootFoldersToMove)
        {
            try
            {
                await _physicalMoveService.MoveAsync(
                    StorageNode.ForFolder(rootFolder.Id),
                    StorageNode.ForFolder(handoverFolderId),
                    driveRef, CancellationToken.None);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Physical move best-effort failed for folder {FolderId}", rootFolder.Id);
                if (_storageRecovery is not null) await _storageRecovery.RecordAsync(rootFolder.Id, true, CancellationToken.None);
            }
        }

        foreach (var looseFile in looseFilesToMove)
        {
            try
            {
                if (_storageRecovery is not null)
                {
                    await _storageRecovery.RelocateAsync(looseFile.Id, false, CancellationToken.None);
                    continue;
                }
                if (looseFile.StorageProviderId.HasValue)
                {
                    var externalHandover = await _context.ExternalFolders.AsNoTracking()
                        .FirstOrDefaultAsync(ef =>
                            ef.NodeId == handoverFolderId &&
                            ef.NodeKind == ExternalFolderNodeKind.Folder &&
                            ef.StorageProviderId == looseFile.StorageProviderId.Value,
                            CancellationToken.None);

                    if (externalHandover is null) throw new InvalidOperationException("STORAGE_OBJECT_MAPPING_MISSING");
                    if (externalHandover is not null)
                    {
                        var provider = await _context.StorageProviders.AsNoTracking()
                            .FirstOrDefaultAsync(p => p.Id == looseFile.StorageProviderId.Value, CancellationToken.None);

                        if (provider is null) throw new InvalidOperationException("STORAGE_PROVIDER_MISSING");
                        if (provider is not null)
                        {
                            var storageService = _storageServiceFactory.CreateService(provider);
                            await storageService.MoveItemAsync(looseFile.StorageKey, externalHandover.ExternalFolderId, CancellationToken.None);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Physical move best-effort failed for loose file {FileId}", looseFile.Id);
                if (_storageRecovery is not null) await _storageRecovery.RecordAsync(looseFile.Id, false, CancellationToken.None);
            }
        }

        var completed = await ReplayAsync(operation!, payloadHash, employee, callerUserId, deptId.Value, ct);
        if (completed.IsSuccess && _systemNotifier is not null && handoverNotifications.Count > 0)
        {
            try { await _systemNotifier.PublishRealtimeAsync(handoverNotifications, ct); }
            catch (Exception ex) { _logger.LogWarning("Offboarding realtime push deferred ({FailureCode}).", ex.GetType().Name); }
        }
        return completed;
    }

    private Task<EmployeeOffboardingOperation?> FindOperationAsync(Guid tenantId, Guid actorId, string keyHash, CancellationToken ct) =>
        _context.EmployeeOffboardingOperations.IgnoreQueryFilters().SingleOrDefaultAsync(o =>
            o.TenantId == tenantId && o.ActorUserId == actorId && o.KeyHash == keyHash, ct);

    private async Task<Result<OffboardEmployeeResultDto>> ReplayAsync(EmployeeOffboardingOperation operation,
        string payloadHash, User employee, Guid callerUserId, Guid departmentId, CancellationToken ct)
    {
        if (operation.PayloadHash != payloadHash || operation.EmployeeId != employee.Id)
            return Result<OffboardEmployeeResultDto>.Failure("OFFBOARD_IDEMPOTENCY_CONFLICT");
        // Another request may have committed after our initial user query but before
        // we found its receipt. Do not reject that valid replay using tracked active state.
        var trackedEmployee = _context.ChangeTracker.Entries<User>().SingleOrDefault(e => e.Entity == employee);
        if (trackedEmployee is not null) await trackedEmployee.ReloadAsync(ct);
        // A later reactivation/lifecycle change must not be mistaken for this old operation.
        if (employee.IsActive || employee.TenantId != operation.TenantId || employee.DepartmentId != departmentId
            || employee.AuthorizationVersion != operation.EmployeeAuthorizationVersion)
            return Result<OffboardEmployeeResultDto>.Failure("OFFBOARD_OPERATION_STATE_CHANGED");
        var resultDto = JsonSerializer.Deserialize<OffboardEmployeeResultDto>(operation.ResultJson)
            ?? throw new InvalidOperationException("Invalid offboarding receipt.");
        if (operation.SecurityEnqueuedAt.HasValue) return Result<OffboardEmployeeResultDto>.Success(resultDto);
        // Spec §7.2: block Redis first (via coordinator), then sync Auth via outbox.
        // The employee entity has IsActive=false and AuthorizationVersion already bumped from the transaction above.
        var empScopeKey = employee.TenantId.HasValue ? $"tenant:{employee.TenantId}" : "global";
        var empHashKey = ComputeHash256($"user-offboard:{employee.Id:N}:{employee.AuthorizationVersion}");
        if (_coordinator != null)
        {
            await _coordinator.ExecuteAsync(
                new MutationRequest(empScopeKey, empHashKey, empHashKey),
                callerUserId,
                async oCt => { await _identitySync.EnqueueProvisionAsync(employee, oCt); },
                ct);
        }
        else
        {
            await _identitySync.EnqueueProvisionAsync(employee, ct);
            await _context.SaveChangesAsync(ct);
        }

        // Đồng bộ Scope phòng ban lên Redis (đặc biệt khi có nhân viên thay thế được mời)
        if (_coordinator != null)
        {
            var deptScopeKey = $"department:{departmentId}";
            var deptHashKey = ComputeHash256($"employee-offboard-dept:{departmentId:N}:{employee.AuthorizationVersion}:{resultDto.TargetUserId:N}");
            await _coordinator.ExecuteAsync(
                new MutationRequest(deptScopeKey, deptHashKey, deptHashKey),
                callerUserId,
                _ => Task.CompletedTask,
                ct);
        }

        // Task 11: kiểm tra khoá/mở khoá kho dùng chung sau khi offboard (quota được trả lại DepartmentShared)
        if (_lockMonitor != null) await _lockMonitor.ReevaluateAsync(new LockReevaluation(
            operation.TenantId,
            departmentId,
            new[] { new QuotaOwnerRef(QuotaOwnerKind.DepartmentShared, departmentId) },
            true), CancellationToken.None);


        operation.SecurityEnqueuedAt = DateTimeOffset.UtcNow;
        await _context.SaveChangesAsync(ct);
        return Result<OffboardEmployeeResultDto>.Success(resultDto);
    }
    private static string ComputeHash256(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private sealed class SingleAttemptStrategy(ExecutionStrategyDependencies dependencies)
        : ExecutionStrategy(dependencies, maxRetryCount: 0, maxRetryDelay: TimeSpan.Zero)
    {
        protected override bool ShouldRetryOn(Exception exception) => false;
    }
}
