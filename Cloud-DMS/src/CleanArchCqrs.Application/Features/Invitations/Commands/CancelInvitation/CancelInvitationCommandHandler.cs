using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Exceptions;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Application.Features.Invitations.Common;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography;
using System.Text;

namespace CleanArchCqrs.Application.Features.Invitations.Commands.CancelInvitation;

public sealed class CancelInvitationCommandHandler : IRequestHandler<CancelInvitationCommand, Result<CancelInvitationResultDto>>
{
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly ILogger<CancelInvitationCommandHandler> _logger;
    private readonly IAuthorizationMutationCoordinator? _coordinator;
    private readonly IAuthIdentityClient? _authIdentityClient;
    private readonly IIdentitySync _identitySync;
    private readonly IQuotaAllocationService _quotaAllocationService;

    public CancelInvitationCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        ILogger<CancelInvitationCommandHandler> logger,
        IAuthorizationMutationCoordinator? coordinator = null,
        IAuthIdentityClient? authIdentityClient = null,
        IIdentitySync? identitySync = null,
        IQuotaAllocationService? quotaAllocationService = null)
    {
        _context = context;
        _currentUserService = currentUserService;
        _logger = logger;
        _coordinator = coordinator;
        _authIdentityClient = authIdentityClient;
        _identitySync = identitySync ?? new NoOpIdentitySync();
        _quotaAllocationService = quotaAllocationService!;
    }

    public async Task<Result<CancelInvitationResultDto>> Handle(CancelInvitationCommand request, CancellationToken cancellationToken)
    {
        // 1. EARS-06: Tìm người dùng mục tiêu
        var targetUser = await _context.Users
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
            .Include(u => u.Tenant)
            .Include(u => u.Department)
            .FirstOrDefaultAsync(u => u.Id == request.TargetUserId, cancellationToken);

        if (targetUser == null)
        {
            return Result<CancelInvitationResultDto>.Failure("Không tìm thấy thông tin tài khoản được mời.");
        }

        // 2. EARS-14: Chặn tài khoản đã Active
        if (targetUser.EmailConfirmed && targetUser.IsActive)
        {
            return Result<CancelInvitationResultDto>.Failure(
                "Tài khoản đã kích hoạt, không thể hủy lời mời. Vui lòng sử dụng quy trình thôi việc/vô hiệu hóa nhân sự (Offboard).");
        }

        // 3. EARS-13A-E: Scope Guard Validation
        var targetRole = targetUser.UserRoles.Select(ur => ur.Role.Name).FirstOrDefault() ?? "Employee";
        // Kiểm tra người hủy có phải người mời hay không 
        var scopeResult = InvitationScopeGuard.ValidateScope(_currentUserService, targetUser, targetRole);
        if (scopeResult.IsFailure)
        {
            return Result<CancelInvitationResultDto>.Failure(scopeResult.Error!);
        }

        // Guard: Chặn hủy trực tiếp đối với DepartmentAdmin hoặc TenantAdmin đang chờ kích hoạt
        var isDepartmentAdmin = targetUser.UserRoles.Any(ur => string.Equals(ur.Role.Name, "DepartmentAdmin", StringComparison.OrdinalIgnoreCase));
        if (isDepartmentAdmin)
        {
            return Result<CancelInvitationResultDto>.Failure(
                "Không thể hủy trực tiếp lời mời của Trưởng phòng đang chờ kích hoạt. Vui lòng sử dụng tính năng 'Thay thế Trưởng phòng' để chuyển giao dữ liệu bàn giao và đảm bảo quyền điều hành phòng ban.");
        }

        var isTenantAdmin = targetUser.UserRoles.Any(ur => string.Equals(ur.Role.Name, "TenantAdmin", StringComparison.OrdinalIgnoreCase));
        if (isTenantAdmin && targetUser.TenantId.HasValue)
        {
            var otherActiveOrPendingAdmins = await _context.Users
                .AnyAsync(u => u.TenantId == targetUser.TenantId && u.Id != targetUser.Id && u.UserRoles.Any(ur => ur.Role.Name == "TenantAdmin"), cancellationToken);
            if (!otherActiveOrPendingAdmins)
            {
                return Result<CancelInvitationResultDto>.Failure(
                    "Không thể hủy trực tiếp lời mời của Quản trị viên duy nhất của tổ chức. Vui lòng sử dụng tính năng 'Thay thế Quản trị viên' để mời người khác thay thế.");
            }
        }

        var userEmail = targetUser.Email;
        var tenantId = targetUser.TenantId;
        var userId = targetUser.Id;
        var authVersion = targetUser.AuthorizationVersion;

        // 4. EARS-16 & EARS-17: Smart Cleanup Engine
        // Nếu là người ngoài gửi nhầm (chưa từng đăng nhập, chưa xác nhận email) -> Hard Delete
        // DMS không bao giờ ghi EmailConfirmed/LastLoginAt (Auth giữ trạng thái đăng nhập), nên guard
        // EARS-14 ở bước 2 không khớp với bất kỳ tài khoản thật nào. Auth là nguồn sự thật duy nhất.
        bool? activated = null;
        if (_authIdentityClient is not null)
        {
            try
            {
                // Kiểm tra người dùng đã kích hoạt hay chưa. Nếu chưa kích hoạt thì có thể xóa vĩnh viễn, nếu đã kích hoạt thì không xóa.
                activated = await _authIdentityClient.IsActivatedAsync(userId, cancellationToken);
            }
            catch (Exception ex)
            {
                // Không suy ra "chưa kích hoạt" từ một lượt tra cứu thất bại: hậu quả là xóa vĩnh viễn.
                _logger.LogWarning(ex, "Không xác định được trạng thái kích hoạt của {UserId}; giữ lại tài khoản.", userId);
            }
        }

        if (activated == true)
        {
            return Result<CancelInvitationResultDto>.Failure(
                "Tài khoản đã kích hoạt, không thể hủy lời mời. Vui lòng sử dụng quy trình thôi việc/vô hiệu hóa nhân sự (Offboard).");
        }

        // Các FK dưới đây là RESTRICT/NO ACTION: còn tham chiếu thì CSDL từ chối DELETE (lỗi 1451)
        // và handler không bắt exception → HTTP 500. Tài khoản đã để lại bản ghi cũng không còn là
        // "gửi nhầm cho người ngoài" nữa, nên đi nhánh gỡ liên kết để giữ nguyên dữ liệu.
        // Bổ sung kiểm tra DriveOwnerId trên Folders và FileEntries (kèm IgnoreQueryFilters) để tuyệt đối
        // không xóa nhầm tài khoản đang giữ file bàn giao.
        var hasRetainedRecords =
            await _context.Folders.IgnoreQueryFilters().AnyAsync(x => x.OwnerId == userId || ((x.DriveKind == DriveKind.Personal || x.DriveKind == DriveKind.DepartmentShared) && x.DriveOwnerId == userId), cancellationToken)
            || await _context.FileEntries.IgnoreQueryFilters().AnyAsync(x => x.OwnerId == userId || ((x.DriveKind == DriveKind.Personal || x.DriveKind == DriveKind.DepartmentShared) && x.DriveOwnerId == userId), cancellationToken)
            || await _context.QuotaAllocations.AnyAsync(x => x.OwnerId == userId, cancellationToken)
            || await _context.QuotaHistories.AnyAsync(x => x.AccountId == userId, cancellationToken)
            || await _context.QuotaGrants.AnyAsync(x => x.AccountId == userId, cancellationToken)
            || await _context.QuotaRequests.AnyAsync(
                x => x.RequesterId == userId || x.ApproverId == userId || x.DecidedByUserId == userId, cancellationToken)
            || await _context.QuotaReservations.AnyAsync(x => x.UserId == userId, cancellationToken)
            || await _context.FileUploadSessions.AnyAsync(x => x.UserId == userId, cancellationToken)
            || await _context.Notifications.AnyAsync(x => x.RecipientUserId == userId, cancellationToken)
            || await _context.TeamMembers.AnyAsync(x => x.UserId == userId, cancellationToken)
            || await _context.DelegationAssignments.AnyAsync(
                x => x.DelegatorUserId == userId || x.TargetUserId == userId, cancellationToken)
            || await _context.AuditLogs.AnyAsync(x => x.UserId == userId, cancellationToken)
            || await _context.Users.AnyAsync(x => x.CreatedByUserId == userId, cancellationToken);

        // Chưa hỏi được Auth thì coi như không biết, và không biết thì không xóa.
        var neverActivatedConfirmed = _authIdentityClient is null || activated == false;

        bool isAccidentalExternalUser = !targetUser.EmailConfirmed && targetUser.LastLoginAt == null
            && !hasRetainedRecords && neverActivatedConfirmed;
        string cleanupAction;
        string message;

        // Bug-fix: bump AuthorizationVersion + deactivate on Auth via coordinator (EARS-18+)
        targetUser.AuthorizationVersion = checked(targetUser.AuthorizationVersion + 1);
        targetUser.IsActive = false;

        long returnedQuotaBytes = 0;

        if (isAccidentalExternalUser)
        {
            cleanupAction = "HARD_DELETED";
            message = $"Đã hủy lời mời và xóa sạch tài khoản {userEmail} khỏi hệ thống.";

            // Enqueue Auth deactivation before deleting DMS record
            await _identitySync.EnqueueProvisionAsync(targetUser, cancellationToken);

            var userRoles = await _context.UserRoles
                .Where(ur => ur.UserId == targetUser.Id)
                .ToListAsync(cancellationToken);
            _context.UserRoles.RemoveRange(userRoles);

            var quotas = await _context.UserStorageQuotas
                .Where(q => q.UserId == targetUser.Id)
                .ToListAsync(cancellationToken);
            _context.UserStorageQuotas.RemoveRange(quotas);

            var folderMappings = await _context.ExternalFolders
                .Where(f => f.NodeId == targetUser.Id)
                .ToListAsync(cancellationToken);
            _context.ExternalFolders.RemoveRange(folderMappings);

            _context.Users.Remove(targetUser);
        }
        else
        {
            cleanupAction = "UNLINKED_FORMER_EMPLOYEE";
            message = $"Đã hủy lời mời và gỡ liên kết tổ chức/phòng ban của nhân sự {userEmail}.";

            // Bug-fix EARS-17.3: Thu hồi quota chưa dùng trước khi gỡ liên kết
            var deptId = targetUser.DepartmentId;
            if (deptId.HasValue && _quotaAllocationService is not null)
            {
                try
                {
                    var reclamation = await _quotaAllocationService.ReclaimEmployeeAsync(targetUser.Id, deptId.Value, cancellationToken);
                    returnedQuotaBytes = reclamation.ReturnedQuotaBytes;
                }
                catch (BusinessRuleException ex)
                {
                    _logger.LogWarning(ex, "Quota reclamation skipped for {UserId} during cancel-invitation.", targetUser.Id);
                }
            }

            // Vô hiệu hóa tài khoản 
            await _identitySync.EnqueueProvisionAsync(targetUser, cancellationToken);

            targetUser.TenantId = null;
            targetUser.DepartmentId = null;
        }

        // 5. EARS-18: Ghi AuditLog
        var auditLog = new AuditLog
        {
            Id = Guid.NewGuid(),
            TenantId = tenantId,
            UserId = _currentUserService.UserId,
            Action = "CANCEL_INVITATION",
            EntityName = "User",
            EntityId = userId,
            Details = $"Hủy lời mời người dùng {userEmail} (Phương thức dọn dẹp: {cleanupAction}). Quota hoàn trả: {returnedQuotaBytes} bytes.",
            CreatedAt = DateTime.UtcNow
        };
        await _context.AuditLogs.AddAsync(auditLog, cancellationToken);

        // 6. Commit DMS + Auth deactivation through coordinator
        // 
        var initiatedBy = _currentUserService.UserId ?? Guid.Empty;
        if (_coordinator is not null && initiatedBy != Guid.Empty)
        {
            var scopeKey = tenantId.HasValue ? $"tenant:{tenantId}" : "global";
            var hashKey = ComputeHash256($"cancel-invitation:{userId:N}:{authVersion + 1}");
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

        return Result<CancelInvitationResultDto>.Success(new CancelInvitationResultDto(
            userId,
            userEmail,
            cleanupAction,
            message
        ));
    }

    private static string ComputeHash256(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
