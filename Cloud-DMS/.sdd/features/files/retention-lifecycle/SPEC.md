# Feature Specification: Uploader-Driven File Retention & Expiration Lifecycle (SPEC.md)

- **Feature Slug:** `file-retention-lifecycle`
- **Module:** `Core Document Management / Storage Subsystem`
- **Version:** `3.1.0`
- **Status:** `PENDING HUMAN REVIEW`
- **Spec Depth Baseline:** `DETAILED`
- **Risk Posture:** `HIGH`
- **Review Route:** `Architecture & Security Review Mandatory`
- **Decision Owner:** Tech Lead & Security Lead (@arch-board)

---

## 1. Context & Goal

### 1.1 Bối cảnh (Context)
Hệ thống Cloud-DMS quản lý tệp tin đa người thuê (Multi-Tenancy) với kiến trúc Clean Architecture & CQRS. Trong môi trường làm việc thực tế, nhu cầu lưu trữ tệp tin phụ thuộc trực tiếp vào mục đích của người sử dụng và tính chất của từng tệp tin cụ thể:
- Có tệp tin chỉ mang tính chất ngắn hạn (bản nháp, tệp xuất tạm, video xử lý thử nghiệm) chỉ cần lưu trữ trong vài ngày đến vài tuần.
- Có tài liệu nghiên cứu, hợp đồng, tài liệu chính thức cần lưu trữ trong nhiều tháng hoặc nhiều năm.

Trước đây, mô hình thời hạn lưu trữ áp đặt cứng nhắc theo phòng ban (`Department.RetentionDays`) gây ra nhiều hạn chế: Trưởng phòng không thể nắm rõ nhu cầu của từng nhân viên đối với từng tệp tin cá nhân, dẫn đến việc tệp quan trọng có thể bị xóa sớm hoặc tệp rác bị giữ quá lâu làm cạn kiệt Quota.

Do đó, theo chỉ đạo trực tiếp của Human Project Owner, hệ thống chuyển đổi triệt để sang mô hình **Chính Sách Thời Hạn Do Người Tải Lên Quyết Định (Uploader-Driven File Retention Policy)**:
- **Ai tải tệp lên (Uploader / Owner), người đó nắm toàn quyền quyết định thời hạn lưu trữ (`RetentionDays`) của tệp tin đó.**
- Loại bỏ hoàn toàn quyền áp đặt thời hạn lưu trữ của Trưởng phòng (`DepartmentAdmin`) và endpoint `PUT /api/department/retention-policy`.
- Người tải lên chủ động chọn số ngày lưu trữ phù hợp khi upload hoặc nộp tài liệu (ví dụ: 7, 30, 90, 180, 365... ngày). Nếu người dùng không nhập, hệ thống áp dụng giá trị mặc định (30 ngày).
- Người tải lên có quyền chủ động gia hạn thời hạn lưu trữ (`extend-retention`) bất kỳ lúc nào nếu cần giữ tệp lâu hơn.
- Quản trị viên (`TenantAdmin`) thuần túy giám sát Quota tổng thể và dọn dẹp sớm các tệp hết hạn trên toàn Tenant.

### 1.2 Mục tiêu (Goal)
1. **Trao quyền quyết định thời hạn cho Người tải lên (Uploader-Centric Ownership):** Người dùng khi tải tệp lên (qua Upload file thông thường, Multipart Upload, hoặc Nộp tài liệu kèm metadata) tự quyết định số ngày lưu trữ `RetentionDays >= 1`.
2. **Cơ chế giá trị mặc định thông minh (Sensible Default Fallback):** Nếu người tải lên không chọn số ngày lưu trữ, hệ thống tự động gán giá trị mặc định an toàn (mặc định 30 ngày cấu hình trong `appsettings.json`), bảo đảm 100% tệp tin đều có mốc hết hạn `ExpiresAt` cụ thể, không xảy ra rò rỉ dung lượng vô hạn.
3. **Quyền chủ động gia hạn của Chủ sở hữu (Retention Extension):** Cho phép người tải lên gia hạn thêm ngày lưu trữ bất kỳ lúc nào qua lệnh `POST /api/files/{id}/extend-retention`.
4. **Cảnh báo trước 7 ngày gửi trực tiếp tới Người tải lên:** Tác vụ quét nền `FileRetentionMonitoringWorker` gửi thông báo cá nhân nhắc nhở người tải lên tải về sao lưu (Download/Backup) hoặc gia hạn trước khi tệp đến hạn.
5. **Xóa vĩnh viễn tự động khi đến hạn (Zero-Waste Hard Purge):** Đối với tệp tin đã chạm mốc hết hạn (`ExpiresAt <= UtcNow`), hệ thống tự động xóa vĩnh viễn trên Cloud Storage (Google Drive / S3 / MinIO) và CSDL, hoàn trả Quota ngay lập tức, không đưa vào Thùng rác.
6. **Giám sát Quota & Dọn dẹp tập trung cho TenantAdmin:** TenantAdmin truy cập trang danh sách tệp tin sắp/đã hết hạn trên toàn Tenant (`GET /api/files/expiring`) để theo dõi tình trạng Quota và thực hiện xóa dọn dẹp sớm nếu cần.

