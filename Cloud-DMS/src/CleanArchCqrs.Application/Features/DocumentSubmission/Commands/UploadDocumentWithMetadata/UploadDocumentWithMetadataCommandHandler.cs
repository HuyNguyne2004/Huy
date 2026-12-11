using CleanArchCqrs.Application.Common.Interfaces;
using CleanArchCqrs.Application.Common.Models;
using CleanArchCqrs.Application.Features.DocumentSubmission.DTOs;
using CleanArchCqrs.Application.Features.Files.Commands.PermanentDeleteFile;
using CleanArchCqrs.Application.Features.Files.Commands.UploadFile;
using CleanArchCqrs.Application.Features.Files.Retention;
using CleanArchCqrs.Domain.Entities;
using CleanArchCqrs.Domain.Enums;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace CleanArchCqrs.Application.Features.DocumentSubmission.Commands.UploadDocumentWithMetadata;

/// <summary>
/// Handler xử lý nộp tài liệu nguyên tử 1 bước qua MediatR In-Process Composition
/// và tích hợp giao dịch bồi hoàn (Compensating Transaction) chống 0% file rác.
/// </summary>
public class UploadDocumentWithMetadataCommandHandler : IRequestHandler<UploadDocumentWithMetadataCommand, Result<DocumentSubmissionResultDto>>
{
    private readonly IMediator _mediator;
    private readonly IApplicationDbContext _context;
    private readonly ICurrentUserService _currentUserService;
    private readonly ILogger<UploadDocumentWithMetadataCommandHandler> _logger;
    private readonly IConfiguration? _configuration;

    public UploadDocumentWithMetadataCommandHandler(
        IMediator mediator,
        IApplicationDbContext context,
        ICurrentUserService currentUserService,
        ILogger<UploadDocumentWithMetadataCommandHandler> logger,
        IConfiguration? configuration = null)
    {
        _mediator = mediator;
        _context = context;
        _currentUserService = currentUserService;
        _logger = logger;
        _configuration = configuration;
    }

