using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography;
using System.Text;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.ReplacePendingTenantAdmin;

public sealed class ReplacePendingTenantAdminCommandHandler : IRequestHandler<ReplacePendingTenantAdminCommand, Result<ReplacePendingTenantAdminResultDto>>
{
    private static readonly TimeSpan ActivationEmailBudget = TimeSpan.FromSeconds(5);

    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IEmailService _emailService;
    private readonly IInvitationIssuer _invitationIssuer;
    private readonly IAuthorizationMutationCoordinator? _coordinator;
    private readonly ILogger<ReplacePendingTenantAdminCommandHandler> _logger;

    public ReplacePendingTenantAdminCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IEmailService emailService,
        IInvitationIssuer invitationIssuer,
        ILogger<ReplacePendingTenantAdminCommandHandler> logger,
        IAuthorizationMutationCoordinator? coordinator = null)
    {
        _context = context;
        _currentUserService = currentUserService;
        _emailService = emailService;
        _invitationIssuer = invitationIssuer;
        _logger = logger;
        _coordinator = coordinator;
    }

    public async Task<Result<ReplacePendingTenantAdminResultDto>> Handle(ReplacePendingTenantAdminCommand request, CancellationToken cancellationToken)
    {
        // 1. Kiểm tra thẩm quyền SystemAdmin
        if (!string.Equals(_currentUserService.Role, "SystemAdmin", StringComparison.OrdinalIgnoreCase))
        {
            return Result<ReplacePendingTenantAdminResultDto>.Failure(
                "Chỉ Quản trị viên Toàn hệ thống (SystemAdmin) mới có quyền thay thế Quản trị viên Doanh nghiệp đang chờ kích hoạt.");
        }

        // 2. Tra cứu Tenant
        var tenant = await _context.Tenants
            .Include(t => t.Users)
                .ThenInclude(u => u.UserRoles)
                    .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(t => t.Id == request.TenantId, cancellationToken);

        if (tenant == null)
        {
            return Result<ReplacePendingTenantAdminResultDto>.Failure(
                "Không tìm thấy tổ chức với ID đã cung cấp.");
        }

        // 3. Kiểm tra xem Tenant có Quản trị viên đang hoạt động bình thường không
        var hasActiveAdmin = tenant.Users.Any(u =>
            u.IsActive && u.EmailConfirmed &&
            u.UserRoles.Any(r => string.Equals(r.Role.Name, "TenantAdmin", StringComparison.OrdinalIgnoreCase)));

        if (hasActiveAdmin)
        {
            return Result<ReplacePendingTenantAdminResultDto>.Failure(
                "Tổ chức này hiện đã có Quản trị viên đang hoạt động bình thường. Vui lòng thực hiện vô hiệu hóa (Offboard) trước nếu muốn thay thế.");
        }

        // 4. Tìm Quản trị viên đang chờ kích hoạt
        var pendingAdmin = tenant.Users.FirstOrDefault(u =>
            !u.EmailConfirmed &&
            u.UserRoles.Any(r => string.Equals(r.Role.Name, "TenantAdmin", StringComparison.OrdinalIgnoreCase)));

        if (pendingAdmin == null)
        {
            return Result<ReplacePendingTenantAdminResultDto>.Failure(
                "Không tìm thấy Quản trị viên nào đang chờ kích hoạt để thay thế. Vui lòng sử dụng tính năng Mời Quản trị viên mới.");
        }

        // 5. Kiểm tra email mới
        var normalizedEmail = request.Email.Trim().ToLowerInvariant();
        var existingActiveUser = await _context.Users
            .AnyAsync(u => u.Email.ToLower() == normalizedEmail && u.IsActive && u.Id != pendingAdmin.Id, cancellationToken);

        if (existingActiveUser)
        {
            return Result<ReplacePendingTenantAdminResultDto>.Failure(
                $"Email '{request.Email}' đã được sử dụng bởi một tài khoản đang hoạt động trong hệ thống. Vui lòng sử dụng email khác.");
        }

        var tenantAdminRole = await _context.Roles
            .FirstOrDefaultAsync(r => r.Name == "TenantAdmin", cancellationToken)
            ?? throw new InvalidOperationException("Vai trò TenantAdmin không tồn tại trong hệ thống.");

        // 6. Dọn dẹp hoặc gỡ liên kết tài khoản pending cũ (an toàn trước mọi FK RESTRICT của MySQL)
        var oldAdminEmail = pendingAdmin.Email;
        var oldAdminId = pendingAdmin.Id;

        var oldQuotas = await _context.UserStorageQuotas
            .Where(q => q.UserId == oldAdminId)
            .ToListAsync(cancellationToken);
        if (oldQuotas.Count > 0)
        {
            _context.UserStorageQuotas.RemoveRange(oldQuotas);
        }

        var oldRoles = await _context.UserRoles
            .Where(ur => ur.UserId == oldAdminId)
            .ToListAsync(cancellationToken);
        foreach (var r in oldRoles)
        {
            pendingAdmin.UserRoles.Remove(r);
            _context.UserRoles.Remove(r);
        }

        var hasRetainedRecords =
            await _context.Folders.IgnoreQueryFilters().AnyAsync(x => x.OwnerId == oldAdminId, cancellationToken)
            || await _context.FileEntries.IgnoreQueryFilters().AnyAsync(x => x.OwnerId == oldAdminId, cancellationToken)
            || await _context.QuotaAllocations.AnyAsync(x => x.OwnerId == oldAdminId, cancellationToken)
            || await _context.QuotaHistories.AnyAsync(x => x.AccountId == oldAdminId, cancellationToken)
            || await _context.QuotaGrants.AnyAsync(x => x.AccountId == oldAdminId, cancellationToken)
            || await _context.QuotaRequests.AnyAsync(
                x => x.RequesterId == oldAdminId || x.ApproverId == oldAdminId || x.DecidedByUserId == oldAdminId, cancellationToken)
            || await _context.QuotaReservations.AnyAsync(x => x.UserId == oldAdminId, cancellationToken)
            || await _context.FileUploadSessions.AnyAsync(x => x.UserId == oldAdminId, cancellationToken)
            || await _context.Notifications.AnyAsync(x => x.RecipientUserId == oldAdminId, cancellationToken)
            || await _context.TeamMembers.AnyAsync(x => x.UserId == oldAdminId, cancellationToken)
            || await _context.DelegationAssignments.AnyAsync(
                x => x.DelegatorUserId == oldAdminId || x.TargetUserId == oldAdminId, cancellationToken)
            || await _context.AuditLogs.AnyAsync(x => x.UserId == oldAdminId, cancellationToken)
            || await _context.Users.AnyAsync(x => x.CreatedByUserId == oldAdminId, cancellationToken);

        if (hasRetainedRecords)
        {
            pendingAdmin.IsActive = false;
            pendingAdmin.TenantId = null;
            pendingAdmin.DepartmentId = null;
            pendingAdmin.AuthorizationVersion++;
        }
        else
        {
            var folderMappings = await _context.ExternalFolders
                .Where(f => f.NodeId == oldAdminId)
                .ToListAsync(cancellationToken);
            if (folderMappings.Count > 0)
            {
                _context.ExternalFolders.RemoveRange(folderMappings);
            }

            _context.Users.Remove(pendingAdmin);
        }

        // 7. Khởi tạo tài khoản Quản trị viên mới
        var newAdminUser = new User(
            tenantId: tenant.Id,
            departmentId: null,
            email: normalizedEmail,
            firstName: request.FirstName.Trim(),
            lastName: request.LastName.Trim(),
            phoneNumber: request.PhoneNumber?.Trim()
        )
        {
            IsActive = true,
            EmailConfirmed = false,
            CreatedByUserId = _currentUserService.UserId
        };

        newAdminUser.UserRoles.Add(new UserRole(Guid.NewGuid(), newAdminUser.Id, tenantAdminRole.Id));
        await _context.Users.AddAsync(newAdminUser, cancellationToken);

        var tokenValue = await _invitationIssuer.IssueAsync(newAdminUser, "TenantAdminInvitation", TimeSpan.FromHours(48), cancellationToken);
        var expiresAt = DateTime.UtcNow.AddHours(48);

        // 8. Ghi Audit Log
        var auditLog = new AuditLog
        {
            Id = Guid.NewGuid(),
            TenantId = tenant.Id,
            UserId = _currentUserService.UserId,
            Action = "REPLACE_PENDING_TENANT_ADMIN",
            EntityName = "Tenant",
            EntityId = tenant.Id,
            Details = $"Thay thế Quản trị viên chờ kích hoạt cũ ({oldAdminEmail}, Id: {oldAdminId}) bằng tài khoản mới ({normalizedEmail}, Họ tên: {newAdminUser.FullName}). Thời hạn kích hoạt: 48 giờ. Ghi chú: {request.Note ?? "N/A"}",
            CreatedAt = DateTime.UtcNow
        };
        await _context.AuditLogs.AddAsync(auditLog, cancellationToken);

        // 9. Commit Database Transaction & Sync Scope to Redis
        if (_coordinator != null)
        {
            var initiatedBy = _currentUserService.UserId ?? Guid.Empty;
            var scopeKey = $"tenant:{tenant.Id}";
            var hashKey = ComputeHash256($"replace-tenant-admin:{newAdminUser.Id:N}:{newAdminUser.AuthorizationVersion}");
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

        // 10. Gửi Gmail bất đồng bộ ngoài transaction
        try
        {
            using var emailBudget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            emailBudget.CancelAfter(ActivationEmailBudget);

            await _emailService.SendTenantAdminInvitationAsync(
                toEmail: newAdminUser.Email,
                recipientName: newAdminUser.FullName,
                tenantName: tenant.Name,
                token: tokenValue,
                cancellationToken: emailBudget.Token);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Không thể gửi email kích hoạt tới {Email}. SystemAdmin có thể bấm nút 'Gửi lại lời mời' sau.", newAdminUser.Email);
        }

        return Result<ReplacePendingTenantAdminResultDto>.Success(new ReplacePendingTenantAdminResultDto(
            tenant.Id,
            tenant.Code,
            newAdminUser.Id,
            newAdminUser.Email,
            newAdminUser.FullName,
            "InvitationSent",
            expiresAt,
            $"Đã thay thế Quản trị viên chờ kích hoạt cũ ({oldAdminEmail}) thành công. Thư kích hoạt có thời hạn 48 giờ đã được gửi tới '{newAdminUser.Email}'."
        ));
    }

    private static string ComputeHash256(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}
