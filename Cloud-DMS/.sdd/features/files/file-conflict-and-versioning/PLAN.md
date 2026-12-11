# SDD Phase 2: Architecture Planning — File Conflict Resolution & Version History Management (PLAN.md)

- **Feature Slug:** `files/file-conflict-and-versioning`
- **Module:** `Core Document Management / Storage, Versioning & Disaster Recovery Subsystem`
- **Version:** `1.1.0`
- **Status:** `PENDING HUMAN REVIEW`
- **Plan Reference:** `PLAN.md` (v1.1.0 — `UPDATED FOR REVIEW`)
- **Spec Depth Baseline:** `DETAILED`
- **Risk Posture:** `MEDIUM-HIGH`
- **Review Route:** `Architecture & Security Review Mandatory`
- **Decision Owner:** Tech Lead & Security Lead (@arch-board)

---

## 1. Architecture Profile Reference & Bindings

- **Backend Runtime & Framework:** .NET 8.0, C# 12, ASP.NET Core Web API
- **Persistence:** Entity Framework Core 8.0, Pomelo MySQL Provider (`AppDbContext`)
- **Design Pattern:** Clean Architecture, CQRS (MediatR In-Process Composition), Optimistic Concurrency / Atomic CAS, Domain Outbox Pattern, Result Pattern, Two-Tier Quota Accounting
- **Frontend Workspace:** React 19, TypeScript 5.7, Vite 8.3, Tailwind CSS v4, Lucide React, Axios, Motion (`Cloud-DMS-FE/`)
- **Solution & Assemblies:**
  - `Cloud-DMS/dotnet-clean-architecture-cqrs-starter.sln`
  - `src/CleanArchCqrs.Domain/` (`FileEntry`, `FileContentVersion`, `StorageProvider`, `FileSearchGeneration`, `FilePreviewArtifact`, `DocumentOutboxMessage`)
  - `src/CleanArchCqrs.Application/` (`UploadFileCommand`, `BeginMultipartUploadCommand`, `GetFileVersionsQuery`, `RollbackFileVersionCommand`, `DownloadFileVersionQuery`, `UploadQuota`)
  - `src/CleanArchCqrs.Infrastructure/` (`DocumentReconciliationWorker`, `DocumentIndexProcessor`, `GoogleDriveStorageService`, `StorageServiceFactory`)
  - `src/CleanArchCqrs.API/` (`FilesController.cs`, `DocumentsController.cs`)
  - `Cloud-DMS-FE/src/` (`GoogleDriveUploadWidget.tsx`, `FileConflictModal.tsx`, `VersionHistoryModal.tsx`, `fileNameUtils.ts`, `driveApi.ts`, `DepartmentFilesView.tsx`, `UserPortal.tsx`, `SharedStoreView.tsx`)
- **Gate Status:** `PASSED` (Toàn bộ binding về HTTP, Persistence, Validation, Storage Adapters, Frontend Tools và Test harness đã được xác thực trong Architecture Profile).

---

## 2. Architectural Approach & Core Invariants

Bản kế hoạch kiến trúc được hoàn thiện dựa trên các nguyên tắc thiết kế cốt lõi:

### 2.1. Giải quyết Xung đột Trùng tên Tệp (Google Drive UX Pattern)
- **Kiểm tra trước khi tải lên (Pre-Upload Conflict Detection):** Khi người dùng kéo thả hoặc chọn tệp tải lên tại bất kỳ màn hình nào (`DepartmentFilesView`, `UserPortal`, `SharedStoreView`), hệ thống đối chiếu với danh sách tệp hiện hữu trong thư mục hiện tại.
- **Hộp thoại Xung đột Thông minh (`FileConflictModal.tsx`):**
  1. **Thay thế (Replace):** Đính kèm `replaceFileId = existingFile.id`. Giữ nguyên File ID, toàn bộ Metadata DSpace và Link chia sẻ. File mới trở thành Phiên bản mới ($v2$). File cũ được chuyển thành Phiên bản cũ ($v1$) trong lịch sử.
  2. **Giữ cả hai (Keep Both):** Tự động sinh tên mới theo chuẩn Google Drive/Windows: `ten_tep (1).ext`, `ten_tep (2).ext` và tải lên như một tệp độc lập.
  3. **Tùy chọn Áp dụng cho tất cả:** Xử lý hàng loạt khi tải lên nhiều file cùng lúc.
