using CleanArchCqrs.Application.Features.SystemAdmin.Commands.ConnectStorageProvider;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.UpdateStorageProviderHeadroom;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.DeleteStorageProvider;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.ExchangeGoogleDriveCode;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.TestStorageProviderConnection;
using CleanArchCqrs.Application.Features.SystemAdmin.Commands.UpdateStorageProvider;
using CleanArchCqrs.Application.Features.SystemAdmin.DTOs;
using CleanArchCqrs.Application.Features.SystemAdmin.Queries.GetPendingCloudDeletes;
using CleanArchCqrs.Application.Features.SystemAdmin.Queries.GetStorageProviderAvailableQuota;
using CleanArchCqrs.Application.Features.SystemAdmin.Queries.GetStorageProviders;
using CleanArchCqrs.Application.Common.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;

namespace CleanArchCqrs.API.Controllers.Admin;

public record UpdateStorageProviderRequest(string? Name, string? ConfigJson);
public record UpdateStorageProviderHeadroomRequest(int? HeadroomPercent, long? HeadroomCapBytes);

/// <summary>
/// Quản lý các nhà cung cấp lưu trữ đám mây (Google Drive, OneDrive, Local).
/// Dành cho System Admin kết nối và giám sát dung lượng.
/// </summary>
[Authorize(Policy = "system.manage")]
[Route("api/admin/storage-providers")]
public class StorageProvidersController : ApiControllerBase
{
    /// <summary>
    /// Lấy danh sách tất cả các Cloud Storage Providers đã kết nối.
    /// </summary>
    [HttpGet]
    [ProducesResponseType(typeof(List<StorageProviderDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<List<StorageProviderDto>>> GetStorageProviders()
    {
        var result = await Sender.Send(new GetStorageProvidersQuery());
        return Ok(result);
    }

    /// <summary>
    /// Kiểm tra kết nối thử nghiệm đến Google Drive hoặc OneDrive trước khi lưu.
    /// </summary>
    [HttpPost("test")]
    [ProducesResponseType(typeof(TestConnectionResult), StatusCodes.Status200OK)]
    public async Task<ActionResult<TestConnectionResult>> TestConnection([FromBody] TestStorageProviderConnectionCommand command)
    {
        var result = await Sender.Send(command);
        return Ok(result);
    }

    /// <summary>
    /// Lấy Google OAuth Client ID đã cấu hình trên máy chủ (không trả về Client Secret).
    /// </summary>
    [HttpGet("google/oauth-config")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult GetGoogleOAuthConfig([FromServices] IConfiguration configuration)
    {
        var clientId = configuration["GoogleDriveOAuth:ClientId"] ?? configuration["GoogleOidc:ClientId"];
        var clientSecret = configuration["GoogleDriveOAuth:ClientSecret"] ?? configuration["GoogleOidc:ClientSecret"];
        var configured = !string.IsNullOrWhiteSpace(clientId) && !string.IsNullOrWhiteSpace(clientSecret);
        return Ok(new
        {
            configured,
            clientId = configured ? clientId : null
        });
    }

    /// <summary>
    /// Đổi authorization code từ popup Google login lấy refresh token, test quota và lưu Storage Provider tự động.
    /// </summary>
    [HttpPost("google/exchange-code")]
    [ProducesResponseType(typeof(ExchangeGoogleDriveCodeResult), StatusCodes.Status200OK)]
    public async Task<ActionResult<ExchangeGoogleDriveCodeResult>> ExchangeGoogleDriveCode([FromBody] ExchangeGoogleDriveCodeCommand command)
    {
        var result = await Sender.Send(command);
        return Ok(result);
    }

    /// <summary>
    /// Lấy OneDrive OAuth Client ID đã cấu hình trên máy chủ (không bao giờ trả về Client Secret).
    /// </summary>
    [HttpGet("onedrive/oauth-config")]
    [ProducesResponseType(StatusCodes.Status200OK)]
    public ActionResult GetOneDriveOAuthConfig([FromServices] IConfiguration configuration)
    {
        var settings = CleanArchCqrs.Application.Common.Models.OneDriveOAuthSettings.From(configuration);
        return Ok(new
        {
            configured = settings.IsConfigured,
            clientId = settings.IsConfigured ? settings.ClientId : null,
            secretExpiresOn = settings.SecretExpiresOn?.ToString("yyyy-MM-dd")
        });
    }

    /// <summary>
    /// Đổi authorization code từ popup Microsoft login lấy refresh token và test quota tự động.
    /// </summary>
    [HttpPost("onedrive/exchange-code")]
    [ProducesResponseType(typeof(CleanArchCqrs.Application.Features.SystemAdmin.Commands.ExchangeOneDriveCode.ExchangeOneDriveCodeResult), StatusCodes.Status200OK)]
    public async Task<ActionResult<CleanArchCqrs.Application.Features.SystemAdmin.Commands.ExchangeOneDriveCode.ExchangeOneDriveCodeResult>> ExchangeOneDriveCode([FromBody] CleanArchCqrs.Application.Features.SystemAdmin.Commands.ExchangeOneDriveCode.ExchangeOneDriveCodeCommand command)
    {
        var result = await Sender.Send(command);
        return Ok(result);
    }

    /// <summary>
    /// Kết nối mới một Cloud Storage Provider (Google Drive / OneDrive) và lưu thông tin mã hóa vào hệ thống.
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(StorageProviderDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    public async Task<ActionResult<StorageProviderDto>> ConnectStorageProvider([FromBody] ConnectStorageProviderCommand command)
    {
        var result = await Sender.Send(command);
        return CreatedAtAction(nameof(GetStorageProviders), new { id = result.Id }, result);
    }

    /// <summary>
    /// Cập nhật thông tin và cấu hình credentials mới (Token/Key) cho một Storage Provider hiện có.
    /// </summary>
    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(StorageProviderDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<StorageProviderDto>> UpdateStorageProvider(Guid id, [FromBody] UpdateStorageProviderRequest request)
    {
        var result = await Sender.Send(new UpdateStorageProviderCommand(id, request.Name, request.ConfigJson));
        if (result == null)
            return NotFound(new { message = $"Không tìm thấy Cloud Provider với ID {id}" });

        return Ok(result);
    }

    /// <summary>
    /// Các tệp đã được yêu cầu xoá vĩnh viễn nhưng kho lưu trữ đám mây chưa xoá xong — vẫn đang
    /// chiếm dung lượng thật. Kèm mã lỗi của lần thử gần nhất để biết cần sửa gì
    /// (STORAGE_CREDENTIAL_INVALID = credential provider sai, STORAGE_DELETE_FORBIDDEN = thiếu
    /// quyền xoá). Danh sách rỗng nghĩa là không còn tệp nào kẹt.
    /// </summary>
    [HttpGet("pending-deletes")]
    [ProducesResponseType(typeof(IReadOnlyList<PendingCloudDeleteDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<PendingCloudDeleteDto>>> GetPendingCloudDeletes(
        CancellationToken ct)
        => Ok(await Sender.Send(new GetPendingCloudDeletesQuery(), ct));

    /// <summary>
    /// Lấy dung lượng còn lại có thể cấp (Available to Allocate) của một Cloud Provider.
    /// </summary>
    [HttpGet("{id:guid}/available-quota")]
    [ProducesResponseType(typeof(StorageProviderAvailableQuotaDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<StorageProviderAvailableQuotaDto>> GetAvailableQuota(Guid id)
    {
        var result = await Sender.Send(new GetStorageProviderAvailableQuotaQuery(id));
        if (result == null)
            return NotFound(new { message = $"Không tìm thấy Cloud Provider với ID {id}" });

        return Ok(result);
    }

    /// <summary>
    /// Cập nhật chính sách khoảng chừa (headroom) cho một Cloud Provider.
    /// </summary>
    [HttpPut("{id:guid}/headroom")]
    [ProducesResponseType(typeof(StorageProviderHeadroomDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<StorageProviderHeadroomDto>> UpdateHeadroom(Guid id, [FromBody] UpdateStorageProviderHeadroomRequest request)
    {
        var result = await Sender.Send(new UpdateStorageProviderHeadroomCommand(id, request.HeadroomPercent, request.HeadroomCapBytes));
        if (result == null)
            return NotFound(new { message = $"Không tìm thấy Cloud Provider với ID {id}" });

        return Ok(result);
    }

    /// <summary>
    /// Ngắt kết nối / xóa một Storage Provider khỏi hệ thống.
    /// </summary>
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    [ProducesResponseType(StatusCodes.Status409Conflict)]
    public async Task<ActionResult> DeleteStorageProvider(Guid id)
    {
        try
        {
            var success = await Sender.Send(new DeleteStorageProviderCommand(id));
            if (!success)
                return NotFound(new { message = $"Không tìm thấy Cloud Provider với ID {id}" });
            return NoContent();
        }
        catch (StorageOperationException e)
        {
            return Conflict(new { detail = e.Message });
        }
    }
}