---

## 2. Actors & Permissions

| Actor / Role | Policy / Permission | Quyền hạn đối với Vòng đời Thời hạn (Retention) |
| :--- | :--- | :--- |
| **Uploader / Owner (Người tải lên)** | `file.upload`, `file.read` | **Toàn quyền quyết định thời hạn lưu trữ của tệp mình tải lên:** Nhập hoặc chọn `RetentionDays` khi tải tệp; nhận thông báo nhắc nhở trước 7 ngày khi tệp sắp hết hạn; chủ động tải về sao lưu hoặc gửi lệnh gia hạn (`extend-retention`). Có quyền tra cứu danh sách tệp sắp hết hạn của chính mình (`GET /api/files/my-expiring`). Bị từ chối (HTTP `403 Forbidden`) khi truy cập trang quản lý của TenantAdmin. |
| **DepartmentAdmin** | `department.manage`, `file.upload` | Đóng vai trò như một Uploader đối với các tệp mình tải lên. **Không còn quyền quyết định hoặc ép buộc thời hạn lưu trữ mặc định cho phòng ban** (UI/API cấu hình phòng ban bị gỡ bỏ; giữ cột DB legacy default 30). Đối với tệp nằm trong **Kho chung phòng ban (`DepartmentShared`)** thuộc phòng mình quản lý (`DepartmentId == file.DriveOwnerId`), Trưởng phòng có quyền xem chi tiết, gia hạn hoặc điều chỉnh thời hạn lưu trữ cùng với người tải lên để tránh thất thoát tài sản chung. |
| **TenantAdmin** | `tenant.admin`, `file.manage`, `storage.manage` | **Giám sát Quota & Dọn dẹp sớm:** Nhận thông báo Quota tổng hợp; truy cập trang quản trị `GET /api/files/expiring`; thực hiện xóa dọn dẹp các file hết hạn trên toàn Tenant để giải phóng dung lượng. Không can thiệp sửa thời hạn riêng lẻ của nhân viên. |
| **Background Worker** | Internal System Service | Thực thi quét định kỳ, gửi thông báo cảnh báo trước 7 ngày cho Uploader, gửi báo cáo Quota cho TenantAdmin, và tự động xóa vĩnh viễn (Permanent Purge) tệp khi chạm mốc `ExpiresAt <= UtcNow`. |

---

## 3. Functional Requirements (EARS Specifications)

### 3.1 Quyền Quyết Định Thời Hạn Của Người Tải Lên (Uploader-Decided Retention)

- **REQ-RET-01 (Event-driven):** `WHEN` người dùng thực hiện tải tệp tin lên hệ thống qua bất kỳ luồng upload nào (`UploadFileCommand`, `UploadArchiveCommand` qua `POST /api/files/upload` hoặc `POST /api/files/packages`, `BeginMultipartUploadCommand` qua `POST /api/files/upload-sessions` -> `CompleteAsync`, hoặc `UploadDocumentWithMetadataCommand` / `InitDocumentSubmissionCommand`) kèm theo tham số `RetentionDays` (số nguyên dương `1..3650`), hệ thống `SHALL` tính toán và gán thời điểm hết hạn lưu trữ cho tệp tin:
  $$\text{fileEntry.ExpiresAt} = \text{DateTimeOffset.UtcNow.AddDays(retentionDays)}$$
  Khi thay thế tệp (`ReplaceFileId != null`), nếu người dùng truyền `RetentionDays` mới thì hệ thống cập nhật lại `ExpiresAt` và reset `ExpiryWarningSentAt`/`ExpiryReminderStage` về `null`; nếu không truyền thì giữ nguyên `ExpiresAt` hiện tại. Trên Frontend, mọi thao tác upload nhanh ("Tải tệp lên", "Tải thư mục lên", kéo-thả) `SHALL` mở popup ngắn xác nhận số ngày lưu trữ (mặc định 30 ngày) trước khi gửi tệp.
