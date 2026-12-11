using CleanArchCqrs.Application.Common.Authorization;

namespace CleanArchCqrs.Application.Common.Interfaces;



public interface IAuthorizationMutationCoordinator
{
    /// <summary>
    /// Thực thi một thao tác thay đổi dữ liệu trong DB Transaction có khóa bảo vệ và đồng bộ trạng thái sang Redis.
    /// </summary>
    /// <param name="request">Thông tin yêu cầu gồm phạm vi khóa (ScopeKey), khóa chống trùng lặp (IdempotencyKey) và mã băm dữ liệu (PayloadHash).</param>
    /// <param name="initiatedByUserId">ID người dùng khởi tạo thao tác.</param>
    /// <param name="persistChange">Hàm callback chứa logic cập nhật dữ liệu DB (sẽ được tự động commit hoặc rollback).</param>
    /// <param name="cancellationToken">Token hủy tác vụ.</param>
    /// <returns>Biên lai thao tác (OperationId, Version mới và trạng thái đồng bộ).</returns>
    Task<MutationReceipt> ExecuteAsync(
        MutationRequest request,
        Guid initiatedByUserId,
        Func<CancellationToken, Task> persistChange,
        CancellationToken cancellationToken);
    /// <summary>
    /// Tra cứu lại biên lai và trạng thái hiện tại của một thao tác đã thực hiện trước đó.
    /// Chỉ người khởi tạo thao tác mới có quyền xem.
    /// </summary>
    /// <param name="operationId">ID của thao tác cần tra cứu.</param>
    /// <param name="requesterUserId">ID người dùng đang yêu cầu tra cứu (phải khớp với người khởi tạo).</param>
    /// <param name="cancellationToken">Token hủy tác vụ.</param>
    /// <returns>Biên lai thao tác nếu tìm thấy và đúng chủ sở hữu; ngược lại trả về null.</returns>
    Task<MutationReceipt?> GetAsync(
        Guid operationId,
        Guid requesterUserId,
        CancellationToken cancellationToken);
}
