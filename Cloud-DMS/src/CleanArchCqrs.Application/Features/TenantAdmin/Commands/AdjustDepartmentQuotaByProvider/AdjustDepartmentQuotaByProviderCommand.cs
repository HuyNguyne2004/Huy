using System.Data;
using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Departments.Services;
using CleanArchCqrs.Application.Features.Quota.Allocation;
using CleanArchCqrs.Application.Features.Quota.Locking;
using CleanArchCqrs.Application.Features.Quota.Services;
using CleanArchCqrs.Application.Features.TenantAdmin.DTOs;
using CleanArchCqrs.Application.Features.TenantAdmin.Queries.GetDepartmentQuotaAllocations;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using static CleanArchCqrs.Application.Common.Utils.ByteFormatter;

namespace CleanArchCqrs.Application.Features.TenantAdmin.Commands.AdjustDepartmentQuotaByProvider;

/// <summary>
/// Một item trong yêu cầu điều chỉnh hạn mức theo provider.
/// </summary>
public sealed record ProviderQuotaTarget(
    Guid StorageProviderId,
    long ExpectedGrantedBytes,
    long TargetBytes);

/// <summary>
/// Đặt hạn mức đích cho phòng ban trên từng StorageProvider (additive, không thay thế endpoint cũ).
/// </summary>
public sealed record AdjustDepartmentQuotaByProviderCommand(
    Guid TenantId,
    Guid DepartmentId,
    IReadOnlyList<ProviderQuotaTarget> Items
) : IRequest<Result<DepartmentQuotaAllocationsDto>>;