- **REQ-RET-02 (Event-driven - Default Fallback):** `WHEN` người tải lên không truyền tham số `RetentionDays` hoặc truyền giá trị rỗng/null, hệ thống `SHALL` tự động áp dụng giá trị thời hạn mặc định của hệ thống (`RetentionSettings:DefaultRetentionDays`, mặc định 30 ngày):
  $$\text{fileEntry.ExpiresAt} = \text{DateTimeOffset.UtcNow.AddDays(defaultRetentionDays)}$$
  Đảm bảo 100% tệp tin trên hệ thống đều có `ExpiresAt` cụ thể, loại bỏ hoàn toàn tệp mồ côi chiếm dụng Quota vô hạn.
- **REQ-RET-03 (Unwanted):** `IF` người dùng gửi giá trị `RetentionDays` ngoài khoảng hợp lệ (`RetentionDays <= 0` hoặc `> 3650`), `THEN` hệ thống `SHALL` từ chối yêu cầu tải lên với mã lỗi HTTP `400 Bad Request` kèm thông báo: `"Số ngày lưu trữ tệp tin phải từ 1 đến 3650 ngày."`
- **REQ-RET-04 (Ubiquitous):** Khi tạo mới `FileEntry`, hệ thống `SHALL` khởi tạo `ExpiryWarningSentAt = null` và `ExpiryReminderStage = null`.
- **REQ-RET-05 (Event-driven - Retention Extension & Direct Update):** `WHEN` chủ sở hữu tệp (`OwnerId == currentUserId`), `TenantAdmin` cùng tổ chức, **hoặc** `DepartmentAdmin` của chính phòng ban sở hữu đối với tệp thuộc `DriveKind.DepartmentShared` gửi yêu cầu gia hạn qua `POST /api/files/{id}/extend-retention` (`AdditionalDays` trong `1..3650`) **hoặc** đặt lại thời hạn trực tiếp qua `PUT /api/files/{id}/retention` (`RetentionDays` trong `1..3650` hoặc `NewExpiresAt` trong tương lai tối đa 3650 ngày), hệ thống `SHALL`:
  1. Cô lập tệp theo `TenantId` của người gọi (Anti-BOLA/IDOR) và chỉ cho phép khi `Lifecycle == Active`; nếu tệp thuộc tổ chức khác → `404`/`400` không tìm thấy, nếu tệp không `Active` → `400` kèm thông báo yêu cầu khôi phục trước;
  2. Tính lại mốc hết hạn:
     - Với `extend-retention`: `ExpiresAt = (ExpiresAt > UtcNow ? ExpiresAt : UtcNow).AddDays(AdditionalDays)`;
     - Với `PUT /api/files/{id}/retention`: `ExpiresAt = UtcNow.AddDays(RetentionDays)` hoặc `NewExpiresAt` (hỗ trợ cả gia hạn lẫn rút ngắn);
  3. Đặt lại `ExpiryReminderStage = null` và `ExpiryWarningSentAt = null` để tái kích hoạt chu kỳ cảnh báo từ mốc phù hợp;
  4. Ghi `AuditLog` với `Action = "ExtendFileRetention"` hoặc `"UpdateFileRetention"`;
  5. Trả về kết quả HTTP `200 OK` kèm thời điểm hết hạn mới.
  Endpoints được định tuyến tại `POST /api/files/{id}/extend-retention` và `PUT /api/files/{id}/retention`.

---

### 3.2 Tác Vụ Quét Nền, Cảnh Báo Kép & Tự Động Xóa Vĩnh Viễn Khi Đến Hạn

- **REQ-RET-06 (Ubiquitous):** Hệ thống `SHALL` duy trì background worker `FileRetentionMonitoringWorker` chạy định kỳ (`RetentionSettings:CheckIntervalMinutes`) để rà soát tệp sắp hết hạn (gửi cảnh báo) và tệp đã đến hạn (chuyển vào Thùng rác) trên toàn hệ thống. Các mốc cảnh báo cấu hình tại `RetentionSettings:ReminderStages` (mặc định `[7, 3, 1]`).
- **REQ-RET-07 (Event-driven - Multi-stage reminder):** `WHEN` worker quét cảnh báo, worker `SHALL`:
  1. Lọc thô tại DB: `f.Lifecycle == Active && !f.IsDeleted && f.ExpiresAt > UtcNow && f.ExpiresAt <= UtcNow.AddDays(maxStage) && (f.ExpiryReminderStage == null || f.ExpiryReminderStage > minStage)`;
  2. Với mỗi tệp, tính `daysRemaining` và xác định **mốc gấp nhất** `M` trong `ReminderStages` sao cho `daysRemaining <= M`; chỉ gửi khi `ExpiryReminderStage == null` hoặc `ExpiryReminderStage > M`. Nhờ đó mỗi tệp chỉ nhận đúng một cảnh báo cho mỗi mốc, và tệp có thời hạn rất ngắn không bị nhận dồn nhiều mốc cùng lúc.
