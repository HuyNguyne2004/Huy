using CleanArchCqrs.Application.Features.Profile;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace CleanArchCqrs.API.Controllers;

[ApiController]
public sealed class OrganizationInformationController : ApiControllerBase
{
    public sealed record UpdateInformationRequest(string Name, string? Description);

    [Authorize(Roles = "TenantAdmin")]
    [HttpGet("/api/tenant/information")]
    public async Task<ActionResult<OrganizationInformationDto>> GetTenant(CancellationToken ct)
        => Ok(await Sender.Send(new GetOwnOrganizationInformationQuery(false), ct));

    [Authorize(Roles = "TenantAdmin")]
    [HttpPut("/api/tenant/information")]
    public async Task<ActionResult<OrganizationInformationDto>> UpdateTenant(UpdateInformationRequest request, CancellationToken ct)
        => Ok(await Sender.Send(new UpdateOwnOrganizationInformationCommand(false, request.Name, request.Description), ct));

    [Authorize(Roles = "DepartmentAdmin")]
    [HttpGet("/api/department/information")]
    public async Task<ActionResult<OrganizationInformationDto>> GetDepartment(CancellationToken ct)
        => Ok(await Sender.Send(new GetOwnOrganizationInformationQuery(true), ct));

    [Authorize(Roles = "DepartmentAdmin")]
    [HttpPut("/api/department/information")]
    public async Task<ActionResult<OrganizationInformationDto>> UpdateDepartment(UpdateInformationRequest request, CancellationToken ct)
        => Ok(await Sender.Send(new UpdateOwnOrganizationInformationCommand(true, request.Name, request.Description), ct));
}