- **Chốt chặn an toàn phía Server (Server-Side Auto-Rename Guard):** Trong `UploadFileCommandHandler`, nếu phát hiện race condition (2 người cùng upload file trùng tên đồng thời mà không có cờ `replaceFileId`), Server tự động hậu tố hóa `(1)` trước khi insert vào CSDL, loại bỏ 100% khả năng tạo ra các file trùng tên nằm cạnh nhau trong database.

### 2.2. Cơ chế Quota 2 Tầng (Two-Tier Quota Architecture)
Hệ thống phân định rạch ròi 2 cấp độ Quota nhằm bảo vệ tối đa quyền lợi người dùng nhưng vẫn kiểm soát chặt chẽ dung lượng hạ tầng:
1. **Tầng 1 - Quota Logic (Người dùng / Phòng ban / Doanh nghiệp):**
   - Chỉ tính dung lượng của **Phiên bản hiện tại (`Current Version`)**.
   - Khi thực hiện Thay thế file, dung lượng file cũ được **HOÀN TRẢ NGAY LẬP TỨC** khỏi Quota của Người dùng/Phòng ban:
     $$\Delta\text{Quota} = \text{SizeBytes mới} - \text{SizeBytes cũ}$$
   - Người dùng **không bao giờ bị tính dung lượng đúp (2 lần)** và có thể sử dụng ngay dung lượng vừa được hoàn trả.
2. **Tầng 2 - Quota Vật lý Hạ tầng (Storage Provider Staging Quota):**
   - Trong 60 phút đệm, file cũ vẫn nằm trên Cloud Storage (Google Drive / S3). Dung lượng này được ghi nhận vào `StorageProvider.StagingUsedBytes` và `FileContentVersion.RetainedStagingBytes`.
   - Đây là dung lượng đệm của hệ thống (Staging Budget), không ảnh hưởng đến hạn mức công việc của người dùng.
   - Hết 60 phút, Worker gọi `DeleteObjectAsync()` xóa file vật lý trên Cloud Storage và reset `StagingUsedBytes` về 0.

### 2.3. Nguyên tắc An toàn Tuyệt đối khi Kho Lưu Trữ (Google Drive) Đầy (Fail-Safe Upload)
- **Không bao giờ xóa file cũ trước khi file mới lên an toàn:** Để chống mất trắng dữ liệu khi xảy ra sự cố mạng hoặc lỗi upload, hệ thống luôn đẩy file mới lên Cloud Storage thành công rồi mới ghi nhận thay thế.
- **Bảo vệ toàn vẹn dữ liệu khi Google Drive chạm trần:** Nếu tài khoản Google Drive bị đầy (100%), Google trả về lỗi `403 storageQuotaExceeded`. Hệ thống sẽ bắt lỗi và thông báo rõ ràng cho người dùng, **đồng thời giữ nguyên 100% file cũ**, không làm mất mát bất kỳ byte dữ liệu nào.

### 2.5. Mô Hình Phân Quyền Sở Hữu Tuyệt Đối (Strict Ownership Model)
Theo chỉ đạo dứt khoát từ Human Project Owner:
1. **Quyền tải lên thư mục (Folder Upload Permission):**
   - **Thư mục của ai thì CHỈ NGƯỜI ĐÓ mới được quyền tải tệp lên (`folder.OwnerId == currentUserId`).**
   - Người dùng khác (dù trong cùng phòng ban) không được phép upload tệp vào thư mục không thuộc sở hữu của mình, ngăn chặn hoàn toàn việc can thiệp chéo hoặc upload rác vào cây thư mục của nhau.
2. **Quyền Khôi phục Phiên bản (Rollback Permission):**
   - **Tài liệu do ai tải lên thì CHỈ NGƯỜI ĐÓ mới có quyền Khôi phục (Rollback) (`file.OwnerId == currentUserId`).**
   - Người khác không thể bấm nút Khôi phục phiên bản trên tài liệu của người tạo, loại bỏ triệt để nguy cơ đồng nghiệp hoặc người khác rollback nhầm làm mất dữ liệu của chủ sở hữu.
   - Giao diện: Nếu người đang xem không phải là `file.OwnerId`, nút "Khôi phục" sẽ tự động ẩn hoặc vô hiệu hóa.
   - Backend API: `RollbackFileVersionCommandHandler` kiểm tra chặt chẽ `if (file.OwnerId != currentUserId) return Result.Failure("Chỉ người tải lên tài liệu mới có quyền khôi phục phiên bản.");`