- **REQ-RET-08 (Event-driven - Notification dispatch):** `WHEN` phát hiện tệp cần cảnh báo, worker `SHALL`:
  1. **Chủ sở hữu (Owner):** tạo một `Notification` In-App gom nhóm theo người (`Type = FileExpiring`, `RelatedFileId` = tệp khi chỉ có 1 tệp), và gửi **một email gom nhóm (1 email/người)** liệt kê các tệp sắp hết hạn; thời gian hiển thị theo `RetentionSettings:DisplayTimeZone` (mặc định `Asia/Ho_Chi_Minh`).
  2. **TenantAdmin:** gửi thông báo digest tổng hợp (`Type = FileExpiring`, `RelatedFileId = null`) với số liệu tổng thật của Tenant; giới hạn tần suất theo `RetentionSettings:AdminDigestIntervalHours` (mặc định 24h) để tránh spam.
  3. Ghi `Notification` và cập nhật `ExpiryReminderStage = M`, `ExpiryWarningSentAt = UtcNow` trong **cùng một transaction** (idempotent, chống gửi trùng khi worker khởi động lại). SignalR/email gửi best-effort **sau khi commit**.
- **REQ-RET-09 (State-driven - Bin on Expiry):** `WHILE` tệp ở `FileLifecycle.Active` và `ExpiresAt <= UtcNow` **và đã được nhắc ít nhất một lần** (`ExpiryReminderStage != null` và `ExpiryWarningSentAt <= UtcNow - MinHoursAfterLastReminderBeforeBin`, mặc định 24h), worker `SHALL`:
  1. Chuyển trạng thái tệp sang `FileLifecycle.Binned`, đặt `IsDeleted = true`, `DeletedAt = UtcNow`, `DeletedByUserId = null` (hệ thống), tăng `AuthorizationVersion`, `ActiveSearchGenerationId = null` (mirror luồng Thùng rác chuẩn `DriveTrashService`).
  2. Phát outbox `DocumentBinned` (idempotency key cố định `expire-bin:{fileId}:{version}`) để gỡ khỏi search index; gỡ các link chia sẻ phòng ban của tệp.
  3. Ghi `AuditLog` với `Action = "FileExpiredMovedToTrash"`.
  4. Gửi `Notification` (`Type = FileExpiredBinned`, `RelatedFileId`) + email gom nhóm cho Owner, nêu rõ thời điểm sẽ bị xóa vĩnh viễn.
  Hệ thống `SHALL NOT` xóa tệp vật lý và `SHALL NOT` hoàn Quota ở bước này. Việc xóa vĩnh viễn + hoàn Quota do `TrashPurgeWorker` thực hiện sau `DriveDefaults.TrashRetentionDays` (30 ngày). Worker `SHALL` bỏ qua tệp nằm trong thư mục đang bị khóa bàn giao (handover lock).
- **REQ-RET-09b (Event-driven - Restore expired file):** `WHEN` một tệp đã hết hạn được khôi phục từ Thùng rác (`Binned → Active`), hệ thống `SHALL` gia hạn tạm `ExpiresAt = UtcNow + DriveDefaults.RestoreGraceDays` (7 ngày) và reset `ExpiryReminderStage`/`ExpiryWarningSentAt` về null, để tệp không bị đưa lại Thùng rác ngay chu kỳ kế tiếp.
- **REQ-RET-10 (Ubiquitous):** Quá trình quét nền `SHALL` xử lý theo từng lô (tối đa 500 file/batch), dùng `AsNoTracking()` cho truy vấn đọc và `ExecuteUpdateAsync` cho cập nhật cờ, có chỉ mục phù hợp để tránh nghẽn RAM/khóa bảng.

---

### 3.3 Truy Vấn Danh Sách Tệp Sắp Hết Hạn (Expiring Files Query - TenantAdmin Only)

