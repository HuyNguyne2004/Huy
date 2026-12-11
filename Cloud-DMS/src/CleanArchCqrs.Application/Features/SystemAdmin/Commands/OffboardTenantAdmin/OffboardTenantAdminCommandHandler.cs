using System.Security.Cryptography;
using System.Text;
using CleanArchCqrs.Application.Common.Authorization;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Common.Services;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Domain.Entities;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Data;

namespace CleanArchCqrs.Application.Features.SystemAdmin.Commands.OffboardTenantAdmin;

/// <summary>
/// Command Handler thực thi quy trình vô hiệu hóa Quản trị viên Doanh nghiệp (TenantAdmin)
/// và điều phối chuyển giao quyền quản trị trực tiếp (v2.0.0):
/// Mời Quản trị viên mới qua Email kích hoạt hoặc tái bổ nhiệm từ tài khoản unassigned (bắt buộc người kế nhiệm).
/// Tuyệt đối không còn kịch bản tiếp quản lâm thời.
/// 
/// ĐẶC TÍNH KIẾN TRÚC BẮT BUỘC (Zero File Transfer By Design):
/// TenantAdmin không sở hữu file hay thư mục cá nhân. Tuyệt đối KHÔNG di dời file/folder của các phòng ban
/// hay tạo thư mục bàn giao giả; 100% tài sản số và Quota phòng ban được bảo toàn nguyên vẹn.
/// </summary>
public class OffboardTenantAdminCommandHandler : IRequestHandler<OffboardTenantAdminCommand, Result<OffboardTenantAdminResultDto>>
{
    private static readonly TimeSpan ActivationEmailBudget = TimeSpan.FromSeconds(4);

    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly IEmailService _emailService;
    private readonly IDataHandoverEngine _dataHandoverEngine;
    private readonly IPendingQuotaRequestCanceller _pendingCanceller;
    private readonly IDateTimeProvider _dateTimeProvider;
    private readonly ILogger<OffboardTenantAdminCommandHandler> _logger;
    private readonly IInvitationIssuer _invitationIssuer;
    private readonly IAuthorizationMutationCoordinator? _coordinator;

    public OffboardTenantAdminCommandHandler(
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        IEmailService emailService,
        IDataHandoverEngine dataHandoverEngine,
        IPendingQuotaRequestCanceller pendingCanceller,
        IDateTimeProvider dateTimeProvider,
        ILogger<OffboardTenantAdminCommandHandler> logger,
        IInvitationIssuer? invitationIssuer = null,
        IAuthorizationMutationCoordinator? coordinator = null)
    {
        _context = context;
        _currentUserService = currentUserService;
        _emailService = emailService;
        _dataHandoverEngine = dataHandoverEngine;
        _pendingCanceller = pendingCanceller;
        _dateTimeProvider = dateTimeProvider;
        _logger = logger;
        _invitationIssuer = invitationIssuer ?? new NoOpInvitationIssuer();
        _coordinator = coordinator;
    }