---

## 3. Sơ đồ Luồng Nghiệp vụ (Data Flow Diagrams)

### 3.1. Luồng Tải Lên & Xử Lý Xung Đột Tên Tệp

```mermaid
sequenceDiagram
    autonumber
    actor User as Người dùng / Admin
    participant View as DepartmentFilesView / UserPortal
    participant Modal as FileConflictModal
    participant Widget as GoogleDriveUploadWidget
    participant API as FilesController
    participant Handler as UploadFileCommandHandler
    participant DB as MySQL (AppDbContext)
    participant Cloud as Cloud Storage (Google Drive / S3)

    User->>View: Chọn / Kéo thả tệp "kien_truc.docx"
    View->>View: Quét danh sách file trong thư mục hiện tại
    alt Tên tệp đã tồn tại trong thư mục
        View->>Modal: Mở FileConflictModal("kien_truc.docx")
        User->>Modal: Chọn phương án xử lý
        alt Lựa chọn: "Thay thế" (Replace)
            Modal->>Widget: Enqueue upload kèm { replaceFileId: existingId }
        else Lựa chọn: "Giữ cả hai" (Keep Both)
            Modal->>View: Tự động đổi tên "kien_truc (1).docx"
            Modal->>Widget: Enqueue upload tệp mới "kien_truc (1).docx"
        end
    else Tên tệp chưa tồn tại
        View->>Widget: Enqueue upload bình thường
    end

    Widget->>API: POST /api/files/upload (Form data kèm replaceFileId nếu có)
    API->>Handler: Send(UploadFileCommand)
    Handler->>Cloud: Tải file mới lên Google Drive / S3
    alt Cloud Storage bị đầy (Quota Exceeded)
        Cloud-->>Handler: Error 403 Storage Quota Exceeded
        Handler-->>API: 422 Unprocessable (Lưu giữ nguyên file cũ, báo lỗi rõ ràng)
        API-->>Widget: Hiển thị lỗi kho lưu trữ đầy
    else Tải lên Cloud thành công
        alt Có replaceFileId (Luồng Thay thế)
            Handler->>DB: INSERT FileContentVersion (Lưu snapshot file cũ ở version hiện tại)
            Handler->>DB: UPDATE FileEntry (DocumentVersion++, StorageKey mới, SizeBytes mới)
            Handler->>DB: Hoàn trả Quota cũ và trừ Quota mới: ΔQuota = New - Old
            Handler->>DB: Chuyển dung lượng cũ vào StorageProvider.StagingUsedBytes
            Handler->>DB: INSERT DocumentOutboxMessage (DocumentContentChanged)
        else Không có replaceFileId (Tệp mới)
            Handler->>DB: Server Guard: Check trùng DB -> Tự động gắn (1) nếu phát hiện race condition
            Handler->>DB: INSERT FileEntry mới
            Handler->>DB: Trừ Quota dung lượng tệp mới
        end
        DB-->>Handler: Commit DbTransaction
        Handler-->>API: 200 OK (FileEntryDto)
        API-->>Widget: Cập nhật hoàn tất 100%
        Widget-->>View: Refresh danh sách tệp
    end
```

### 3.2. Luồng Lịch Sử Phiên Bản & Khôi Phục Sự Cố (Disaster Recovery Rollback)