- **REQ-RET-11 (Event-driven):** `WHEN` TenantAdmin gửi yêu cầu `GET /api/files/expiring` (`GetExpiringFilesQuery`), hệ thống `SHALL` trích xuất `TenantId` của người gọi từ `ICurrentUserService` để cô lập dữ liệu và chỉ trả về danh sách các tệp tin thuộc Tenant của họ.
- **REQ-RET-12 (Unwanted):** `IF` người gọi không có vai trò `TenantAdmin` (ví dụ: `Employee`, `DepartmentAdmin`), `THEN` hệ thống `SHALL` từ chối yêu cầu với HTTP `403 Forbidden` kèm thông báo: `"Chỉ Quản trị viên tổ chức (TenantAdmin) mới có quyền truy cập phân hệ quản lý tệp tin sắp hết hạn."`
- **REQ-RET-13 (Event-driven):** Hệ thống `SHALL` hỗ trợ lọc theo:
  - `DepartmentId`: Lọc theo phòng ban của người sở hữu.
  - `DaysThreshold` (mặc định 7 ngày): Lọc các file hết hạn trong vòng $X$ ngày tới.
  - `IsExpired`: Lọc riêng các file đã chính thức quá hạn (`ExpiresAt < UtcNow`).
  - Phân trang (`PageNumber`, `PageSize`) và sắp xếp tăng dần theo `ExpiresAt`.

---

### 3.4 Thao Tác Xóa Cứng Tệp Tin Hết Hạn Sớm (Permanent Deletion — TenantAdmin)

- **REQ-RET-14 (Event-driven):** `WHEN` TenantAdmin rà soát danh sách tệp tin hết hạn tại `GET /api/files/expiring` và quyết định dọn dẹp sớm giải phóng Quota, hệ thống `SHALL` cho phép thực thi lệnh xóa vĩnh viễn thông qua endpoint sẵn có `DELETE /api/files/{id}/permanent` (`PermanentDeleteFileCommand`).
- **REQ-RET-15 (Event-driven):** `WHEN` lệnh xóa vĩnh viễn được thực thi thành công, hệ thống `SHALL`:
  1. Chuyển trạng thái tệp tin sang `FileLifecycle.Purging`.
  2. Tiêu hủy tệp tin vật lý trên Cloud Storage (Google Drive / OneDrive / S3 / Local).
  3. Lập tức gọi `UploadQuota.ReleaseAsync` để hoàn trả đúng số bytes dung lượng cho Tenant, Phòng ban và Người dùng.
  4. Ghi `AuditLog` với `Action = "PermanentDelete"`.

---

### 3.5 Truy Vấn Tệp Sắp Hết Hạn Của Cá Nhân (My Expiring Files Query - Uploader / Owner)

- **REQ-RET-16 (Event-driven):** `WHEN` người dùng gửi yêu cầu `GET /api/files/my-expiring` (`GetMyExpiringFilesQuery`), hệ thống `SHALL` trích xuất `currentUserId` và `currentTenantId` từ token qua `ICurrentUserService`, và chỉ trả về danh sách các tệp tin `Active` sắp/đã hết hạn do chính người dùng đó sở hữu (`OwnerId == currentUserId`).
- **REQ-RET-17 (Ubiquitous):** Hệ thống `SHALL NOT` cho phép người dùng xem tệp tin sắp hết hạn của người dùng khác qua endpoint này (Anti-BOLA/IDOR 100%). Người dùng được quyền tải xuống trực tiếp, gửi lệnh gia hạn (`extend-retention`), hoặc xóa vào Thùng rác.

---

## 4. Non-Functional Requirements (NFR)

- **NFR-SEC-01 (Security - Multi-Tenant Isolation):** Toàn bộ truy vấn danh sách file sắp hết hạn và lệnh xóa hàng loạt bắt buộc phải kiểm tra điều kiện `TenantId == currentTenantId`. Tuyệt đối không cho phép TenantAdmin của tổ chức này xem hoặc xóa file của tổ chức khác (Anti-BOLA/IDOR).
- **NFR-PERF-01 (Performance - Batch Processing & Throttling):** Worker quét nền phải chia lô (Chunk size 500 records), sử dụng truy vấn `AsNoTracking()` có chỉ mục (`Index`) phù hợp trên CSDL (`TenantId`, `Lifecycle`, `ExpiresAt`, `ExpiryWarningSentAt`) để thời gian thực thi không vượt quá 5 giây trên 100,000 bản ghi.
- **NFR-DATA-01 (Data Lifecycle & Quota Guarantee - Bin then Purge):** Người tải lên nhận cảnh báo ở các mốc 7/3/1 ngày. Khi chạm mốc `ExpiresAt <= UtcNow`, tệp chuyển vào Thùng rác (giữ nguyên vật lý + Quota); sau 30 ngày `TrashPurgeWorker` xóa vĩnh viễn và hoàn Quota 100% không rò rỉ. Trong 30 ngày đó Quota vẫn bị tính — đây là đánh đổi có chủ đích để có cửa sổ khôi phục an toàn.
- **NFR-REL-01 (Reliability - Idempotent Notifications):** Mỗi mốc cảnh báo chỉ phát sinh đúng 01 thông báo cho mỗi tệp; `Notification` và `ExpiryReminderStage` được ghi trong cùng transaction nên worker khởi động lại giữa chừng không gây gửi trùng. Digest cho TenantAdmin giới hạn tần suất theo `AdminDigestIntervalHours`.

