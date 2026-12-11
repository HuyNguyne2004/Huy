using CleanArchCqrs.Application.Common.Models;
using MediatR;

namespace CleanArchCqrs.Application.Features.DocumentSubmission.Commands.UpdateFileRetention;

/// <summary>
/// Cập nhật trực tiếp thời hạn lưu trữ tệp tin (đặt số ngày mới hoặc mốc hết hạn mới — hỗ trợ cả tăng lẫn giảm).
/// @ears .sdd/features/files/retention-lifecycle/SPEC.md#REQ-RET-05
/// </summary>
public record UpdateFileRetentionCommand(
    Guid FileId,
    int? RetentionDays = null,
    DateTimeOffset? NewExpiresAt = null
) : IRequest<Result<DateTimeOffset>>;