```mermaid
sequenceDiagram
    autonumber
    actor User as Người dùng / Admin
    participant Menu as DocumentContextMenu
    participant Modal as VersionHistoryModal
    participant API as FilesController
    participant Handler as RollbackFileVersionCommandHandler
    participant DB as MySQL (AppDbContext)
    participant Worker as DocumentReconciliationWorker

    User->>Menu: Click chuột phải -> Chọn "Lịch sử phiên bản"
    Menu->>Modal: Mở VersionHistoryModal(fileId)
    Modal->>API: GET /api/files/{id}/versions
    API->>DB: SELECT * FROM FileContentVersions WHERE FileId = id ORDER BY DocumentVersion DESC
    DB-->>API: Danh sách versions (kèm PhysicalStorageDeletedAt, SizeBytes, CreatedAt)
    API-->>Modal: 200 OK [v3 (bản hiện tại), v2 (có thể khôi phục), v1 (đã giải phóng vật lý)]

    alt Người dùng muốn tải về bản cũ (v2)
        User->>Modal: Bấm "Tải về bản này"
        Modal->>API: GET /api/files/{id}/versions/2/download
        API-->>Modal: File binary stream v2
    else Người dùng muốn Khôi phục (Rollback về v2)
        User->>Modal: Bấm "Khôi phục bản này"
        Modal->>Modal: Hiển thị hộp thoại xác nhận khôi phục
        User->>Modal: Xác nhận khôi phục
        Modal->>API: POST /api/files/{id}/versions/2/rollback
        API->>Handler: Send(RollbackFileVersionCommand)
        Handler->>DB: Kiểm tra v2.PhysicalStorageDeletedAt == null
        alt File vật lý v2 đã bị worker dọn dẹp (PhysicalStorageDeletedAt != null)
            Handler-->>API: 400 Bad Request (CANNOT_ROLLBACK_PURGED_VERSION)
        else File vật lý v2 còn nguyên vẹn trên Cloud
            Handler->>DB: INSERT FileContentVersion (Lưu v3 hiện tại vào lịch sử)
            Handler->>DB: UPDATE FileEntry (DocumentVersion = 4, StorageKey = v2.ObjectKey, SizeBytes = v2.SizeBytes)
            Handler->>DB: Điều chỉnh Quota delta
            Handler->>DB: INSERT DocumentOutboxMessage (Kích hoạt re-index tìm kiếm)
            DB-->>Handler: Commit DbTransaction
            Handler-->>API: 200 OK
            API-->>Modal: 200 OK
            Modal-->>User: Toast "Khôi phục thành công về nội dung phiên bản 2!"
        end
    end

    Note over Worker,DB: Sau 60 phút đệm:
    Worker->>DB: Quét các version cũ có CreatedAt < UtcNow - 60 phút
    Worker->>Cloud: Xóa vĩnh viễn tệp vật lý cũ trên Cloud Storage
    Worker->>DB: Thu hồi StorageProvider.StagingUsedBytes về 0 và gán PhysicalStorageDeletedAt = UtcNow
```

---

## 4. REQ-to-Component Mapping

| Requirement ID | Nghiệp vụ chi tiết | Component đảm nhiệm | Layer & Path | State Change Category |
| :--- | :--- | :--- | :--- | :--- |
| **REQ-VCONF-01** | Kiểm tra trùng tên tệp trước khi upload trong cùng thư mục | `fileNameUtils.ts`, `DepartmentFilesView.tsx`, `UserPortal.tsx`, `SharedStoreView.tsx` | Frontend Presentation | `none` |
| **REQ-VCONF-02** | Hộp thoại chọn "Thay thế" hoặc "Giữ cả hai `(1)`" | `FileConflictModal.tsx` | Frontend Component | `none` |
| **REQ-VCONF-03** | Tự động sinh tên `name (1).ext`, `name (2).ext` không trùng | `generateUniqueFileName` trong `fileNameUtils.ts` | Frontend Utility | `none` |
| **REQ-VCONF-04** | Backend tiếp nhận `replaceFileId` cho cả upload nhỏ và chunked | `UploadFileCommand.cs`, `UploadFileCommandHandler.cs`, `FilesController.cs` | Application / API | `business-data mutation` |
| **REQ-VCONF-05** | Server-side Safe Guard: Tự động đổi tên nếu trùng mà không có replace flag | `UploadFileCommandHandler.cs` | Application UseCase | `business-data mutation` |
| **REQ-VCONF-06** | Lưu vết lịch sử phiên bản (`FileContentVersions`) và tăng `DocumentVersion` | `MultipartUploadService.cs`, `UploadFileCommandHandler.cs` | Infrastructure / Application | `business-data mutation` |
| **REQ-VCONF-07** | Cơ chế hoàn Quota User ngay lập tức & chuyển Quota đệm sang `StagingUsedBytes` | `UploadQuota.cs`, `MultipartUploadService.cs` | Application Domain Service | `business-data mutation` |
| **REQ-VCONF-08** | API lấy danh sách phiên bản tệp: `GET /api/files/{id}/versions` | `GetFileVersionsQuery.cs`, `GetFileVersionsQueryHandler.cs`, `FilesController.cs` | Application / API | `none` (Read-only) |
| **REQ-VCONF-09** | API khôi phục phiên bản cũ: `POST /api/files/{id}/versions/{version}/rollback` | `RollbackFileVersionCommand.cs`, `RollbackFileVersionCommandHandler.cs` | Application UseCase | `business-data mutation` |
| **REQ-VCONF-10** | API tải tệp phiên bản cũ: `GET /api/files/{id}/versions/{version}/download` | `DownloadFileVersionQuery.cs`, `DownloadFileVersionQueryHandler.cs` | Application / API | `none` (Read-only stream) |
| **REQ-VCONF-11** | Giao diện Lịch sử phiên bản (Modal danh sách, huy hiệu, nút khôi phục) | `VersionHistoryModal.tsx`, `DocumentContextMenu.tsx`, `useDocumentModals.ts` | Frontend Presentation | `none` |
| **REQ-VCONF-12** | Tiến trình Background dọn dẹp vật lý sau 60 phút & giải phóng `StagingUsedBytes` | `DocumentIndexProcessor.cs` (Kế thừa nguyên bản, không sửa đổi logic lõi) | Infrastructure Worker | `external side effect` |

