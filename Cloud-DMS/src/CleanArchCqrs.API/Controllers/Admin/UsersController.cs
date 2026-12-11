using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.Quota.Commands.RetryFolderProvisioning;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.AdminDisable2Fa;
using CleanArchCqrs.Application.Features.SystemAdmin.DTOs;
using CleanArchCqrs.Application.Features.SystemAdmin.Queries.GetUserById;
using CleanArchCqrs.Application.Features.SystemAdmin.Queries.GetUsersWithPagination;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CleanArchCqrs.API.Controllers.Admin;

/// <summary>
/// System Admin - tra cuu tai khoan toan he thong va cac thao tac bao mat tren tai khoan khac.
/// Viec tao/sua/xoa tai khoan khong con o day: SystemAdmin tao TenantAdmin, con lai do
/// TenantAdmin va DepartmentAdmin tu quan ly.
/// </summary>
[Authorize(Policy = "system.manage")]
[Route("api/admin/users")]
public class UsersController : ApiControllerBase
{
    /// <summary>
    /// Danh sach nguoi dung toan he thong, co phan trang va bo loc.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(Result<PaginatedList<UserDto>>), StatusCodes.Status200OK)]
    public async Task<ActionResult> GetUsers([FromQuery] GetUsersWithPaginationQuery query)
    {
        var result = await Sender.Send(query);
        return HandleResult(result);
    }

    /// <summary>
    /// Chi tiet mot nguoi dung theo Id.
    /// </summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(Result<UserDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> GetUserById(Guid id)
    {
        var result = await Sender.Send(new GetUserByIdQuery(id));
        return HandleResult(result);
    }

    /// <summary>
    /// T-35: thu lai thu cong viec tao folder Drive/OneDrive cho tai khoan (dong bo, tra ket qua ngay).
    /// </summary>
    [HttpPost("{userId:guid}/retry-folder-provisioning")]
    [ProducesResponseType(typeof(Result<FolderProvisioningResultDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result<FolderProvisioningResultDto>), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> RetryFolderProvisioning(Guid userId, CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new RetryFolderProvisioningCommand(userId), cancellationToken);
        return HandleResult(result);
    }

    /// <summary>
    /// Tat 2FA ho nguoi dung (ket thuc luon cac phien tu thiet bi da mat).
    /// </summary>
    [HttpDelete("{id:guid}/2fa")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> AdminDisable2Fa(Guid id, CancellationToken cancellationToken)
    {
        var result = await Sender.Send(new AdminDisable2FaCommand(id), cancellationToken);
        return result.IsSuccess ? NoContent() : BadRequest(result);
    }
}
