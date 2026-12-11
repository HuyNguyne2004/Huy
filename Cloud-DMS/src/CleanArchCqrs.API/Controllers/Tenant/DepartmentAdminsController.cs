using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.SystemAdmin.DTOs;
using CleanArchCqrs.Application.Features.TenantAdmin.Commands.CreateDepartmentAdmin;
using CleanArchCqrs.Application.Features.TenantAdmin.Commands.OffboardDepartmentAdmin;
using CleanArchCqrs.Application.Features.TenantAdmin.Commands.ReplacePendingDepartmentLead;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Collections.Generic;
using System.Linq;

namespace CleanArchCqrs.API.Controllers.Tenant;

/// <summary>
/// Tenant Admin - Department Administrator Management Controller.
/// Allows Tenant Administrators to create and offboard Department Administrators for their organization.
/// </summary>
[Route("api/tenant/{tenantId:guid}/department-admins")]
public class DepartmentAdminsController : ApiControllerBase
{
    /// <summary>
    /// Creates a new Department Administrator account within the specified tenant (Department is optional).
    /// </summary>
    /// <param name="tenantId">The ID of the Tenant.</param>
    /// <param name="request">The creation payload.</param>
    [Authorize(Policy = "user.create")]
    [HttpPost]
    [ProducesResponseType(typeof(Result<UserDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> CreateDepartmentAdmin(
        [FromRoute] Guid tenantId,
        [FromBody] CreateDepartmentAdminRequest request)
    {
        var command = new CreateDepartmentAdminCommand
        {
            TenantId = tenantId,
            DepartmentId = request.DepartmentId,
            Email = request.Email,
            FirstName = request.FirstName,
            LastName = request.LastName,
            PhoneNumber = request.PhoneNumber,
            StorageQuotaBytes = request.StorageQuotaBytes,
            AdminPersonalQuotaBytes = request.AdminPersonalQuotaBytes,
            StorageProviderId = request.StorageProviderId,
            AdditionalAllocations = request.AdditionalAllocations?
                .Select(a => new DeptAdminExtraAllocation(a.StorageProviderId, a.QuotaBytes))
                .ToList() ?? new(),
        };

        var result = await Sender.Send(command);
        return HandleResult(result);
    }

    /// <summary>
    /// Vô hiệu hóa tài khoản Trưởng phòng và bàn giao toàn bộ dữ liệu (File, Folder, Quota) cho người tiếp nhận.
    /// </summary>
    /// <param name="tenantId">ID của Tenant.</param>
    /// <param name="request">Thông tin người nghỉ việc và người tiếp nhận bàn giao.</param>
    [Authorize(Policy = "user.manage")]
    [HttpPost("offboard")]
    [HttpPost("/api/tenant/{tenantId:guid}/offboard-department-admin")]
    [ProducesResponseType(typeof(Result<OffboardDepartmentAdminResultDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult> OffboardDepartmentAdmin(
        [FromRoute] Guid tenantId,
        [FromBody] OffboardDepartmentAdminRequest request)
    {
        DepartmentAdminOffboardScenario? scenarioEnum = null;
        if (!string.IsNullOrWhiteSpace(request.Scenario))
        {
            var s = request.Scenario.Trim().ToUpperInvariant();
            if (s == "INVITE_EMAIL" || s == "INVITENEWLEAD")
                scenarioEnum = DepartmentAdminOffboardScenario.InviteNewLead;
            else if (s == "DESIGNATED_EMPLOYEE" || s == "DESIGNATEDEMPLOYEE")
                scenarioEnum = DepartmentAdminOffboardScenario.DesignatedEmployee;
        }

        var command = new OffboardDepartmentAdminCommand(
            tenantId,
            request.DepartmentAdminId,
            request.TargetUserId,
            request.NewAdminEmail,
            request.NewAdminFirstName,
            request.NewAdminLastName,
            request.NewAdminPhoneNumber,
            request.HandoverReason,
            scenarioEnum
        );

        var result = await Sender.Send(command);
        return HandleResult(result);
    }

    /// <summary>
    /// Thay thế Trưởng phòng ban đang chờ kích hoạt (chuyển giao tài sản và quota sang người mới).
    /// </summary>
    /// <param name="tenantId">ID của Tenant.</param>
    /// <param name="departmentId">ID của Phòng ban.</param>
    /// <param name="request">Thông tin thăng chức nội bộ hoặc mời qua Email.</param>
    [Authorize(Policy = "user.manage")]
    [HttpPost("/api/tenant/{tenantId:guid}/departments/{departmentId:guid}/replace-pending-lead")]
    [ProducesResponseType(typeof(Result<ReplacePendingDepartmentLeadResultDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status403Forbidden)]
    public async Task<ActionResult> ReplacePendingDepartmentLead(
        [FromRoute] Guid tenantId,
        [FromRoute] Guid departmentId,
        [FromBody] ReplacePendingDepartmentLeadRequest request)
    {
        var command = new ReplacePendingDepartmentLeadCommand(
            tenantId,
            departmentId,
            request.TargetUserId,
            request.NewAdminEmail,
            request.NewAdminFirstName,
            request.NewAdminLastName,
            request.NewAdminPhoneNumber,
            request.Note
        );

        var result = await Sender.Send(command);
        return HandleResult(result);
    }
}

public record DeptAdminAllocationRequest(Guid StorageProviderId, long QuotaBytes);

public record CreateDepartmentAdminRequest(
    string Email,
    string FirstName,
    string LastName,
    string? PhoneNumber = null,
    Guid? DepartmentId = null,
    long? StorageQuotaBytes = null,
    long? AdminPersonalQuotaBytes = null,
    Guid? StorageProviderId = null,
    List<DeptAdminAllocationRequest>? AdditionalAllocations = null);

public record OffboardDepartmentAdminRequest(
    Guid DepartmentAdminId,
    Guid? TargetUserId = null,
    string? NewAdminEmail = null,
    string? NewAdminFirstName = null,
    string? NewAdminLastName = null,
    string? NewAdminPhoneNumber = null,
    string? HandoverReason = null,
    string? Scenario = null);

public record ReplacePendingDepartmentLeadRequest(
    Guid? TargetUserId = null,
    string? NewAdminEmail = null,
    string? NewAdminFirstName = null,
    string? NewAdminLastName = null,
    string? NewAdminPhoneNumber = null,
    string? Note = null);
