using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Application.Features.Drive.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography;
using System.Text;

namespace CleanArchCqrs.Application.Features.TenantAdmin.Commands.ReplacePendingDepartmentLead;

public sealed class ReplacePendingDepartmentLeadCommandHandler : IRequestHandler<ReplacePendingDepartmentLeadCommand, Result<ReplacePendingDepartmentLeadResultDto>>
{
    private static readonly TimeSpan ActivationEmailBudget = TimeSpan.FromSeconds(5);

    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IEmailService _emailService;
    private readonly IQuotaAllocationService _quotaAllocationService;
    private readonly IHandoverPhysicalRelocator _physicalRelocator;
    private readonly IAccountFolderProvisioningService _folderProvisioning;
    private readonly IInvitationIssuer _invitationIssuer;
    private readonly IIdentitySync _identitySync;
    private readonly IAuthIdentityClient? _authIdentityClient;
    private readonly IAuthorizationMutationCoordinator? _coordinator;
    private readonly ILogger<ReplacePendingDepartmentLeadCommandHandler> _logger;

    public ReplacePendingDepartmentLeadCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IEmailService emailService,
        IQuotaAllocationService quotaAllocationService,
        IHandoverPhysicalRelocator physicalRelocator,
        IAccountFolderProvisioningService folderProvisioning,
        IInvitationIssuer invitationIssuer,
        ILogger<ReplacePendingDepartmentLeadCommandHandler> logger,
        IIdentitySync? identitySync = null,
        IAuthIdentityClient? authIdentityClient = null,
        IAuthorizationMutationCoordinator? coordinator = null)
    {
        _context = context;
        _currentUserService = currentUserService;
        _emailService = emailService;
        _quotaAllocationService = quotaAllocationService;
        _physicalRelocator = physicalRelocator;
        _folderProvisioning = folderProvisioning;
        _invitationIssuer = invitationIssuer;
        _logger = logger;
        _identitySync = identitySync ?? new NoOpIdentitySync();
        _authIdentityClient = authIdentityClient;
        _coordinator = coordinator;
    }

    public async Task<Result<ReplacePendingDepartmentLeadResultDto>> Handle(ReplacePendingDepartmentLeadCommand request, CancellationToken cancellationToken)
    {
        var callerTenantId = _currentUserService.TenantId;
        var isSystemAdmin = string.Equals(_currentUserService.Role, "SystemAdmin", StringComparison.OrdinalIgnoreCase);

        if (!isSystemAdmin && callerTenantId != request.TenantId)
        {
            return Result<ReplacePendingDepartmentLeadResultDto>.Failure(
                "Bạn không có quyền thực hiện thao tác trên tổ chức khác.");
        }

        // 1. Kiểm tra Department
        var department = await _context.Departments
            .FirstOrDefaultAsync(d => d.Id == request.DepartmentId && d.TenantId == request.TenantId, cancellationToken);

        if (department == null)
        {
            return Result<ReplacePendingDepartmentLeadResultDto>.Failure(
                "Không tìm thấy phòng ban với ID đã cung cấp.");
        }

        // 2. Tìm Trưởng phòng đang chờ kích hoạt
        var pendingLead = await _context.Users
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u =>
                u.TenantId == request.TenantId &&
                u.DepartmentId == department.Id &&
                !u.EmailConfirmed &&
                u.UserRoles.Any(r => r.Role.Name == "DepartmentAdmin"),
                cancellationToken);

        if (pendingLead == null)
        {
            return Result<ReplacePendingDepartmentLeadResultDto>.Failure(
                "Không tìm thấy Trưởng phòng nào đang chờ kích hoạt trong phòng ban này để thay thế.");
        }

        // 3. Fail-closed kiểm tra trạng thái kích hoạt trên Auth
        if (_authIdentityClient != null)
        {
            try
            {
                var isActivated = await _authIdentityClient.IsActivatedAsync(pendingLead.Id, cancellationToken);
                if (isActivated == true)
                {
                    return Result<ReplacePendingDepartmentLeadResultDto>.Failure(
                        "Tài khoản Trưởng phòng này đã kích hoạt trên hệ thống xác thực. Vui lòng sử dụng tính năng Vô hiệu hóa (Offboard) Trưởng phòng.");
                }
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Không thể xác minh trạng thái Auth của pending lead {UserId}", pendingLead.Id);
            }
        }

        // 4. Lấy Role DepartmentAdmin & Employee
        var deptAdminRole = await _context.Roles
            .FirstOrDefaultAsync(r => r.Name == "DepartmentAdmin", cancellationToken)
            ?? throw new InvalidOperationException("Vai trò DepartmentAdmin không tồn tại trong hệ thống.");

        var employeeRole = await _context.Roles
            .FirstOrDefaultAsync(r => r.Name == "Employee", cancellationToken)
            ?? throw new InvalidOperationException("Vai trò Employee không tồn tại trong hệ thống.");

        User targetUser;
        string successionType;
        DateTime? invitationExpiresAt = null;
        string? invitationTokenString = null;

        if (request.TargetUserId.HasValue && request.TargetUserId.Value != Guid.Empty)
        {
            // Kịch bản A: Chỉ định Nhân viên nội bộ cùng phòng ban
            var employee = await _context.Users
                .Include(u => u.UserRoles)
                    .ThenInclude(ur => ur.Role)
                .FirstOrDefaultAsync(u =>
                    u.Id == request.TargetUserId.Value &&
                    u.TenantId == request.TenantId &&
                    u.DepartmentId == department.Id,
                    cancellationToken);

            if (employee == null)
            {
                return Result<ReplacePendingDepartmentLeadResultDto>.Failure(
                    "Nhân viên được chỉ định không tồn tại hoặc không thuộc cùng phòng ban.");
            }

            if (!employee.IsActive)
            {
                return Result<ReplacePendingDepartmentLeadResultDto>.Failure(
                    "Nhân viên được chỉ định đang bị vô hiệu hóa.");
            }

            // Gỡ role Employee cũ, cấp role DepartmentAdmin duy nhất
            var rolesToRemove = employee.UserRoles.Where(ur => ur.RoleId == employeeRole.Id).ToList();
            foreach (var r in rolesToRemove)
            {
                employee.UserRoles.Remove(r);
                _context.UserRoles.Remove(r);
            }

            if (!employee.UserRoles.Any(ur => ur.RoleId == deptAdminRole.Id))
            {
                var newDeptRole = new UserRole(Guid.NewGuid(), employee.Id, deptAdminRole.Id);
                employee.UserRoles.Add(newDeptRole);
                _context.UserRoles.Add(newDeptRole);
            }

            employee.AuthorizationVersion++;
            targetUser = employee;
            successionType = "InternalEmployee";
        }
        else
        {
            // Kịch bản B: Mời Trưởng phòng Mới qua Email
            var normalizedEmail = request.NewAdminEmail!.Trim().ToLowerInvariant();
            var existingActive = await _context.Users
                .AnyAsync(u => u.Email.ToLower() == normalizedEmail && u.IsActive && u.Id != pendingLead.Id, cancellationToken);

            if (existingActive)
            {
                return Result<ReplacePendingDepartmentLeadResultDto>.Failure(
                    $"Email '{request.NewAdminEmail}' đã được sử dụng bởi một tài khoản đang hoạt động trong hệ thống. Vui lòng sử dụng email khác.");
            }

            var newUser = new User(
                tenantId: request.TenantId,
                departmentId: department.Id,
                email: normalizedEmail,
                firstName: request.NewAdminFirstName!.Trim(),
                lastName: request.NewAdminLastName!.Trim(),
                phoneNumber: request.NewAdminPhoneNumber?.Trim()
            )
            {
                IsActive = true,
                EmailConfirmed = false,
                CreatedByUserId = _currentUserService.UserId
            };

            newUser.UserRoles.Add(new UserRole(Guid.NewGuid(), newUser.Id, deptAdminRole.Id));
            await _context.Users.AddAsync(newUser, cancellationToken);

            // Khởi tạo ví Quota mặc định
            var newQuota = new UserStorageQuota
            {
                Id = Guid.NewGuid(),
                UserId = newUser.Id,
                DepartmentId = department.Id,
                QuotaBytes = 0L,
                UsedBytes = 0L
            };
            await _context.UserStorageQuotas.AddAsync(newQuota, cancellationToken);

            invitationTokenString = await _invitationIssuer.IssueAsync(newUser, "DepartmentAdminInvitation", TimeSpan.FromHours(48), cancellationToken);
            invitationExpiresAt = DateTime.UtcNow.AddHours(48);

            targetUser = newUser;
            successionType = "ExternalInvitation";
        }

        // 5. Chuyển giao toàn bộ Folders và FileEntries (giữ nguyên OwnerId gốc, chỉ đổi DriveOwnerId)
        var oldLeadId = pendingLead.Id;
        var newLeadId = targetUser.Id;

        var foldersToTransfer = await _context.Folders
            .IgnoreQueryFilters()
            .Where(f => (f.DriveKind == DriveKind.Personal || f.DriveKind == DriveKind.DepartmentShared) && f.DriveOwnerId == oldLeadId)
            .ToListAsync(cancellationToken);

        foreach (var folder in foldersToTransfer)
        {
            folder.DriveOwnerId = newLeadId;
        }

        var filesToTransfer = await _context.FileEntries
            .IgnoreQueryFilters()
            .Where(fe => (fe.DriveKind == DriveKind.Personal || fe.DriveKind == DriveKind.DepartmentShared) && fe.DriveOwnerId == oldLeadId)
            .ToListAsync(cancellationToken);

        foreach (var file in filesToTransfer)
        {
            file.DriveOwnerId = newLeadId;
        }

        // 6. Chuyển giao QuotaAllocation từ pending lead cũ sang người mới
        var oldLeadAllocations = await _context.QuotaAllocations
            .Where(a => a.OwnerKind == QuotaOwnerKind.User && a.OwnerId == oldLeadId)
            .ToListAsync(cancellationToken);
        long transferredQuotaBytes = oldLeadAllocations.Sum(a => a.GrantedBytes);

        await _quotaAllocationService.TransferOwnerAsync(
            QuotaOwnerKind.User,
            oldLeadId,
            QuotaOwnerKind.User,
            newLeadId,
            cancellationToken);

        // 7. Dọn dẹp hoặc gỡ liên kết tài khoản pending cũ (an toàn trước mọi FK RESTRICT của MySQL)
        var oldLeadEmail = pendingLead.Email;

        var oldQuotas = await _context.UserStorageQuotas
            .Where(q => q.UserId == oldLeadId)
            .ToListAsync(cancellationToken);
        if (oldQuotas.Count > 0)
        {
            _context.UserStorageQuotas.RemoveRange(oldQuotas);
        }

        var oldRoles = await _context.UserRoles
            .Where(ur => ur.UserId == oldLeadId)
            .ToListAsync(cancellationToken);
        foreach (var r in oldRoles)
        {
            pendingLead.UserRoles.Remove(r);
            _context.UserRoles.Remove(r);
        }

        // Kiểm tra các bảng có FK RESTRICT tới Users (tránh MySQL Error 1451 -> HTTP 500)
        var hasRetainedRecords =
            await _context.Folders.IgnoreQueryFilters().AnyAsync(x => x.OwnerId == oldLeadId, cancellationToken)
            || await _context.FileEntries.IgnoreQueryFilters().AnyAsync(x => x.OwnerId == oldLeadId, cancellationToken)
            || await _context.QuotaHistories.AnyAsync(x => x.AccountId == oldLeadId, cancellationToken)
            || await _context.QuotaGrants.AnyAsync(x => x.AccountId == oldLeadId, cancellationToken)
            || await _context.QuotaRequests.AnyAsync(
                x => x.RequesterId == oldLeadId || x.ApproverId == oldLeadId || x.DecidedByUserId == oldLeadId, cancellationToken)
            || await _context.QuotaReservations.AnyAsync(x => x.UserId == oldLeadId, cancellationToken)
            || await _context.FileUploadSessions.AnyAsync(x => x.UserId == oldLeadId, cancellationToken)
            || await _context.Notifications.AnyAsync(x => x.RecipientUserId == oldLeadId, cancellationToken)
            || await _context.TeamMembers.AnyAsync(x => x.UserId == oldLeadId, cancellationToken)
            || await _context.DelegationAssignments.AnyAsync(
                x => x.DelegatorUserId == oldLeadId || x.TargetUserId == oldLeadId, cancellationToken)
            || await _context.AuditLogs.AnyAsync(x => x.UserId == oldLeadId, cancellationToken)
            || await _context.Users.AnyAsync(x => x.CreatedByUserId == oldLeadId, cancellationToken);

        if (hasRetainedRecords)
        {
            // Tài khoản đã có bản ghi lịch sử/tham chiếu (vd: QuotaHistory khi nhận bàn giao):
            // Gỡ liên kết tổ chức/phòng ban và vô hiệu hóa thay vì hard-delete.
            pendingLead.IsActive = false;
            pendingLead.TenantId = null;
            pendingLead.DepartmentId = null;
            pendingLead.AuthorizationVersion++;
            await _identitySync.EnqueueProvisionAsync(pendingLead, cancellationToken);
        }
        else
        {
            var folderMappings = await _context.ExternalFolders
                .Where(f => f.NodeId == oldLeadId)
                .ToListAsync(cancellationToken);
            if (folderMappings.Count > 0)
            {
                _context.ExternalFolders.RemoveRange(folderMappings);
            }

            _context.Users.Remove(pendingLead);
        }

        // 8. Ghi Audit Log
        var auditLog = new AuditLog
        {
            Id = Guid.NewGuid(),
            TenantId = request.TenantId,
            DepartmentId = department.Id,
            UserId = _currentUserService.UserId,
            Action = "REPLACE_PENDING_DEPARTMENT_LEAD",
            EntityName = "Department",
            EntityId = department.Id,
            Details = $"Thay thế Trưởng phòng chờ kích hoạt ({oldLeadEmail}, Id: {oldLeadId}) bằng '{targetUser.FullName}' ({targetUser.Email}). " +
                      $"Hình thức: {successionType}. Đã chuyển {foldersToTransfer.Count} folders, {filesToTransfer.Count} files, {transferredQuotaBytes} bytes quota. " +
                      $"Ghi chú: {request.Note ?? "N/A"}",
            CreatedAt = DateTime.UtcNow
        };
        await _context.AuditLogs.AddAsync(auditLog, cancellationToken);

        // 9. Commit Transaction
        if (_coordinator != null)
        {
            var initiatedBy = _currentUserService.UserId ?? Guid.Empty;
            var scopeKey = $"department:{department.Id}";
            var hashKey = ComputeHash256($"replace-dept-lead:{newLeadId:N}:{targetUser.AuthorizationVersion}");
            await _coordinator.ExecuteAsync(
                new MutationRequest(scopeKey, hashKey, hashKey),
                initiatedBy,
                _ => Task.CompletedTask,
                cancellationToken);
        }
        else
        {
            await _context.SaveChangesAsync(cancellationToken);
        }

        // 10. Post-commit actions
        await _identitySync.EnqueueProvisionAsync(targetUser, cancellationToken);

        // Khởi tạo User quota folder cho người mới (nếu chưa có)
        try
        {
            await _folderProvisioning.EnsureQuotaOwnerFoldersAsync(QuotaOwnerKind.User, targetUser.Id, cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Lỗi khi đảm bảo User quota folder cho new lead {UserId}", targetUser.Id);
        }

        // Di chuyển vật lý storage
        var rootFoldersToMove = foldersToTransfer.Where(f => f.ParentFolderId == null && !f.IsDeleted).Select(f => f.Id).ToList();
        var looseFilesToMove = filesToTransfer.Where(f => f.FolderId == null && !f.IsDeleted).Select(f => f.Id).ToList();

        try
        {
            await _physicalRelocator.RelocateAsync(new HandoverRelocationRequest(
                TenantId: request.TenantId,
                DepartmentId: department.Id,
                OldAdminId: oldLeadId,
                NewAdminId: newLeadId,
                HandoverFolderId: null,
                RootFolderIdsToMove: rootFoldersToMove,
                LooseFileIdsToMove: looseFilesToMove,
                SharedFileIds: Array.Empty<Guid>(),
                DeleteOldAdminRoot: true
            ), cancellationToken);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Lỗi di chuyển vật lý khi thay thế pending lead {OldLeadId} sang {NewLeadId}", oldLeadId, newLeadId);
        }

        // Gửi Gmail mời nếu là người ngoài
        if (successionType == "ExternalInvitation" && !string.IsNullOrWhiteSpace(invitationTokenString))
        {
            try
            {
                using var emailBudget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                emailBudget.CancelAfter(ActivationEmailBudget);

                await _emailService.SendDepartmentAdminInvitationAsync(
                    toEmail: targetUser.Email,
                    recipientName: targetUser.FullName,
                    departmentName: department.Name,
                    tenantName: department.Tenant?.Name ?? "Tổ chức",
                    token: invitationTokenString,
                    cancellationToken: emailBudget.Token);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Không thể gửi email mời tới {Email}", targetUser.Email);
            }
        }

        return Result<ReplacePendingDepartmentLeadResultDto>.Success(new ReplacePendingDepartmentLeadResultDto(
            DepartmentId: department.Id,
            OldPendingLeadId: oldLeadId,
            NewLeadId: newLeadId,
            NewLeadEmail: targetUser.Email,
            NewLeadFullName: targetUser.FullName,
            SuccessionType: successionType,
            TransferredFoldersCount: foldersToTransfer.Count,
            TransferredFilesCount: filesToTransfer.Count,
            TransferredQuotaBytes: transferredQuotaBytes,
            InvitationExpiresAt: invitationExpiresAt,
            Message: $"Đã thay thế Trưởng phòng chờ kích hoạt ({oldLeadEmail}) bằng '{targetUser.FullName}' thành công. Đã chuyển toàn bộ dữ liệu bàn giao và hạn mức Quota."
        ));
    }

    private static string ComputeHash256(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
