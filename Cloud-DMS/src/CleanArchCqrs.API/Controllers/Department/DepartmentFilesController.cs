using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DepartmentAdmin.DTOs;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentFiles;
using CleanArchCqrs.Application.Features.DepartmentAdmin.Queries.GetDepartmentStorageReport;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CleanArchCqrs.API.Controllers.Department;

/// <summary>
/// Quản lý danh sách tệp tin và dung lượng lưu trữ của Phòng ban bởi Trưởng phòng (Department Admin) hoặc Quản trị viên.
/// </summary>
[Route("api/department/{departmentId:guid}/files")]
public class DepartmentFilesController : ApiControllerBase
{
    [Authorize(Roles = "DepartmentAdmin")]
    [HttpGet("/api/department/{departmentId:guid}/reports/storage")]
    [ProducesResponseType(typeof(Result<DepartmentStorageReportDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult> GetStorageReport(Guid departmentId, [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20, [FromQuery] string? searchTerm = null, [FromQuery] Guid? ownerId = null,
        [FromQuery] string category = "all", [FromQuery] string sortOrder = "newest", CancellationToken cancellationToken = default)
        => HandleResult(await Sender.Send(new GetDepartmentStorageReportQuery(departmentId, pageNumber,
            pageSize, searchTerm, ownerId, category, sortOrder), cancellationToken));

    /// <summary>
    /// Lấy danh sách tệp tin và tổng kết dung lượng lưu trữ của phòng ban.
    /// </summary>
    [Authorize]
    [HttpGet]
    [ProducesResponseType(typeof(Result<DepartmentStorageSummaryDto>), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(Result), StatusCodes.Status400BadRequest)]
    public async Task<ActionResult> GetDepartmentFiles(
        [FromRoute] Guid departmentId,
        [FromQuery] Guid? folderId,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20,
        [FromQuery] string? searchTerm = null)
    {
        var query = new GetDepartmentFilesQuery
        {
            DepartmentId = departmentId,
            FolderId = folderId,
            PageNumber = pageNumber,
            PageSize = pageSize,
            SearchTerm = searchTerm
        };

        var result = await Sender.Send(query);
        return HandleResult(result);
    }
}
