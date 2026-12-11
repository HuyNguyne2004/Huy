using CleanArchCqrs.Domain.Entities;

namespace CleanArchCqrs.Application.Common.Interfaces;

public interface IStorageServiceFactory
{
    IStorageService CreateService(StorageProvider provider);
    IStorageService CreateServiceFromRawConfig(StorageProviderType type, string rawConfigJson);

    /// <summary>
    /// Giống <see cref="CreateServiceFromRawConfig"/> nhưng cho OneDrive gắn thêm callback xoay refresh
    /// token (dùng khi verify kết nối ngay sau khi đổi authorization code — R1: không lưu lại token đã
    /// bị Microsoft xoay vòng trong chính lần verify đó). Provider khác bỏ qua callback.
    /// </summary>
    IStorageService CreateOneDriveServiceForVerification(string rawConfigJson,
        Func<string, CancellationToken, Task> onRefreshTokenRotated) =>
        CreateServiceFromRawConfig(StorageProviderType.OneDrive, rawConfigJson);
}