---

## 5. Components & File Path Breakdown

### 5.1. Frontend Components (`Cloud-DMS-FE/src/`)
1. **`src/utils/fileNameUtils.ts`** (Tạo mới):
   - `checkFileNameConflict(file: File, existingFiles: Array<{ name: string }>)`: Phát hiện tệp trùng tên trong thư mục hiện tại.
   - `generateUniqueFileName(baseName: string, existingNames: string[])`: Tìm hậu tố `(1)`, `(2)` chưa tồn tại.
2. **`src/components/upload/FileConflictModal.tsx`** (Tạo mới):
   - Modal bo góc mềm `rounded-2xl`, màu trắng sáng chuẩn Google Drive.
   - So sánh tệp trùng: Tên tệp, dung lượng file hiện có vs file mới tải lên, ngày cập nhật.
   - 2 nút lựa chọn: **"Thay thế"** (Replace) và **"Giữ cả hai"** (Keep both).
   - Checkbox *"Áp dụng cho tất cả tệp còn lại"* khi tải lên nhiều file cùng lúc.
3. **`src/features/document-submission/components/VersionHistoryModal.tsx`** (Tạo mới):
   - Modal hiển thị danh sách toàn bộ các phiên bản của tài liệu.
   - Hiển thị từng phiên bản: Bản hiện tại ($v3$), bản cũ ($v2, v1$), ngày giờ, dung lượng, mã băm SHA-256 rút gọn.
   - Huy hiệu trạng thái vật lý:
     + Xanh lá: `Có thể khôi phục` (tệp vật lý còn nguyên trong thời gian đệm).
     + Màu xám: `Đã giải phóng vật lý` (đã quá thời gian đệm, chỉ còn metadata audit).
   - Nút hành động: **"Tải về bản này"** và **"Khôi phục bản này"** (kèm hộp thoại xác nhận).
4. **`src/features/document-submission/components/DocumentContextMenu.tsx`** & **`useDocumentModals.ts`**:
   - Bổ sung menu item **"Lịch sử phiên bản"** (Icon `History` từ `lucide-react`).
   - Mở `VersionHistoryModal` khi click.
5. **`src/services/driveApi.ts`**:
   - `getFileVersions(fileId: string): Promise<FileVersionDto[]>`.
   - `rollbackFileVersion(fileId: string, version: number): Promise<void>`.
   - `downloadFileVersion(fileId: string, version: number): Promise<Blob>`.
   - Cập nhật `uploadFiles` cho phép truyền `replaceFileId?: string`.
6. **Tích hợp Pre-upload Check vào các màn hình chính**:
   - `src/features/department-admin/views/DepartmentFilesView.tsx`
   - `src/features/user/views/UserPortal.tsx`
   - `src/features/user/views/SharedStoreView.tsx`

### 5.2. Backend Application & Domain (`Cloud-DMS/src/`)
1. **Domain Layer**:
   - Tái sử dụng 100% entity `FileEntry`, `FileContentVersion` và `StorageProvider`. Không cần migration đổi schema DB.
