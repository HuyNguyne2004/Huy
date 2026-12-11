# Thiết kế: tải S3 song song bằng presigned Range (phạm vi A)

Ngày: 2026-12-10 · Trạng thái: do Claude chốt phạm vi theo yêu cầu "viết plan rồi đi"; chưa có người duyệt riêng.

## Mục tiêu
Tăng tốc download ZIP thư mục/batch lưu trên S3 bằng cách trình duyệt tải 3 Range cùng lúc thẳng từ S3 qua URL ký sẵn, thay vì một luồng qua proxy ticket.

## Không làm (non-goals)
- File đơn (`ArchiveKind == "file"`): object trên S3 là ZIP bọc, cần giải nén phía server. Giữ nguyên đường ticket. (Hướng B, bỏ vì đổi mô hình bảo mật.)
- Google Drive, OneDrive, Local: giữ nguyên đường ticket.
- Không đổi backend: endpoint `GET /api/files/{id}/read-access` đã có (`FileReadAccessResult`: `Url, ExpiresAt, DocumentVersion, ContentType, SizeBytes, SupportsRange`).

## Hiện trạng
- Frontend chưa gọi `read-access`. `driveApi.downloadFile` gọi `downloadViaLink` (ticket → thẻ `<a>`, một kết nối).
- `read-access` chỉ cấp URL khi provider là S3 và file không phải `ArchiveKind == "file"`; mỗi lần cấp kiểm lại quyền và ghi audit `FileReadAccessIssued`.
- URL ký có TTL ngắn (cấu hình `ReadAccess` TTL) nên một lượt tải dài sẽ gặp URL hết hạn.

## Thiết kế
1. `downloadRangesParallel` (FE, lõi thuần): chia file thành part 8 MiB, tối đa 3 worker, mỗi part `fetch` với `Range`, ghi ra `sink.write(position, data)` theo vị trí (không cần đúng thứ tự). Part phải trả `206` đúng độ dài. `403` → xin URL mới một lần rồi thử lại. Lỗi mạng/5xx → thử lại tối đa 3 lần có backoff.
2. `tryParallelS3Download` (FE): gọi `read-access`, sau đó mở `showSaveFilePicker` (gọi picker SAU `read-access` để lỗi cấp URL không để lại hộp thoại/ tệp rỗng), ghi bằng `createWritable().write({type:'write', position, data})`. Trả `'done' | 'cancelled' | 'unsupported'`.
3. `driveApi.downloadFile`: với `archiveKind` là `folder`/`batch`, thử `tryParallelS3Download` trước; `'unsupported'` → chạy đường `downloadViaLink` như cũ.
4. Vận hành: S3/MinIO phải cấu hình CORS cho origin web (GET, header `Range`, expose `Content-Range`, `ETag`, `Content-Length`).

## Fallback (không bao giờ làm hỏng tải xuống)
`'unsupported'` khi: trình duyệt không có `showSaveFilePicker`; `read-access` lỗi (provider không phải S3, chưa quét sạch…); S3 trả `200` thay vì `206`; lỗi ngay khi chưa ghi byte nào (ví dụ thiếu CORS). Lỗi sau khi đã ghi byte → huỷ file dở (`writable.abort()`) và báo lỗi, không lặng lẽ để file cụt.

## Rủi ro đã biết
- Đổi trải nghiệm: Chromium hiện hộp thoại "Lưu thành" thay vì tải thẳng. Firefox/Safari giữ nguyên.
- MinIO dev dùng HTTP trong khi app chạy HTTPS (8443): có thể dính mixed content; kiểm khi chạy thật, nếu dính thì fallback tự xử lý.
- Chưa đo tốc độ thật; hiệu quả phụ thuộc băng thông client–S3.