    public async Task<Result<OffboardTenantAdminResultDto>> Handle(
        OffboardTenantAdminCommand request,
        CancellationToken cancellationToken)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(8));
        var ct = deadline.Token;
        var scenario = request.ResolvedScenario;

        var currentUserId = _currentUserService.UserId;

        // 1. Kiểm tra an toàn: Không cho phép tự vô hiệu hóa chính mình (EARS-17)
        if (currentUserId.HasValue && currentUserId.Value == request.TenantAdminId)
        {
            return Result<OffboardTenantAdminResultDto>.Failure("Không thể tự vô hiệu hóa tài khoản của chính mình.");
        }

        // 2. Kiểm tra tồn tại của Tenant
        var tenant = await _context.Tenants.FirstOrDefaultAsync(t => t.Id == request.TenantId, ct);
        if (tenant == null)
        {
            return Result<OffboardTenantAdminResultDto>.Failure("Tổ chức không tồn tại.");
        }

        // 3. Kiểm tra Quản trị viên cũ (OldAdmin)
        if (request.TenantAdminId == Guid.Empty)
        {
            return Result<OffboardTenantAdminResultDto>.Failure("Mã định danh Quản trị viên cần vô hiệu hóa không được để trống.");
        }

        var oldAdmin = await _context.Users
            .Include(u => u.UserRoles)
                .ThenInclude(ur => ur.Role)
            .FirstOrDefaultAsync(u => u.Id == request.TenantAdminId, ct);

        if (oldAdmin == null)
        {
            return Result<OffboardTenantAdminResultDto>.Failure("Quản trị viên cần vô hiệu hóa không tồn tại.");
        }

        // Kiểm tra IDOR: OldAdmin phải thuộc đúng TenantId được chỉ định (EARS-14)
        if (oldAdmin.TenantId != request.TenantId)
        {
            return Result<OffboardTenantAdminResultDto>.Failure("Quản trị viên không thuộc tổ chức được chỉ định.");
        }

        // Kiểm tra trạng thái hoạt động: Không offboard người đã bị vô hiệu hóa (EARS-15)
        if (!oldAdmin.IsActive)
        {
            return Result<OffboardTenantAdminResultDto>.Failure("Quản trị viên này đã bị vô hiệu hóa trước đó.");
        }

        // Xác minh vai trò TenantAdmin
        bool isTenantAdmin = oldAdmin.UserRoles.Any(ur => ur.Role != null && ur.Role.Name == "TenantAdmin");
        if (!isTenantAdmin)
        {
            return Result<OffboardTenantAdminResultDto>.Failure("Người dùng được chọn không sở hữu vai trò Quản trị viên Doanh nghiệp (TenantAdmin).");
        }

        // 4. Kiểm tra trước cho Kịch bản 2 (InviteNewTenantAdmin)
        User? candidateReassignUser = null;
        if (scenario == TenantAdminOffboardScenario.InviteNewTenantAdmin)
        {
            if (request.ReassignedUserId.HasValue && request.ReassignedUserId.Value != Guid.Empty)
            {
                candidateReassignUser = await _context.Users
                    .Include(u => u.UserRoles)
                        .ThenInclude(ur => ur.Role)
                    .FirstOrDefaultAsync(u => u.Id == request.ReassignedUserId.Value, ct);

                if (candidateReassignUser == null)
                {
                    return Result<OffboardTenantAdminResultDto>.Failure("Tài khoản được chỉ định tái bổ nhiệm không tồn tại.");
                }

                if (candidateReassignUser.TenantId.HasValue && candidateReassignUser.TenantId.Value != request.TenantId)
                {
                    return Result<OffboardTenantAdminResultDto>.Failure("Tài khoản được chỉ định tái bổ nhiệm hiện đang thuộc về một tổ chức khác.");
                }
            }
            else if (string.IsNullOrWhiteSpace(request.NewAdminEmail))
            {
                return Result<OffboardTenantAdminResultDto>.Failure("Thông tin Quản trị viên kế nhiệm không được để trống (cần chỉ định tài khoản hoặc nhập email mời).");
            }
            else
            {
                // Mời mới qua email: kiểm tra tính duy nhất của Email trên toàn hệ thống (EARS-16)
                var emailNormalized = request.NewAdminEmail.Trim().ToLowerInvariant();
                var emailExists = await _context.Users.AnyAsync(u => u.Email.ToLower() == emailNormalized, ct);
                if (emailExists)
                {
                    return Result<OffboardTenantAdminResultDto>.Failure($"Email '{request.NewAdminEmail}' đã được đăng ký trong hệ thống.");
                }
            }
        }

        // 5. Thực thi nghiệp vụ trong Atomic Database Transaction với ExecutionStrategy (EARS-21, EARS-22)
        var strategy = _context.Database.CreateExecutionStrategy();

        string? invitationTokenString = null;
        DateTime? invitationExpiresAt = null;
        Guid? newAdminId = null;
        string? newAdminEmailToSend = null;
        string? newAdminNameToSend = null;
        var completedAt = _dateTimeProvider.UtcNow;

        await strategy.ExecuteAsync(async () =>
        {
            await using var transaction = await _context.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);

            // BƯỚC 1: Thu hồi quyền tức thì qua DataHandoverEngine (Zero-Day Revocation - EARS-05, EARS-06)
            await _dataHandoverEngine.RevokeUserAccessAsync(oldAdmin.Id, ct, autoSaveChanges: false);

            // BƯỚC 2: Tách hồ sơ OldAdmin (Bảo tồn danh tính 100% không đổi email - EARS-05, EARS-11)
            oldAdmin.IsActive = false;
            oldAdmin.TenantId = null;
            oldAdmin.DepartmentId = null;

            // Thu hồi vai trò TenantAdmin khỏi UserRoles
            var tenantAdminRoleEntity = oldAdmin.UserRoles.FirstOrDefault(ur => ur.Role != null && ur.Role.Name == "TenantAdmin");
            if (tenantAdminRoleEntity != null)
            {
                _context.UserRoles.Remove(tenantAdminRoleEntity);
            }

            // BƯỚC 3: Hủy các yêu cầu Quota đang treo của OldAdmin (EARS-07)
            await _pendingCanceller.CancelPendingForRequesterAsync(
                oldAdmin.Id, 
                PendingQuotaCancelReasons.AccountLocked, 
                currentUserId, 
                ct);

            // BƯỚC 4: Zero File Transfer By Design (EARS-08)
            // Tuyệt đối KHÔNG thay đổi OwnerId của FileEntry, không sinh thư mục handover ảo.

            // BƯỚC 5: Xử lý kế nhiệm Quản trị viên mới (InviteNewTenantAdmin)
            var tenantAdminRole = await _context.Roles.FirstOrDefaultAsync(r => r.Name == "TenantAdmin", ct)
                ?? throw new InvalidOperationException("Vai trò TenantAdmin không tồn tại trong hệ thống.");

            if (candidateReassignUser != null)
            {
                // Tái bổ nhiệm tài khoản unassigned — admin có sẵn
                candidateReassignUser.TenantId = tenant.Id;
                candidateReassignUser.DepartmentId = null;
                candidateReassignUser.IsActive = true;
                candidateReassignUser.AuthorizationVersion++;

                if (!candidateReassignUser.UserRoles.Any(ur => ur.RoleId == tenantAdminRole.Id))
                {
                    var newUr = new UserRole(Guid.NewGuid(), candidateReassignUser.Id, tenantAdminRole.Id);
                    await _context.UserRoles.AddAsync(newUr, ct);
                }
                newAdminId = candidateReassignUser.Id;
            }
            else
            {
                // Khởi tạo tài khoản pending và sinh Token kích hoạt 48h (EARS-11)
                var newUser = new User(
                    tenantId: tenant.Id,
                    departmentId: null,
                    email: request.NewAdminEmail!.Trim().ToLowerInvariant(),
                    firstName: request.NewAdminFirstName!.Trim(),
                    lastName: request.NewAdminLastName!.Trim(),
                    phoneNumber: request.NewAdminPhoneNumber?.Trim()
                )
                {
                    IsActive = true,
                    EmailConfirmed = false,
                    CreatedByUserId = currentUserId
                };

                newUser.UserRoles.Add(new UserRole(Guid.NewGuid(), newUser.Id, tenantAdminRole.Id));
                await _context.Users.AddAsync(newUser, ct);

                invitationTokenString = await _invitationIssuer.IssueAsync(newUser, "TenantAdminInvitation", TimeSpan.FromHours(48), ct);

                newAdminId = newUser.Id;
                newAdminEmailToSend = newUser.Email;
                newAdminNameToSend = newUser.FullName;
                invitationExpiresAt = completedAt.AddHours(48);
            }

            // BƯỚC 6: Ghi Audit Log truy vết (EARS-12, EARS-20)
            var auditLog = new AuditLog
            {
                Id = Guid.NewGuid(),
                TenantId = tenant.Id,
                UserId = currentUserId,
                Action = "OFFBOARD_TENANT_ADMIN",
                EntityName = "Tenant",
                EntityId = tenant.Id,
                Details = $"Vô hiệu hóa Quản trị viên Doanh nghiệp '{oldAdmin.FullName}' ({oldAdmin.Email}). Kịch bản: {scenario}. " +
                          $"Zero File Transfer: Áp dụng (Tệp tin và Quota được bảo toàn nguyên vẹn). " +
                          $"Admin mới/gán: {newAdminId?.ToString() ?? "N/A"}. " +
                          $"Lý do: {request.Reason ?? "N/A"}",
                CreatedAt = completedAt
            };
            _context.AuditLogs.Add(auditLog);

            await _context.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
        });

        // Đồng bộ Scope Tenant lên Redis
        if (_coordinator != null)
        {
            var tenantScopeKey = $"tenant:{tenant.Id}";
            var tenantHashKey = ComputeHash256($"offboard-tenant-admin:{tenant.Id:N}:{oldAdmin.AuthorizationVersion}:{newAdminId?.ToString("N") ?? ""}");
            await _coordinator.ExecuteAsync(
                new MutationRequest(tenantScopeKey, tenantHashKey, tenantHashKey),
                _currentUserService.UserId ?? Guid.Empty,
                _ => Task.CompletedTask,
                cancellationToken);
        }

        // 6. Gửi Email kích hoạt sau khi transaction commit thành công (Post-commit - EARS-11)
        if (!string.IsNullOrWhiteSpace(invitationTokenString) && !string.IsNullOrWhiteSpace(newAdminEmailToSend))
        {
            try
            {
                using var emailBudget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                emailBudget.CancelAfter(ActivationEmailBudget);

                await _emailService.SendTenantAdminInvitationAsync(
                    toEmail: newAdminEmailToSend,
                    recipientName: newAdminNameToSend ?? "Quản trị viên",
                    tenantName: tenant.Name,
                    token: invitationTokenString,
                    cancellationToken: emailBudget.Token);
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Không thể gửi email kích hoạt tới {Email} sau khi offboard TenantAdmin", newAdminEmailToSend);
            }
        }

        string resultMessage = candidateReassignUser != null
            ? $"Đã vô hiệu hóa Quản trị viên '{oldAdmin.FullName}' và tái bổ nhiệm thành công '{candidateReassignUser.FullName}' làm Quản trị viên mới."
            : $"Đã vô hiệu hóa Quản trị viên '{oldAdmin.FullName}' và gửi email mời kích hoạt tới '{newAdminEmailToSend}'.";

        var resultDto = new OffboardTenantAdminResultDto(
            TenantId: tenant.Id,
            OffboardedAdminId: oldAdmin.Id,
            Scenario: scenario,
            NewTenantAdminId: newAdminId,
            InvitationTokenExpiresAt: invitationExpiresAt,
            CompletedAt: completedAt,
            Message: resultMessage
        );

        return Result<OffboardTenantAdminResultDto>.Success(resultDto);
    }

    private static string ComputeHash256(string input)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }
}