2. **Application Layer (`CleanArchCqrs.Application/Features/Files/`)**:
   - **`UploadFileCommand`**: Bổ sung `public Guid? ReplaceFileId { get; init; }`.
   - **`UploadFileCommandHandler`**:
     + Khi có `ReplaceFileId`: Thực hiện versioning: Lưu snapshot vào `FileContentVersions`, tăng `DocumentVersion++`, bù trừ Quota người dùng, ghi outbox `DocumentContentChanged`.
     + Khi không có `ReplaceFileId` (Server Guard): Kiểm tra tồn tại trong cùng thư mục `(TenantId, FolderId, Name)`. Nếu trùng, tự động gắn hậu tố `(1)` trước khi insert.
   - **`Features/Files/Queries/GetFileVersions/`**:
     + `GetFileVersionsQuery(Guid FileId)` & Handler: Query từ `FileContentVersions` chiếu sang DTO, trả về cờ `canRollback = (PhysicalStorageDeletedAt == null)`.
   - **`Features/Files/Commands/RollbackFileVersion/`**:
     + `RollbackFileVersionCommand(Guid FileId, long TargetVersion)` & Handler:
       * Kiểm tra quyền: Chỉ duy nhất chủ sở hữu tệp (`file.OwnerId == currentUserId`) mới có quyền Rollback.
       * Đảm bảo `PhysicalStorageDeletedAt == null`.
       * Thực hiện CAS Optimistic Concurrency: Tạo version mới $N+1$ mang nội dung của version mục tiêu, điều chỉnh Quota delta, ghi outbox message để re-index tìm kiếm.
   - **`Features/Files/Queries/DownloadFileVersion/`**:
     + `DownloadFileVersionQuery(Guid FileId, long TargetVersion)` & Handler: Tải về stream của phiên bản cũ cụ thể.
3. **API Layer (`CleanArchCqrs.API/Controllers/FilesController.cs`)**:
   - Mở rộng `POST /api/files/upload`: Nhận thêm `[FromForm] Guid? replaceFileId`.
   - Thêm `GET /api/files/{id:guid}/versions`.
   - Thêm `POST /api/files/{id:guid}/versions/{version:long}/rollback`.
   - Thêm `GET /api/files/{id:guid}/versions/{version:long}/download`.

---

## 6. Performance & Security Assessment (MANDATORY GATE)

### 6.1. EF Core Performance Risks (`/efcore-performance-reviewer`)
| Rule | Component | Risk | Mitigation | Spec Impact |
| :--- | :--- | :--- | :--- | :--- |
| **[N+1]** | `GetFileVersionsQueryHandler` | Khi query danh sách phiên bản có thể bị N+1 nếu include user/creator theo từng version | Truy vấn trực tiếp `FileContentVersions` bằng phép chiếu DTO `.Select(v => new FileVersionDto { ... })` không dùng Navigation lazy loading. | `REQ-VCONF-08` |
| **[CAS]** | `RollbackFileVersionCommandHandler` | Xung đột đồng thời khi 2 người cùng bấm rollback hoặc 1 người đang upload thay thế trong lúc người khác rollback | Sử dụng Optimistic Locking dựa trên `file.DocumentVersion` hoặc `file.AuthorizationVersion` trong lệnh UPDATE `WHERE DocumentVersion = @expectedVersion`. | `REQ-VCONF-09` |
| **[ROUNDTRIP]** | `UploadFileCommandHandler` (Replace path) | Gọi nhiều lệnh riêng lẻ gây roundtrip thừa đến MySQL | Gom nhóm các thao tác ghi `FileContentVersions`, `Update FileEntry` và `Add OutboxMessage` trong cùng 1 DbContext transaction duy nhất. | `REQ-VCONF-04` |
| **[PAGE]** | `GetFileVersionsQueryHandler` | Một file có thể có quá nhiều phiên bản nếu bị thay thế liên tục | Giới hạn tối đa 50 phiên bản gần nhất `Take(50)` sắp xếp `DocumentVersion DESC`. | `REQ-VCONF-08` |

