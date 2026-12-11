using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Drive.DTOs;
using CleanArchCqrs.Application.Features.TenantAdmin.Commands.AllocateDepartmentStorageQuota;
using CleanArchCqrs.Application.Features.TenantAdmin.Commands.AdjustDepartmentQuotaByProvider;
using CleanArchCqrs.Application.Features.TenantAdmin.DTOs;
using CleanArchCqrs.Application.Features.TenantAdmin.Queries.GetDepartmentDetail;
using CleanArchCqrs.Application.Features.TenantAdmin.Queries.GetDepartments;
using CleanArchCqrs.Application.Features.TenantAdmin.Queries.GetDepartmentQuotaAllocations;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CleanArchCqrs.API.Controllers.Tenant;

/// <summary>
/// Tenant Admin - Departments Management Controller.
/// Provides querying and configuration of organizational departments for a tenant.
/// </summary>
[Route("api/tenant/{tenantId:guid}/departments")]
public class DepartmentsController : ApiControllerBase
{
    /// <summary>
    /// Gets all configured departments within the specified tenant including member counts and department leads.
    /// </summary>
    /// <param name="tenantId">The ID of the Tenant.</param>
    [Authorize(Policy = "department.read")]
    [HttpGet]
    [ProducesResponseType(typeof(Result<List<DepartmentDto>>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> GetDepartments([FromRoute] Guid tenantId)
    {
        var query = new GetDepartmentsQuery(tenantId);
        var result = await Sender.Send(query);
        return HandleResult(result);
    }

    /// <summary>
    /// Gets detailed information about a specific department including lead and employees.
    /// </summary>
    /// <param name="tenantId">The ID of the Tenant.</param>
    /// <param name="departmentId">The ID of the Department.</param>
    [Authorize(Policy = "department.read")]
    [HttpGet("{departmentId:guid}")]
    [ProducesResponseType(typeof(Result<DepartmentDetailDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> GetDepartmentDetail(
        [FromRoute] Guid tenantId,
        [FromRoute] Guid departmentId,
        [FromQuery] string? searchTerm = null)
    {
        var query = new GetDepartmentDetailQuery(tenantId, departmentId, searchTerm);
        var result = await Sender.Send(query);
        return HandleResult(result);
    }

    /// <summary>
    /// Điều chỉnh, cấp thêm hoặc thu hồi hạn mức lưu trữ (Quota) của phòng ban.
    /// </summary>
    /// <param name="tenantId">ID của Tenant.</param>
    /// <param name="departmentId">ID của Phòng ban.</param>
    /// <param name="request">Thông tin hạn mức điều chỉnh.</param>
    [Authorize(Policy = "storage.manage")]
    [HttpPut("{departmentId:guid}/quota")]
    [ProducesResponseType(typeof(Result<DepartmentStorageQuotaDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> AllocateDepartmentQuota(
        [FromRoute] Guid tenantId,
        [FromRoute] Guid departmentId,
        [FromBody] AllocateDepartmentQuotaRequest request)
    {
        var command = new AllocateDepartmentStorageQuotaCommand(
            tenantId,
            departmentId,
            request.QuotaBytes,
            request.StorageProviderId
        );
        var result = await Sender.Send(command);
        return HandleResult(result);
    }
    /// <summary>
    /// Xem hạn mức phòng ban theo từng nguồn lưu trữ.
    /// Chỉ TenantAdmin của đúng tenant (không phải SystemAdmin).
    /// </summary>
    [Authorize(Policy = "storage.manage")]
    [HttpGet("{departmentId:guid}/quota-allocations")]
    [ProducesResponseType(typeof(Result<DepartmentQuotaAllocationsDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> GetDepartmentQuotaAllocations(
        [FromRoute] Guid tenantId,
        [FromRoute] Guid departmentId)
    {
        var query = new GetDepartmentQuotaAllocationsQuery(tenantId, departmentId);
        var result = await Sender.Send(query);
        return HandleResult(result);
    }

    /// <summary>
    /// Điều chỉnh hạn mức phòng ban theo từng nguồn lưu trữ (đặt giá trị đích).
    /// Chỉ TenantAdmin của đúng tenant (không phải SystemAdmin).
    /// </summary>
    [Authorize(Policy = "storage.manage")]
    [HttpPut("{departmentId:guid}/quota-allocations")]
    [ProducesResponseType(typeof(Result<DepartmentQuotaAllocationsDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> AdjustDepartmentQuotaByProvider(
        [FromRoute] Guid tenantId,
        [FromRoute] Guid departmentId,
        [FromBody] AdjustDepartmentQuotaByProviderRequest request)
    {
        var items = request.Items
            .Select(i => new ProviderQuotaTarget(i.StorageProviderId, i.ExpectedGrantedBytes, i.TargetBytes))
            .ToList();
        var command = new AdjustDepartmentQuotaByProviderCommand(tenantId, departmentId, items);
        var result = await Sender.Send(command);
        return HandleResult(result);
    }
}

public record AllocateDepartmentQuotaRequest(long QuotaBytes, Guid? StorageProviderId = null);
public record ProviderQuotaTargetRequest(Guid StorageProviderId, long ExpectedGrantedBytes, long TargetBytes);
public record AdjustDepartmentQuotaByProviderRequest(List<ProviderQuotaTargetRequest> Items);