---

## 5. Data Model & Schema Changes

### 5.1 Thực thể `FileEntry`
```csharp
public class FileEntry : BaseEntity
{
    // ... các trường hiện có ...

    // CÁC TRƯỜNG RETENTION DO NGƯỜI TẢI LÊN QUYẾT ĐỊNH:
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset? ExpiryWarningSentAt { get; set; } // thời điểm nhắc gần nhất
    public int? ExpiryReminderStage { get; set; }            // mốc đã nhắc gần nhất: 7/3/1, null = chưa nhắc
}
// Notification: bổ sung Guid? RelatedFileId để FE điều hướng tới tệp.
// NotificationType: thêm FileExpiring = 5, FileExpiredBinned = 6.
```

### 5.2 Cấu Hình Hệ Thống (appsettings.json)
```json
"RetentionSettings": {
  "WarningDaysBeforeExpiry": 7,
  "CheckIntervalMinutes": 1,
  "DefaultRetentionDays": 30,
  "ReminderStages": [ 7, 3, 1 ],
  "MinHoursAfterLastReminderBeforeBin": 24,
  "DisplayTimeZone": "Asia/Ho_Chi_Minh",
  "AdminDigestIntervalHours": 24
}
```
> `RestoreGraceDays` (7) và `TrashRetentionDays` (30) là hằng số miền trong `DriveDefaults`.

### 5.3 Chỉ mục CSDL (Migration `AddRetentionReminderStages`)
```sql
-- Dashboard theo Tenant
CREATE INDEX IX_FileEntries_RetentionCheck ON FileEntries (TenantId, Lifecycle, ExpiresAt, ExpiryReminderStage);
-- Worker quét nền toàn hệ thống (không lọc TenantId)
CREATE INDEX IX_FileEntries_RetentionScan ON FileEntries (Lifecycle, IsDeleted, ExpiresAt);
-- Backfill: tệp đã nhắc theo mô hình cũ coi như đã nhắc mốc 7
UPDATE FileEntries SET ExpiryReminderStage = 7 WHERE ExpiryWarningSentAt IS NOT NULL AND ExpiryReminderStage IS NULL;
```

---

## 6. Data Contracts, Commands & Queries

### 6.1 Command: Gia hạn thời gian lưu trữ tệp (Uploader / Owner)
```csharp
public record ExtendFileRetentionCommand(Guid FileId, int AdditionalDays) : IRequest<Result<DateTimeOffset>>;
// HTTP Endpoint: POST /api/files/{id}/extend-retention
```

### 6.2 Query: Danh Sách Tệp Tin Sắp Hết Hạn (TenantAdmin Only)
```csharp
public record GetExpiringFilesQuery : IRequest<Result<PaginatedList<ExpiringFileDto>>>
{
    public Guid? DepartmentId { get; init; }
    public int DaysThreshold { get; init; } = 7;
    public bool OnlyExpired { get; init; } = false;
    public int PageNumber { get; init; } = 1;
    public int PageSize { get; init; } = 20;
}
```

### 6.3 Query: Tệp Sắp Hết Hạn Của Cá Nhân (Uploader / Owner)
```csharp
public record GetMyExpiringFilesQuery : IRequest<Result<List<MyExpiringFileDto>>>;
// HTTP Endpoint: GET /api/files/my-expiring
```

### 6.4 Thao Tác Xóa Tệp Tin Hết Hạn Sớm (TenantAdmin)
```csharp
public record PermanentDeleteFileCommand(Guid FileId, string IdempotencyKey) : IRequest<MutationReceipt>;
// HTTP Endpoint: DELETE /api/files/{id}/permanent
```

---

## 7. Acceptance Criteria (BDD / Gherkin)

### Scenario 1: Người dùng tải tệp tin và chủ động chọn thời hạn lưu trữ
- **Given** người dùng `NguyenVanA` đăng nhập vào hệ thống.
- **When** người dùng tải lên tệp `TaiLieuNghienCuu.pdf` kèm tham số `RetentionDays = 180`.
- **Then** tệp tin được lưu thành công vào CSDL.
- **And** trường `FileEntry.ExpiresAt` được gán bằng `UtcNow + 180 ngày`.
- **And** trường `FileEntry.ExpiryWarningSentAt` có giá trị `null`.