### 6.2. API Security Risks (OWASP A01–A10) (`/api-security-auditor`)
| OWASP | Endpoint/Adapter | Risk | Mitigation | Spec Impact |
| :--- | :--- | :--- | :--- | :--- |
| **[A01]** Broken Access Control | `POST /api/files/{id}/versions/{v}/rollback` | Người dùng thường thuộc phòng ban khác có thể đoán `fileId` để khôi phục trái phép tệp của phòng ban khác | Kiểm tra quyền nghiêm ngặt trong UseCase: **Chỉ DUY NHẤT chủ sở hữu tệp (`file.OwnerId == currentUserId`)** mới có quyền bấm và gọi API Rollback. | `REQ-VCONF-09` |
| **[A01]** Broken Access Control | `GET /api/files/{id}/versions/{v}/download` | Bị rò rỉ phiên bản cũ nhạy cảm qua ID enumeration | Bắt buộc xác thực quyền tải tệp đối với phiên bản cũ tương tự như quyền tải bản hiện tại. | `REQ-VCONF-10` |
| **[A04]** Insecure Design | `UploadFileCommandHandler` (Replace path) | Thay thế file có thể bypass quét virus ClamAV | Toàn bộ luồng tải file mới đều bắt buộc đi qua `IVirusScannerService.ScanAsync` trước khi cập nhật metadata và database. | `REQ-VCONF-04` |
| **[A05]** Security Misconfiguration | `GET /api/files/{id}/versions` | Trả về lộ thông tin `ObjectKey` nội bộ S3/MinIO/Google Drive cho client | DTO `FileVersionDto` tuyệt đối không bao gồm `ObjectKey` hay connection credentials của Cloud Storage; chỉ trả `versionNumber`, `sizeBytes`, `createdAt`, `canRollback`. | `REQ-VCONF-08` |

### 6.3. Persistence Performance Risks (`/sql-performance-tuner`)
| Rule | Adapter/Query | Risk | Mitigation | Spec Impact |
| :--- | :--- | :--- | :--- | :--- |
| **[INDEX]** | `FileContentVersions` query | Query theo `(TenantId, FileId)` có thể bị table scan nếu thiếu index | Bảng `FileContentVersions` đã có Composite Index trên `(TenantId, FileId, DocumentVersion)`. Query sử dụng đúng thứ tự cột của Index. | `REQ-VCONF-08` |
| **[LOCK]** | `FileEntry` update | Khóa dòng kéo dài trong lúc đang upload lên Google Drive/S3 | Tách biệt hoàn toàn: Tải file lên Cloud Storage hoàn tất trước, sau đó mới mở DbTransaction để cập nhật `FileEntry` và `FileContentVersions`, thời gian giữ DB lock < 5ms. | `REQ-VCONF-04` |

### 6.4. Trust Boundary & Security Findings (`/security-audit`)
| Boundary | Flow | Risk | Mitigation | Spec Impact |
| :--- | :--- | :--- | :--- | :--- |
| Client $\to$ API | `POST /api/files/upload` (replaceFileId) | Client gửi `replaceFileId` trỏ vào một file đã bị xóa vĩnh viễn hoặc thuộc tenant khác | Kiểm tra `file.TenantId == currentTenantId && !file.IsDeleted`. Nếu không hợp lệ, trả về 404/403 ngay lập tức. | `REQ-VCONF-04` |
| API $\to$ Storage | Download bản cũ | Gọi download vào file vật lý đã bị dọn dẹp vật lý (`PhysicalStorageDeletedAt != null`) | Kiểm tra cờ `PhysicalStorageDeletedAt` trước khi gọi `IStorageService.DownloadFileAsync`. Nếu đã bị xóa, trả `410 Gone`. | `REQ-VCONF-10` |

---

## 7. Consistency Map & Verification Commands

| Requirement | Plan Component | Expected Task | Exact Verification Command | Post-code Review Trigger |
| :--- | :--- | :--- | :--- | :--- |
| **REQ-VCONF-01..03** | `fileNameUtils.ts`, `FileConflictModal.tsx` | Task 1: Tiện ích xung đột & Modal FE | `npm --prefix Cloud-DMS-FE run build` | Frontend UI verification |
| **REQ-VCONF-04..07** | `UploadFileCommand`, `UploadFileCommandHandler` | Task 2: Backend Replace, Two-Tier Quota & Safe Guard | `dotnet build src/CleanArchCqrs.API/CleanArchCqrs.API.csproj --configuration Release --no-restore -m:1` | Backend Architecture audit |
| **REQ-VCONF-08..10** | Versioning Queries/Commands & FilesController | Task 3: Backend Versioning & Rollback APIs | `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore` | Unit & Integration testing |
| **REQ-VCONF-11** | `VersionHistoryModal.tsx`, `DocumentContextMenu.tsx` | Task 4: Giao diện Lịch sử & Rollback FE | `npm --prefix Cloud-DMS-FE run build` | End-to-end flow check |

---

## 8. Technical Risks & Mitigations

