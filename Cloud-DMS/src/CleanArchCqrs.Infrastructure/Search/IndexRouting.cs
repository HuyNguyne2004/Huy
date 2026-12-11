namespace CleanArchCqrs.Infrastructure.Search;

/// <summary>Chế độ lập chỉ mục AI: OnDemand chỉ lập khi người dùng gắn file vào Notebook, Eager lập cho mọi file.</summary>
public enum DocumentIndexMode
{
    OnDemand,
    Eager
}

/// <summary>Kết quả phân luồng: quyết định processor chạy nhánh nào cho sự kiện outbox.</summary>
public enum IndexRoute
{
    /// <summary>Bỏ qua, không đọc file.</summary>
    Skip,
    /// <summary>Chỉ quét virus (legacy), không lập chỉ mục AI.</summary>
    LegacyScanOnly,
    /// <summary>Quét virus rồi lập chỉ mục (luồng legacy nguyên vẹn).</summary>
    LegacyScanAndIndex,
    /// <summary>File chưa quét xong, chờ quét rồi thử lại.</summary>
    AwaitScan,
    /// <summary>Đưa vào pipeline AI mới (đọc từ MinIO/provider, không quét lại).</summary>
    AiIndex
}

/// <summary>Đầu vào cho hàm phân luồng — gom đủ thông tin để quyết định mà không cần I/O.</summary>
public readonly record struct IndexRoutingInput(
    string EventType,
    DocumentIndexMode Mode,
    /// <summary>File legacy: không có MinioObjectKey và không có FileChunk.</summary>
    bool IsLegacy,
    string ScanStatus,
    long SizeBytes,
    /// <summary>File đã được gắn vào ít nhất một Notebook AI.</summary>
    bool AiEnabled,
    /// <summary>Đã có generation Ready/Partial đúng version và model.</summary>
    bool HasValidGeneration,
    /// <summary>Metadata sửa sau lần lập chỉ mục gần nhất (cần lập lại để cập nhật section metadata).</summary>
    bool MetadataNewerThanGeneration);

/// <summary>
/// Hàm thuần phân luồng sự kiện outbox thành route xử lý.
/// Theo bảng quyết định PLAN §4.1; test bằng IndexRoutingTests.
/// </summary>
public static class IndexRouting
{
    public static IndexRoute Decide(IndexRoutingInput input)
    {
        // Dòng 1: Yêu cầu AI nhưng đã có chỉ mục hợp lệ → bỏ qua
        if (input.EventType == "DocumentAiIndexRequested" && input.HasValidGeneration)
            return IndexRoute.Skip;

        // Dòng 2: Yêu cầu AI → phân theo trạng thái quét (không cần kiểm aiEnabled vì yêu cầu tự nó là tín hiệu)
        if (input.EventType == "DocumentAiIndexRequested")
            return RouteByAiScanStatus(input);

        // Dòng 3: Eager + file legacy → luồng quét+lập chỉ mục cũ nguyên vẹn
        if (input.Mode == DocumentIndexMode.Eager && input.IsLegacy)
            return IndexRoute.LegacyScanAndIndex;

        // Dòng 4: Eager + file MinIO/chunk, đã quét sạch, chưa có chỉ mục → pipeline AI
        if (input.Mode == DocumentIndexMode.Eager && !input.IsLegacy
            && input.ScanStatus == "Clean" && !input.HasValidGeneration)
            return IndexRoute.AiIndex;

        // Dòng 5: Đổi quyền/khôi phục mà đã có chỉ mục → không cần làm gì
        if (input.EventType is "DocumentPermissionsChanged" or "DocumentRestored"
            && input.HasValidGeneration)
            return IndexRoute.Skip;

        // Dòng 6: File legacy chưa quét → quét; nếu gắn AI thì lập chỉ mục luôn
        if (input.IsLegacy && input.ScanStatus == "Pending")
            return input.AiEnabled ? IndexRoute.LegacyScanAndIndex : IndexRoute.LegacyScanOnly;

        // Dòng 7: File đã gắn AI + sự kiện nội dung/metadata → phân theo trạng thái quét
        if (input.AiEnabled && input.EventType is "DocumentContentChanged" or "DocumentCreated"
            or "DocumentRollback" or "DocumentMetadataChanged")
        {
            return RouteByAiScanStatus(input);
        }

        // Dòng 8: Mọi trường hợp còn lại → bỏ qua
        return IndexRoute.Skip;
    }

    /// <summary>Phân luồng theo trạng thái quét virus cho nhánh AI.</summary>
    private static IndexRoute RouteByAiScanStatus(IndexRoutingInput input)
    {
        return input.ScanStatus switch
        {
            // Đã quét sạch: nếu chỉ mục hợp lệ và metadata không đổi → bỏ qua; ngược lại → lập chỉ mục AI
            "Clean" => input.HasValidGeneration && !input.MetadataNewerThanGeneration
                ? IndexRoute.Skip
                : IndexRoute.AiIndex,
            // Chưa quét xong → chờ
            "Pending" => IndexRoute.AwaitScan,
            // Trạng thái khác (Infected, Failed, TooLargeToScan) → bỏ qua
            _ => IndexRoute.Skip
        };
    }
}