### Scenario 2: Người dùng tải tệp tin không chọn thời hạn (Áp dụng mặc định)
- **Given** người dùng `NguyenVanA` tải lên tệp `BaoCaoNhanh.xlsx` không truyền `RetentionDays`.
- **When** yêu cầu tải lên được xử lý thành công.
- **Then** hệ thống tự động gán `RetentionDays = 30` (từ cấu hình hệ thống).
- **And** `FileEntry.ExpiresAt` được gán bằng `UtcNow + 30 ngày`.

### Scenario 3: Người dùng chủ động gia hạn thời hạn lưu trữ
- **Given** tệp tin `TaiLieuNghienCuu.pdf` của `NguyenVanA` có hạn đến ngày mai.
- **When** `NguyenVanA` gửi yêu cầu gia hạn qua `POST /api/files/{id}/extend-retention` với `AdditionalDays = 90`.
- **Then** hệ thống cộng thêm 90 ngày vào `ExpiresAt`.
- **And** trường `ExpiryWarningSentAt` được đặt lại về `null`.
- **And** nhật ký `AuditLog` ghi nhận hành động `ExtendFileRetention`.

### Scenario 4: Quét nền gửi cảnh báo theo mốc 7/3/1 ngày
- **Given** tệp `BaoCaoNhanh.xlsx` còn 5 ngày nữa hết hạn và `ExpiryReminderStage == null`.
- **When** `FileRetentionMonitoringWorker` quét.
- **Then** hệ thống gửi cảnh báo mốc 7 cho `NguyenVanA` (In-App + 1 email gom nhóm) và đặt `ExpiryReminderStage = 7`, `ExpiryWarningSentAt = now`.
- **And** tạo digest tổng hợp cho `TenantAdmin` (nếu chưa gửi trong 24h).
- **When** chu kỳ sau, tệp còn 2 ngày.
- **Then** hệ thống gửi tiếp cảnh báo mốc 3 (vì `2 <= 3` và stage hiện tại là 7) và đặt `ExpiryReminderStage = 3`; không gửi lại mốc 7.

### Scenario 4b: Tệp thời hạn rất ngắn không bị nhận dồn nhiều mốc
- **Given** tệp mới tải lên còn đúng 2 ngày là hết hạn, `ExpiryReminderStage == null`.
- **When** worker quét.
- **Then** chỉ gửi đúng cảnh báo mốc 3 (mốc gấp nhất mà `2 <= mốc`), không gửi đồng thời cả 7/3/1.

### Scenario 5: Tự động chuyển tệp vào Thùng rác khi hết hạn
- **Given** tệp `BaoCaoNhanh.xlsx` đã quá hạn (`ExpiresAt <= UtcNow`), đã được nhắc ít nhất 1 lần và cách lần nhắc cuối ≥ 24h.
- **When** `FileRetentionMonitoringWorker` quét.
- **Then** tệp chuyển sang `FileLifecycle.Binned` (vào Thùng rác), phát outbox `DocumentBinned`, gỡ link chia sẻ.
- **And** hệ thống **không** xóa tệp vật lý và **không** hoàn Quota ở bước này.
- **And** `AuditLog` ghi `FileExpiredMovedToTrash`; Owner nhận thông báo `FileExpiredBinned` kèm ngày sẽ xóa vĩnh viễn.
- **And** sau 30 ngày, `TrashPurgeWorker` xóa vĩnh viễn và hoàn Quota.

### Scenario 6: Khôi phục tệp đã hết hạn từ Thùng rác
- **Given** tệp đã hết hạn và đang ở Thùng rác (`Binned`).
- **When** người dùng khôi phục tệp (`Binned → Active`).
- **Then** `ExpiresAt = UtcNow + 7 ngày` (RestoreGraceDays) và `ExpiryReminderStage`/`ExpiryWarningSentAt` reset về null, tệp không bị đưa lại Thùng rác ngay.

### Scenario 7: Chặn gia hạn xuyên tổ chức
- **Given** tệp thuộc tổ chức `T1`.
- **When** người dùng của tổ chức `T2` gọi `extend-retention` với đúng `FileId` của tệp đó.
- **Then** hệ thống trả lỗi (không tìm thấy trong phạm vi Tenant của người gọi), không gia hạn.

---

## 8. Out of Scope (Các Hạng Mục Ngoài Phạm Vi)