public sealed class AdjustDepartmentQuotaByProviderCommandHandler
    : IRequestHandler<AdjustDepartmentQuotaByProviderCommand, Result<DepartmentQuotaAllocationsDto>>
{
    private readonly IApplicationDbContext          _context;
    private readonly ICurrentUserService            _currentUserService;
    private readonly IQuotaAllocationService        _quotaAllocationService;
    private readonly IQuotaLockMonitor              _lockMonitor;
    private readonly ISender                        _sender;
    private readonly IAccountFolderProvisioningService? _folderProvisioning;
    private readonly IQuotaAdjustmentNotifier?      _adjustmentNotifier;

    public AdjustDepartmentQuotaByProviderCommandHandler(
        IApplicationDbContext          context,
        ICurrentUserService            currentUserService,
        IQuotaAllocationService        quotaAllocationService,
        IQuotaLockMonitor              lockMonitor,
        ISender                        sender,
        IAccountFolderProvisioningService? folderProvisioning  = null,
        IQuotaAdjustmentNotifier?      adjustmentNotifier      = null)
    {
        _context                = context;
        _currentUserService     = currentUserService;
        _quotaAllocationService = quotaAllocationService;
        _lockMonitor            = lockMonitor;
        _sender                 = sender;
        _folderProvisioning     = folderProvisioning;
        _adjustmentNotifier     = adjustmentNotifier;
    }

    public async Task<Result<DepartmentQuotaAllocationsDto>> Handle(
        AdjustDepartmentQuotaByProviderCommand request,
        CancellationToken cancellationToken)
    {
        // ── Kiểm tra quyền: chỉ TenantAdmin (không có nhánh SystemAdmin — SPEC §2, EARS-DQP-20) ──
        if (_currentUserService.Role != "TenantAdmin")
            return Result<DepartmentQuotaAllocationsDto>.Failure(
                "Bạn không có quyền điều chỉnh hạn mức phòng ban của tổ chức này.");

        var callerTenantId = _currentUserService.TenantId;
        if (!callerTenantId.HasValue && _currentUserService.UserId.HasValue)
        {
            callerTenantId = await _context.Users
                .Where(u => u.Id == _currentUserService.UserId.Value)
                .Select(u => u.TenantId)
                .FirstOrDefaultAsync(cancellationToken);
        }

        if (!callerTenantId.HasValue || callerTenantId.Value != request.TenantId)
            return Result<DepartmentQuotaAllocationsDto>.Failure(
                "Bạn không có quyền điều chỉnh hạn mức phòng ban của tổ chức này.");

        // ── Validation input (EARS-DQP-22) ──
        if (!request.Items.Any())
            return Result<DepartmentQuotaAllocationsDto>.Failure("Danh sách điều chỉnh không hợp lệ.");

        if (request.Items.Count > 50)
            return Result<DepartmentQuotaAllocationsDto>.Failure("Danh sách điều chỉnh không hợp lệ.");

        if (request.Items.GroupBy(i => i.StorageProviderId).Any(g => g.Count() > 1))
            return Result<DepartmentQuotaAllocationsDto>.Failure("Danh sách điều chỉnh không hợp lệ.");

        if (request.Items.Any(i => i.TargetBytes < 0 || i.ExpectedGrantedBytes < 0))
            return Result<DepartmentQuotaAllocationsDto>.Failure("Danh sách điều chỉnh không hợp lệ.");

        // ── Main transaction ──
        long capturedOldTotal   = 0;
        long capturedNewTotal   = 0;
        string capturedDeptName = string.Empty;

        var strategy = _context.Database.CreateExecutionStrategy();
        var result = await strategy.ExecuteAsync(async () =>
        {
            await using var tx = await _context.Database.BeginTransactionAsync(
                IsolationLevel.Serializable, cancellationToken);

            try
            {
                // Load phòng ban (EARS-DQP-21)
                var department = await _context.Departments
                    .FirstOrDefaultAsync(
                        d => d.Id == request.DepartmentId && d.TenantId == request.TenantId,
                        cancellationToken);

                if (department is null)
                {
                    await tx.RollbackAsync(cancellationToken);
                    return Result<DepartmentQuotaAllocationsDto>.Failure(
                        "Không tìm thấy Phòng ban tương ứng trong tổ chức.");
                }

                capturedDeptName = department.Name;

                // Load snapshot dòng phòng ban + tenant theo tập provider cần xử lý
                var providerIds = request.Items.Select(i => i.StorageProviderId).ToHashSet();

                var deptRows = await _context.QuotaAllocations
                    .Where(a => a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == request.DepartmentId)
                    .ToListAsync(cancellationToken);

                var tenantRows = await _context.QuotaAllocations
                    .Where(a => a.OwnerKind == QuotaOwnerKind.Tenant && a.OwnerId == request.TenantId
                             && providerIds.Contains(a.StorageProviderId))
                    .ToListAsync(cancellationToken);

                // Load tên provider để dùng trong thông báo lỗi
                var providers = await _context.StorageProviders
                    .AsNoTracking()
                    .Where(p => providerIds.Contains(p.Id))
                    .Select(p => new { p.Id, p.Name })
                    .ToListAsync(cancellationToken);
                var providerNameMap = providers.ToDictionary(p => p.Id, p => p.Name);

                capturedOldTotal = deptRows.Sum(r => r.GrantedBytes);
                var protectedReducible = await _quotaAllocationService.GetReducibleByProviderAsync(
                    QuotaOwnerKind.Department, request.DepartmentId, cancellationToken);

                // ── Kiểm tra từng item trước khi ghi (EARS-DQP-23…26) ──
                foreach (var item in request.Items)
                {
                    var provName = providerNameMap.TryGetValue(item.StorageProviderId, out var n)
                        ? n : item.StorageProviderId.ToString();

                    // EARS-DQP-23: provider không thuộc tenant
                    var tenantRowsForProv = tenantRows
                        .Where(r => r.StorageProviderId == item.StorageProviderId).ToList();
                    var deptRowsForProv = deptRows
                        .Where(r => r.StorageProviderId == item.StorageProviderId).ToList();

                    bool deptHasProv   = deptRowsForProv.Any();
                    bool tenantHasProv = tenantRowsForProv.Any();

                    if (!deptHasProv && !tenantHasProv)
                    {
                        await tx.RollbackAsync(cancellationToken);
                        return Result<DepartmentQuotaAllocationsDto>.Failure(
                            $"Nguồn lưu trữ '{provName}' không thuộc hạn mức của tổ chức.");
                    }

                    long currentGranted = deptRowsForProv.Sum(r => r.GrantedBytes);

                    // EARS-DQP-24: xung đột đồng thời
                    if (currentGranted != item.ExpectedGrantedBytes)
                    {
                        await tx.RollbackAsync(cancellationToken);
                        return Result<DepartmentQuotaAllocationsDto>.Failure(
                            $"Hạn mức phòng ban trên '{provName}' đã thay đổi. Vui lòng tải lại và thử lại.");
                    }

                    long delta = item.TargetBytes - currentGranted;

                    if (delta < 0)
                    {
                        // EARS-DQP-25: vượt phần có thể bớt
                        long reducible = protectedReducible.GetValueOrDefault(item.StorageProviderId);
                        long minTarget = currentGranted - reducible;

                        if (item.TargetBytes < minTarget)
                        {
                            await tx.RollbackAsync(cancellationToken);
                            return Result<DepartmentQuotaAllocationsDto>.Failure(
                                $"Không thể giảm hạn mức trên '{provName}' xuống dưới {FormatBytes(minTarget)} " +
                                $"vì phần này đã được chia cho thành viên/thư mục chung hoặc đã sử dụng. " +
                                $"Hãy thu hồi ở cấp phòng ban trước.");
                        }
                    }
                    else if (delta > 0)
                    {
                        // EARS-DQP-26: tenant không còn đủ trên provider này
                        long tenantFree = tenantRowsForProv.Sum(r =>
                            Math.Max(0L, r.GrantedBytes - r.AllocatedToChildrenBytes));

                        if (delta > tenantFree)
                        {
                            await tx.RollbackAsync(cancellationToken);
                            return Result<DepartmentQuotaAllocationsDto>.Failure(
                                $"Nguồn '{provName}' của tổ chức chỉ còn trống {FormatBytes(tenantFree)}.");
                        }
                    }
                    // delta == 0: bỏ qua (EARS-DQP-13)
                }

                // ── Áp dụng: bớt trước (delta < 0), cấp sau (delta > 0) ──
                var reduceItems = request.Items
                    .Where(i => i.TargetBytes < deptRows
                        .Where(r => r.StorageProviderId == i.StorageProviderId).Sum(r => r.GrantedBytes))
                    .ToList();
                var grantItems  = request.Items
                    .Where(i => i.TargetBytes > deptRows
                        .Where(r => r.StorageProviderId == i.StorageProviderId).Sum(r => r.GrantedBytes))
                    .ToList();

                foreach (var item in reduceItems)
                {
                    long cur   = deptRows.Where(r => r.StorageProviderId == item.StorageProviderId).Sum(r => r.GrantedBytes);
                    long bytes = cur - item.TargetBytes;
                    await _quotaAllocationService.ReduceOnProviderAsync(
                        QuotaOwnerKind.Department, request.DepartmentId, item.StorageProviderId, bytes, cancellationToken);
                }

                foreach (var item in grantItems)
                {
                    long cur   = deptRows.Where(r => r.StorageProviderId == item.StorageProviderId).Sum(r => r.GrantedBytes);
                    long bytes = item.TargetBytes - cur;
                    await _quotaAllocationService.GrantAsync(
                        QuotaOwnerKind.Department, request.DepartmentId, bytes, item.StorageProviderId, cancellationToken);
                }

                // Load lại để tính tổng mới (service chỉ cập nhật tracked entity, không gọi SaveChanges)
                long newTotal = _context.QuotaAllocations.Local
                    .Where(a => a.OwnerKind == QuotaOwnerKind.Department && a.OwnerId == request.DepartmentId)
                    .Sum(a => a.GrantedBytes);
                capturedNewTotal = newTotal;

                // ── AuditLog (EARS-DQP-15) ──
                var details = string.Join(", ", request.Items
                    .Where(i =>
                    {
                        long cur = i.ExpectedGrantedBytes; // snapshot lấy lúc kiểm tra
                        return i.TargetBytes != cur;
                    })
                    .Select(i =>
                    {
                        var pn = providerNameMap.TryGetValue(i.StorageProviderId, out var n) ? n : i.StorageProviderId.ToString();
                        return $"{pn}: {FormatBytes(i.ExpectedGrantedBytes)} → {FormatBytes(i.TargetBytes)}";
                    }));

                _context.AuditLogs.Add(new AuditLog
                {
                    Id           = Guid.NewGuid(),
                    TenantId     = request.TenantId,
                    UserId       = _currentUserService.UserId,
                    Action       = "AdjustDepartmentQuotaByProvider",
                    EntityName   = "Department",
                    EntityId     = request.DepartmentId,
                    DepartmentId = request.DepartmentId,
                    Details      = $"Phòng ban '{department.Name}': tổng {FormatBytes(capturedOldTotal)} → {FormatBytes(newTotal)}. Chi tiết: {details}.",
                    CreatedAt    = DateTime.UtcNow
                });

                // ── QuotaHistory cho trưởng phòng (EARS-DQP-14a) ──
                if (capturedOldTotal != newTotal)
                {
                    var leadIds = await _context.Users
                        .AsNoTracking()
                        .Where(DepartmentLeadPredicates.IsActiveLeadOf(request.DepartmentId))
                        .Select(u => u.Id)
                        .ToListAsync(cancellationToken);

                    var now = DateTime.UtcNow;
                    foreach (var leadId in leadIds)
                    {
                        _context.QuotaHistories.Add(new QuotaHistory
                        {
                            Id           = Guid.NewGuid(),
                            AccountId    = leadId,
                            EventType    = QuotaHistoryEventType.ManualAdjusted,
                            OldQuotaBytes = capturedOldTotal,
                            NewQuotaBytes = newTotal,
                            Note         = $"Điều chỉnh hạn mức phòng ban '{department.Name}' theo nguồn lưu trữ từ {FormatBytes(capturedOldTotal)} thành {FormatBytes(newTotal)}.",
                            OccurredAt   = now,
                            CreatedAt    = now
                        });
                    }
                }

                await _context.SaveChangesAsync(cancellationToken);
                await tx.CommitAsync(cancellationToken);

                // Trả DTO thông qua query để tái dùng logic
                var dtoResult = await _sender.Send(
                    new GetDepartmentQuotaAllocationsQuery(request.TenantId, request.DepartmentId),
                    cancellationToken);

                return dtoResult.IsSuccess
                    ? Result<DepartmentQuotaAllocationsDto>.Success(dtoResult.Value!)
                    : Result<DepartmentQuotaAllocationsDto>.Failure(dtoResult.Error ?? "Không thể tải thông tin sau cập nhật.");
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync(cancellationToken);
                _context.ChangeTracker.Clear();
                return Result<DepartmentQuotaAllocationsDto>.Failure(ex.Message);
            }
        });

        // ── Sau commit: side-effects best-effort (EARS-DQP-14b,c,d) ──
        if (result.IsSuccess)
        {
            await _lockMonitor.ReevaluateAsync(new LockReevaluation(
                request.TenantId,
                request.DepartmentId,
                new[] { new QuotaOwnerRef(QuotaOwnerKind.Department, request.DepartmentId) },
                true), cancellationToken);

            if (_folderProvisioning != null)
                await _folderProvisioning.EnsureQuotaOwnerFoldersAsync(
                    QuotaOwnerKind.Department, request.DepartmentId, cancellationToken);

            if (capturedOldTotal != capturedNewTotal && _adjustmentNotifier != null)
                await _adjustmentNotifier.NotifyQuotaAdjustedAsync(new QuotaAdjustmentNotification(
                    QuotaAdjustmentScope.Department,
                    request.DepartmentId,
                    capturedDeptName,
                    capturedOldTotal,
                    capturedNewTotal,
                    _currentUserService.UserId,
                    null,
                    DepartmentId:   request.DepartmentId,
                    DepartmentName: capturedDeptName,
                    TenantId:       request.TenantId), cancellationToken);
        }

        return result;
    }
}