1. **Rủi ro 1: Google Drive / Cloud Storage bị đầy (100% Quota)**
   - *Mô tả:* Khi Google Drive hết chỗ, nếu xóa file cũ trước thì rớt mạng sẽ mất cả 2 file.
   - *Mitigation:* Nguyên tắc **Fail-Safe Upload**: Đẩy file mới lên Google Drive thành công trước rồi mới ghi nhận thay thế. Nếu Google Drive báo đầy (`403 storageQuotaExceeded`), dừng ngay lập tức và bảo toàn nguyên vẹn 100% file cũ, thông báo rõ ràng cho người dùng.
2. **Rủi ro 2: Khôi phục phiên bản sau khi file vật lý đã bị Background Worker xóa (404 S3)**
   - *Mô tả:* Người dùng bấm Rollback về phiên bản cũ v1, nhưng worker đã dọn sạch file vật lý cũ trên Cloud sau 60 phút.
   - *Mitigation:* Kiểm tra trường `PhysicalStorageDeletedAt`. Nếu khác `null`, API từ chối ngay lập tức với mã lỗi `CANNOT_ROLLBACK_PURGED_VERSION`. Trên UI, nút Khôi phục bị disable và có badge `Đã giải phóng vật lý` kèm tooltip giải thích rõ ràng.
3. **Rủi ro 3: Sai lệch Quota khi Thay thế tệp khác dung lượng**
   - *Mô tả:* File mới có dung lượng khác file cũ. Nếu không tính Quota chuẩn, tenant sẽ bị trừ sai hạn mức.
   - *Mitigation:* Cơ chế **Two-Tier Quota**: Hoàn trả ngay dung lượng file cũ cho Quota người dùng, chỉ tính dung lượng file mới. File cũ chuyển sang quota đệm tạm thời `StagingUsedBytes` của hệ thống.

---

## 9. Phê duyệt & Kế hoạch Thực hiện

### 4 Bước triển khai tiếp theo:
- **Bước 1 (Frontend):** Tạo `fileNameUtils.ts`, dựng `FileConflictModal.tsx`, tích hợp pre-upload check vào `DepartmentFilesView.tsx`, `UserPortal.tsx`, `SharedStoreView.tsx`.
- **Bước 2 (Backend):** Mở rộng `UploadFileCommand` nhận `ReplaceFileId`, cập nhật `UploadFileCommandHandler` (lưu snapshot phiên bản, tăng `DocumentVersion`, bù trừ Quota, cài Server Guard auto-rename `(1)`).
- **Bước 3 (Backend APIs & Frontend UI):**
  - Viết 3 API: `GET /api/files/{id}/versions`, `POST /api/files/{id}/versions/{v}/rollback`, `GET /api/files/{id}/versions/{v}/download`.
  - Dựng `VersionHistoryModal.tsx`, thêm mục "Lịch sử phiên bản" vào `DocumentContextMenu.tsx`.
- **Bước 4 (Kiểm thử & Đóng gói):** Chạy build FE (`npm run build`) và BE (`dotnet build`), kiểm thử kịch bản Thay thế, Giữ cả hai, và Khôi phục phiên bản.

---

## 10. AI Agent Recommendation & Human Final Review

### AI Agent Recommendation
- **Status:** `PENDING HUMAN REVIEW`
- **Scope:** Toàn bộ giải pháp xử lý xung đột tệp trùng tên (Modal, Auto-rename `(1)`) và quản lý lịch sử phiên bản / khôi phục sự cố (Version History Modal, Backend Versioning & Rollback APIs, Quota 2 tầng, Fail-Safe Google Drive).
- **Inherited Depth:** `DETAILED`
- **Architecture Approach:** Tuân thủ Clean Architecture, CQRS MediatR, Optimistic CAS Concurrency, bảo toàn 100% metadata và link chia sẻ khi thay thế, bù trừ Quota chính xác, chống mất dữ liệu khi kho lưu trữ đầy.
- **Performance & Security Summary:** Gate Decision: `PASSED` (0 critical risk).
- **Required Human Decision:** Phê duyệt Kế hoạch kiến trúc (PLAN.md) để bắt đầu thực thi code.

### Human Final Review
- **Status:** `PENDING HUMAN REVIEW`
- **Decision:** `<Chờ Human Reviewer duyệt: APPROVE>`
- **Reviewer:** `<Người phê duyệt>`
- **Reviewed at:** `<Thời điểm duyệt>`
- **Follow-up:** `<Bắt đầu thực thi Bước 1..4>`