- Trưởng phòng (`DepartmentAdmin`) áp đặt thời hạn lưu trữ chung cho cả phòng ban (đã bị loại bỏ theo chỉ đạo).
- Tự động nhận diện nội dung văn bản (OCR / AI) để tự đề xuất thời gian hết hạn lưu trữ.
- Khôi phục tệp tin sau khi đã bị `TrashPurgeWorker` xóa vĩnh viễn (hết 30 ngày trong Thùng rác).
- Số mốc cảnh báo tùy biến theo từng tệp/người dùng (hiện cấu hình chung toàn hệ thống qua `ReminderStages`).

---

## 9. Feature Lock

```markdown
- Locked scope: Uploader-Driven File Retention & Expiration Lifecycle (Người tải lên tự quyết định RetentionDays khi upload; giá trị mặc định 30 ngày nếu không nhập; chủ sở hữu có quyền gia hạn; quét nền gửi thông báo trước 7 ngày nhắc backup/gia hạn; tự động xóa vĩnh viễn khi hết hạn hoàn Quota ngay lập tức; TenantAdmin quản trị danh sách file hết hạn và dọn dẹp sớm).
- Deferred work: AI Auto-Classification for Retention, Email Delivery Dispatcher.
- Change path: /sdd-update --feature=file-retention-lifecycle --artifact=spec --bump=major --reason="Switch from Department-Based to Uploader-Driven Retention per Human Owner direction"
- Lock boundary: Feature-level retention subsystem; không phá vỡ logic Storage & Quota của luồng Upload hiện có.
```

---

## 10. Change Impact Record

```markdown
- Changed intent, requirement, architecture, or task assumption (v3.0.0):
  1. Cảnh báo nhiều mốc 7/3/1 ngày thay cho 1 lần trước 7 ngày (REQ-RET-07/08); thêm FileEntry.ExpiryReminderStage.
  2. Hết hạn → Binned (REQ-RET-09) thay cho Hard Purge; xóa vĩnh viễn + hoàn Quota do TrashPurgeWorker sau 30 ngày; thêm REQ-RET-09b khôi phục.
  3. Siết Anti-BOLA/IDOR cho extend-retention và sửa route FE↔BE (REQ-RET-05).
  4. Email gom nhóm + digest giới hạn tần suất + giờ VN; thêm NotificationType FileExpiring/FileExpiredBinned và Notification.RelatedFileId.
  5. Default retention đọc từ cấu hình cho cả UploadFile và Multipart.
- Feature Lock boundary affected: Thay đổi hành vi hết hạn (bin thay vì purge) và cơ chế cảnh báo, vẫn trong Uploader-Driven Retention.
- Material state-change classification: Major business rule change & schema addition.
- Downstream artifacts invalidated: CONTEXT.md, PLAN.md, TASKS.md (đồng bộ v3.0.0).
- Required trace, test, and sync actions: Migration AddRetentionReminderStages; unit test ExtendDocumentRetention (5 case PASS); build backend 0 lỗi.
- Review follow-up: Architecture & Security Review Mandatory.
```

---

## 11. AI Recommendation & Human Final Review

### AI Agent Recommendation
- **Status:** `PENDING HUMAN REVIEW`
- **Assessment:** SPEC.md v3.1.0 cô đọng hoàn toàn sang Uploader-Driven Retention theo quyết định ngày 2026-11-30 của Human Project Owner:
  1. Giữ nguyên cột DB `Departments.RetentionDays` dạng legacy shadow column (default 30), gỡ bỏ toàn bộ API (`PUT /api/department/retention-policy`), tham số `SetupDepartment.RetentionDays` và UI cấu hình phòng ban.
  2. Mở rộng `FileUploadSession.RetentionDays`, `UploadArchiveCommand`, `BeginMultipartUploadCommand`, `POST /api/files/upload`, `POST /api/files/packages`, `POST /api/files/upload-sessions` và FE pre-upload confirmation popup để 100% đường upload do người tải lên tự chọn thời hạn (1..3650 ngày, mặc định 30).
  3. Bổ sung `PUT /api/files/{id}/retention` hỗ trợ đặt lại / rút ngắn / chọn ngày cụ thể và cho phép `DepartmentAdmin` quản lý thời hạn file trong `DepartmentShared` của phòng mình.
- **Next Step:** Human Reviewer phê duyệt `SPEC.md` v3.1.0.

### Human Final Review
- **Status:** `PENDING`
- **Reviewer:** Authorized Human Reviewer
- **Decision:** PENDING — Chờ review sau triển khai v3.1.0.
- **Timestamp:** 2026-11-30T00:20:00+07:00