    public async Task<Result<DocumentSubmissionResultDto>> Handle(UploadDocumentWithMetadataCommand request, CancellationToken cancellationToken)
    {
        // 1. Tự động trích xuất Tác giả từ JWT Token / CSDL người dùng
        var author = _currentUserService.Email ?? "Unknown Author";
        if (_currentUserService.UserId.HasValue)
        {
            var userFullName = await _context.Users
                .Where(u => u.Id == _currentUserService.UserId.Value)
                .Select(u => (u.FirstName + " " + u.LastName).Trim())
                .FirstOrDefaultAsync(cancellationToken);

            if (!string.IsNullOrWhiteSpace(userFullName))
            {
                author = userFullName;
            }
        }

        // 2. Xác định số ngày lưu trữ: Uploader tự quyết định, fallback mặc định cấu hình hệ thống
        int retentionDays = FileRetentionPolicy.ResolveDays(request.RetentionDays, _configuration);

        // 3. TÁI SỬ DỤNG 100% HẠ TẦNG TẢI TỆP CÓ SẴN (ClamAV, SHA-256, S3 Storage, Quota)
        var uploadFileCommand = new UploadFileCommand
        {
            FileStream = request.FileStream,
            FileName = request.FileName,
            ContentType = string.IsNullOrWhiteSpace(request.ContentType) ? "application/octet-stream" : request.ContentType,
            FileSize = request.FileSize,
            Drive = request.Drive,
            DepartmentId = request.DepartmentId,
            FolderId = request.FolderId,
            RetentionDays = retentionDays,
            ReplaceFileId = request.ReplaceFileId
        };

        var uploadResult = await _mediator.Send(uploadFileCommand, cancellationToken);
        if (!uploadResult.IsSuccess || uploadResult.Value == null)
        {
            _logger.LogWarning("Tải tệp tin vật lý thất bại: {Errors}", string.Join(", ", uploadResult.Errors));
            return Result<DocumentSubmissionResultDto>.Failure(uploadResult.Errors.ToArray());
        }

        var fileEntryDto = uploadResult.Value;

        // 4. LƯU BẢN GHI FileMetadata VỚI CƠ CHẾ BỒI HOÀN TỰ ĐỘNG (Compensating Transaction)
        try
        {
            var now = DateTime.UtcNow;
            int issueYear = request.IssueYear > 0 ? request.IssueYear : now.Year;
            int? issueMonth = request.IssueMonth ?? now.Month;
            int? issueDay = request.IssueDay ?? now.Day;

            var existingMetadata = request.ReplaceFileId.HasValue
                ? await _context.FileMetadatas.FirstOrDefaultAsync(m => m.FileEntryId == fileEntryDto.Id, cancellationToken)
                : null;

            FileMetadata metadata;
            if (existingMetadata != null)
            {
                existingMetadata.Author = author;
                existingMetadata.Title = request.Title.Trim();
                existingMetadata.OtherTitle = request.OtherTitle?.Trim();
                existingMetadata.IssueYear = issueYear;
                existingMetadata.IssueMonth = issueMonth;
                existingMetadata.IssueDay = issueDay;
                existingMetadata.Keywords = request.Keywords?.Trim();
                existingMetadata.Abstract = request.Abstract?.Trim();
                existingMetadata.Description = request.Description?.Trim();
                existingMetadata.UpdatedAt = DateTime.UtcNow;
                metadata = existingMetadata;
            }
            else
            {
                metadata = new FileMetadata
                {
                    Id = Guid.NewGuid(),
                    FileEntryId = fileEntryDto.Id,
                    Author = author,
                    Title = request.Title.Trim(),
                    OtherTitle = request.OtherTitle?.Trim(),
                    IssueYear = issueYear,
                    IssueMonth = issueMonth,
                    IssueDay = issueDay,
                    Keywords = request.Keywords?.Trim(),
                    Abstract = request.Abstract?.Trim(),
                    Description = request.Description?.Trim(),
                    CreatedAt = DateTime.UtcNow
                };

                _context.FileMetadatas.Add(metadata);
            }

            await _context.SaveChangesAsync(cancellationToken);

            var expiresAt = DateTimeOffset.UtcNow.AddDays(retentionDays);

            _logger.LogInformation("Nộp tài liệu thành công: DocumentId={DocId}, FileId={FileId}, Title={Title}, Author={Author}",
                metadata.Id, fileEntryDto.Id, metadata.Title, metadata.Author);

            return Result<DocumentSubmissionResultDto>.Success(new DocumentSubmissionResultDto(
                metadata.Id,
                fileEntryDto.Id,
                metadata.Title,
                metadata.Author,
                fileEntryDto.SizeBytes,
                fileEntryDto.ContentType,
                metadata.CreatedAt,
                expiresAt,
                retentionDays
            ));
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Lỗi khi lưu FileMetadata cho tệp {FileId}.", fileEntryDto.Id);

            // Chỉ xóa tệp mới tạo khi đây là upload mới (không xóa nhầm tệp hiện có khi đang replace version).
            if (!request.ReplaceFileId.HasValue)
            {
                try
                {
                    var deleteCommand = new PermanentDeleteFileCommand(fileEntryDto.Id, $"compensate-{Guid.NewGuid()}");
                    await _mediator.Send(deleteCommand, CancellationToken.None);
                    _logger.LogInformation("Compensating Transaction hoàn tất thành công: Tệp {FileId} đã bị xóa và Quota được hoàn trả.", fileEntryDto.Id);
                }
                catch (Exception rollbackEx)
                {
                    _logger.LogCritical(rollbackEx, "CẢNH BÁO BẢO HIỂM: Lệnh bồi hoàn xóa tệp {FileId} gặp lỗi.", fileEntryDto.Id);
                }

                return Result<DocumentSubmissionResultDto>.Failure($"Lỗi lưu trữ thông tin tài liệu: {ex.Message}. Hệ thống đã tự động hủy bỏ tệp tin để bảo toàn dung lượng Quota của bạn.");
            }

            return Result<DocumentSubmissionResultDto>.Failure($"Lỗi cập nhật thông tin tài liệu sau khi thay thế tệp: {ex.Message}");
        }
    }
}
