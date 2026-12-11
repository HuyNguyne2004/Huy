# SDD Phase 2: Architecture Plan — Offboard Employee & Data Handover (Phương án A: Read-Only Snapshot)

> **2026-11-29 v2.0.0 amendment:** Đồng bộ với SPEC v2.0.0 (`APPROVED & LOCKED`). Thay đổi kiến trúc nằm ở [mục 8](#8-v200-delta--cô-lập-lâu-dài-thông-báo-và-nhãn-người-tiếp-nhận). Mục 1–6 giữ làm lịch sử; các dòng đã lỗi thời được đánh dấu tại chỗ.
>
> Implementation follow-up (2026-11-01): [Folder-sharing integration](FOLDER-SHARING-INTEGRATION.md)
> supersedes the per-file `FileShare` insertion details below for future handovers with one inherited
> Viewer folder grant. The Read-Only Snapshot business policy and historical review record remain intact.

- **Feature Slug:** `offboard-employee`
- **Module:** `UserLifecycle`
- **Version:** `2.0.0`
- **Status:** `APPROVED`
- **Inherited Depth:** `DETAILED`
- **Spec Reference:** [SPEC.md](SPEC.md) (v2.0.0, `APPROVED & LOCKED`)
- **Context Reference:** [CONTEXT.md](CONTEXT.md)
- **Core Engine Reference:** `CleanArchCqrs.Application.Common.Interfaces.IDataHandoverEngine` (Đã hoàn thiện & 32/32 tests PASS)
- **Architecture Profile:** `.NET 8 / EF Core 8 / MySQL Clean Architecture + CQRS + MediatR + FluentValidation`
- **Performance & Security Reviewers:** `efcore-performance-reviewer` & `api-security-auditor` (Tối ưu hóa toàn diện)

---

## 1. Architectural Approach & Design Patterns

### 1.1. Mô hình "Vỏ riêng — Ruột chung" (Separation of Concerns & DRY)
Kiến trúc tuân thủ triệt để mô hình **"Vỏ riêng — Ruột chung"**:
- **Cỗ máy Ruột chung (`IDataHandoverEngine`):** Đã được hiện thực hoàn chỉnh và kiểm thử toàn diện tại `CleanArchCqrs.Infrastructure.Services.DataHandoverEngine`:
  - `RevokeUserAccessAsync(...)`: Khóa tài khoản (`IsActive = false`), tăng `AuthorizationVersion++`, thu hồi RefreshTokens, hủy upload session pending và giải phóng QuotaReservation.
  - `TransferUserAssetsAsync(...)`: Chuyển giao toàn bộ cây thư mục và file sang `DriveKind.DepartmentShared` (`DriveOwnerId = DepartmentId`), gom vào thư mục cô lập `[Bàn giao] {Tên nhân sự} - {yyyy-MM-dd}`, duyệt cây theo từng tầng (Level-by-level BFS chống N+1), bảo lưu liên kết chia sẻ nội bộ outgoing, thu hồi incoming shares, và phát sinh outbox event `DocumentPermissionsChanged`.
- **Lớp Vỏ Nghiệp vụ Riêng (`OffboardEmployeeCommandHandler`):**
  - Đóng vai trò là **Bộ điều phối nghiệp vụ mỏng (Thin Orchestrator)** cho cấp Nhân viên phòng ban:
    1. Kiểm tra thẩm quyền Caller: Phải là `DepartmentAdmin` trực tiếp (`Caller.DepartmentId == Employee.DepartmentId`) hoặc `TenantAdmin`.
    2. Chống IDOR và vi phạm ranh giới phòng ban / tổ chức.
    3. Xác thực điều kiện nhân viên nghỉ việc: Phải có vai trò `Employee`, đang `IsActive = true`.
    4. Xác định người tiếp nhận / kịch bản:
       - **Kịch bản 1 (Đồng nghiệp cùng phòng):** Kiểm tra `TargetUser` cùng phòng ban, giữ nguyên vai trò `Employee` (không thăng chức).
       - **Kịch bản 2 (Trưởng phòng Custody):** Chỉ định Trưởng phòng quản trị thư mục tại Kho chung.
       - **Kịch bản 3 (Mời nhân sự mới qua Gmail):** Tạo `User` mới (vai trò `Employee`, `IsActive = false`), sinh token mời 48 giờ bằng mật mã an toàn (`RandomNumberGenerator`) và gửi Gmail.
    5. ~~Thu hồi 100% Quota cá nhân người cũ hoàn trả về Quỹ phòng ban qua `TransferOwnerAsync`.~~ *(Lỗi thời — thay bằng `QuotaAllocationService.ReclaimEmployeeAsync`: phần chưa dùng về quỹ phòng ban, phần đã dùng sang hạn mức Kho chung. Xem SPEC EARS-10 v2.0.0.)*
    6. ~~Sinh `FileShare(CanRead = true, ...)` từng file.~~ *(Lỗi thời — thay bằng một `ResourceGrant` Viewer kế thừa trên Thư mục Bàn giao, xem [FOLDER-SHARING-INTEGRATION.md](FOLDER-SHARING-INTEGRATION.md).)*
    7. Ghi nhận `AuditLog` loại `OFFBOARD_EMPLOYEE`.

---

## 2. Tối Ưu Hóa Hiệu Năng EF Core (`efcore-performance-reviewer`)

Dựa trên chuẩn hóa từ `efcore-performance-reviewer`, Handler áp dụng các pattern tối ưu sau:

1. **[ROUNDTRIP] Gộp truy vấn Preflight kiểm tra User (Single Roundtrip):**
   - Thay vì query 2 lần riêng biệt cho `employee` và `targetUser`, gộp vào 1 truy vấn `Where(u => u.Id == employeeId || u.Id == targetUserId)` nạp đồng thời cả 2 user cùng danh sách `UserRoles` và `Role`.
2. **[PROJ] Tận dụng `AsNoTracking()` cho các truy vấn kiểm tra tồn tại:**
   - Kiểm tra trùng email người mới: Dùng `_context.Users.AsNoTracking().AnyAsync(u => u.Email == normalizedEmail)`.
3. **[N+1] Bulk Insert cho quyền Chỉ đọc của Người tiếp nhận:**
   - Khi cấp quyền đọc các file bàn giao cho `targetUser` (đồng nghiệp), thực hiện bulk tạo `FileShare` theo lô (Chunk 200) thay vì lặp qua từng file gây N+1 query.
4. **[THIN HANDLER] Giữ Handler mỏng (Thin Handler Pattern):**
   - Handler chỉ điều phối các preflight checks và gọi các service chuyên trách (`_dataHandoverEngine`, `_quotaAllocationService`), không chứa vòng lặp CSDL phức tạp.
5. **[MEMORY] Tận dụng kết quả trả về từ `TransferAssetsResult`:**
   - Sử dụng trực tiếp `result.TransferredFilesCount`, `result.TransferredBytes`, `result.TransferredFoldersCount` do Core Engine đã tính toán in-memory, triệt tiêu hoàn toàn các lệnh `COUNT()` và `SUM()` phát sinh thêm.

---

## 3. Tối Ưu Hóa Bảo Mật API & OWASP (`api-security-auditor`)

Tuân thủ nghiêm ngặt chuẩn an ninh OWASP Top 10 và Architecture Profile:

1. **[A01 Broken Access Control / IDOR Prevention]:**
   - **SEC-01 (Cross-Tenant Guard):** Kiểm tra `caller.TenantId == request.TenantId` và `employee.TenantId == request.TenantId`. Nếu có sự sai lệch, lập tức ghi AuditLog `SecurityTamperingAttempt` và trả về `403 Forbidden`.
   - **SEC-02 (Cross-Department Guard):** Nếu caller là `DepartmentAdmin`, kiểm tra bắt buộc `caller.DepartmentId == employee.DepartmentId`. Từ chối `403 Forbidden` nếu thao tác chéo phòng ban.
   - **SEC-03 (Target Department Isolation):** Nếu `TargetUserId` là đồng nghiệp, bắt buộc `targetUser.DepartmentId == employee.DepartmentId`.
   - **SEC-04 (Role Integrity):** Tuyệt đối không thăng chức `TargetUser` lên `DepartmentAdmin`; giữ nguyên `UserRoles` hiện có. Cấm offboard tài khoản mang role `DepartmentAdmin` hoặc `TenantAdmin` qua endpoint này (buộc dùng endpoint offboard Trưởng phòng).
   - **SEC-05 (Self-Handover Guard):** Nghiêm cấm `EmployeeId == TargetUserId`.
2. **[A02 Cryptographic Failures & Zero-Day Revocation]:**
   - **SEC-06 (Tức thì 0 giây):** Tăng `employee.AuthorizationVersion++` trong transaction, ép middleware từ chối Access Token cũ ngay lập tức.
   - **SEC-07 (Crypto Token 48h):** Token mời nhân viên mới sử dụng chuỗi ngẫu nhiên mật mã 64 ký tự hex (`RandomNumberGenerator.GetBytes(32)`), không dùng chuỗi suy đoán được, thời hạn chính xác 48 giờ.
3. **[A03 Injection & Input Sanitization]:**
   - **SEC-08:** `HandoverReason` bị giới hạn tối đa 500 ký tự; `NewEmployeeEmail` được chuẩn hóa (`Trim().ToLowerInvariant()`) và kiểm tra regex RFC 5322.
4. **[A04 Insecure Design / Anti-Abuse (EARS-24 - Phương án A)]:**
   - **SEC-09 (Read-Only Snapshot Enforcement):**
     - Thư mục Bàn giao đặt trong `DriveKind.DepartmentShared`. Theo kiến trúc phân quyền của `DriveAccessService.EnsureCanManageAsync`, nhân viên thường (`Employee`) không có quyền Manage trên `DepartmentShared`.
     - Người tiếp nhận chỉ nhận quyền `FileShare(CanRead = true, CanWrite = false, CanDelete = false)`.
     - Khi người tiếp nhận cố tình gửi lệnh Upload tệp hoặc sửa xóa vào Thư mục Bàn giao, hệ thống chặn đứng với mã lỗi `403 Forbidden` (`EARS-24`).
     - Người tiếp nhận muốn làm tiếp bắt buộc phải Sao chép (Copy) sang Kho cá nhân (`DriveKind.Personal`) của mình (lúc này mới tính Quota cá nhân người tiếp nhận).
5. **[A09 Logging & Audit Failures]:**
   - **SEC-10:** Ghi nhận `AuditLog` chi tiết: Action = `OFFBOARD_EMPLOYEE`, ghi rõ Caller, Employee bị khóa, Target nhận bàn giao, kịch bản bàn giao, số files, số bytes, và lý do bàn giao.

---

## 4. REQ-to-Component Mapping

| Requirement (SPEC EARS) | Trách nhiệm Component | File thực thi theo Clean Architecture |
| :--- | :--- | :--- |
| **EARS-01, 02, 03, 04** (Zero-Day Revocation & Cleanup) | `IDataHandoverEngine.RevokeUserAccessAsync` | `CleanArchCqrs.Application/Common/Interfaces/IDataHandoverEngine.cs`<br/>`CleanArchCqrs.Infrastructure/Services/DataHandoverEngine.cs` |
| **EARS-05, 06, 07, 08** (Bàn giao về Kho chung & Bảo lưu Shares) | `IDataHandoverEngine.TransferUserAssetsAsync` | `CleanArchCqrs.Application/Common/Interfaces/IDataHandoverEngine.cs`<br/>`CleanArchCqrs.Infrastructure/Services/DataHandoverEngine.cs` |
| **EARS-10, 11** (Thu hồi Quota: phần chưa dùng về quỹ phòng ban, phần đã dùng sang Kho chung; bảo toàn Quota người nhận) | `QuotaAllocationService.ReclaimEmployeeAsync` (đã có, không sửa) | `CleanArchCqrs.Application/Features/Quota/Allocation/QuotaAllocationService.cs` |
| **EARS-26** (v2.0.0 — Từ chối xác nhận tiếp nhận tại Kho chung) | `ConfirmHandoverReceiptCommandHandler` | `CleanArchCqrs.Application/Features/Drive/Commands/ConfirmHandoverReceipt/ConfirmHandoverReceiptCommand.cs`, `CleanArchCqrs.Application/Features/Drive/HandoverMessages.cs` |
| **EARS-27** (v2.0.0 — Thông báo người tiếp nhận) | `OffboardEmployeeCommandHandler` (post-commit) + `ISystemNotifier` + `NotificationType` | `.../OffboardEmployee/OffboardEmployeeCommandHandler.cs`, `CleanArchCqrs.Application/Common/Interfaces/ISystemNotifier.cs`, `CleanArchCqrs.Infrastructure/Services/SystemNotifier.cs`, `CleanArchCqrs.Domain/Enums/NotificationType.cs` |
| **EARS-28** (v2.0.0 — Nhãn nhận biết) | `DriveChildrenReader` + `FolderDto`; FE `DriveView`, `SharedStoreView`, `EmployeeSharedStoreView` | `CleanArchCqrs.Application/Features/Drive/Services/DriveChildrenReader.cs`, `CleanArchCqrs.Application/Features/Drive/DTOs/FolderDto.cs`, `Cloud-DMS-FE/src/features/user/views/DriveView.tsx`, `Cloud-DMS-FE/src/features/user/types/folder.types.ts`, `Cloud-DMS-FE/src/features/department-admin/views/SharedStoreView.tsx` |
| **EARS-12, 13, 14** (3 Kịch bản tiếp nhận & Phân quyền Read-only) | `OffboardEmployeeCommandHandler` | `CleanArchCqrs.Application/Features/UserLifecycle/Commands/OffboardEmployee/OffboardEmployeeCommandHandler.cs` |
| **EARS-16 -> 23** (Validation & Security Guards) | `OffboardEmployeeCommandValidator` & Handler Preflights | `CleanArchCqrs.Application/Features/UserLifecycle/Commands/OffboardEmployee/OffboardEmployeeCommandValidator.cs` |
| **EARS-24** (Chặn Ghi vào Thư mục Bàn giao Chỉ đọc - Phương án A) | `DriveAccessService` & `UploadFileCommandHandler` | `CleanArchCqrs.Application/Features/Drive/Services/DriveAccessService.cs` |
| **EARS-15** (Audit Trail) | `AuditLog` persistence trong Handler transaction | `CleanArchCqrs.Application/Features/UserLifecycle/Commands/OffboardEmployee/OffboardEmployeeCommandHandler.cs` |
| **API Endpoints** | Controller Endpoints | `CleanArchCqrs.API/Controllers/Department/DepartmentEmployeesController.cs`<br/>`CleanArchCqrs.API/Controllers/Tenant/TenantEmployeesController.cs` |

---

## 5. Data Flow Diagram (Sau Tối Ưu Hóa)

```mermaid
sequenceDiagram
    autonumber
    actor Caller as DepartmentAdmin / TenantAdmin
    participant API as DepartmentEmployeesController
    participant Val as OffboardEmployeeCommandValidator
    participant Handler as OffboardEmployeeCommandHandler
    participant Engine as IDataHandoverEngine
    participant QuotaSvc as QuotaAllocationService
    participant DB as MySQL Database (DbContext)
    participant Email as IEmailService

    Caller->>API: POST /api/department/employees/offboard (Payload)
    API->>Val: Validate request parameters (XOR target, email format, reason length)
    Val-->>API: Validation OK
    API->>Handler: MediatR.Send(OffboardEmployeeCommand)

    rect rgb(245, 248, 255)
    note over Handler, DB: Transaction IsolationLevel.ReadCommitted
    Handler->>DB: Single Preflight Query: Nạp đồng thời Employee & TargetUser (gộp 1 roundtrip)
    Handler->>Handler: Validate IDOR, Tenant, Department, Role (chống Privilege Escalation)
    
    Handler->>Engine: 1. RevokeUserAccessAsync(employeeId)
    Engine->>DB: IsActive = false, AuthVersion++, xóa Tokens, abort sessions, release reservations
    
    Handler->>QuotaSvc: 2. Thu hồi Quota cá nhân người cũ về Quỹ phòng ban
    QuotaSvc->>DB: TransferOwnerAsync(sourceUserId -> null, Quota phòng ban hồi phục)
    
    Handler->>Engine: 3. TransferUserAssetsAsync(DestinationDriveKind.DepartmentShared, deptId)
    Engine->>DB: Tạo [Bàn giao]..., Level-by-level update DriveKind/DriveOwnerId, Outbox events
    
    opt Nếu kịch bản là Đồng nghiệp (Kịch bản 1)
    Handler->>DB: Bulk insert FileShare(CanRead=true, CanWrite=false) cho TargetUser (Chunk 200)
    end

    opt Nếu mời nhân sự mới qua Gmail (Kịch bản 3)
    Handler->>DB: Insert User mới (Employee, IsActive=false) & InvitationToken (Crypto 48h)
    end

    Handler->>DB: 4. Ghi AuditLog ("OFFBOARD_EMPLOYEE")
    Handler->>DB: Commit Transaction
    end

    opt Post-Commit External Action
    Handler->>Email: Gửi Gmail kích hoạt tài khoản 48h (Non-blocking)
    end

    Handler-->>API: Result.Success(OffboardEmployeeResultDto)
    API-->>Caller: 200 OK (Chi tiết bàn giao Kho chung & Quota đã hoàn trả)
```

---

## 6. Verification & Test Plan

| Test Case | Mục tiêu kiểm chứng | Exact Command |
| :--- | :--- | :--- |
| **Kịch bản 1: Đồng nghiệp cùng phòng** | Bàn giao vào Kho chung, quyền Read-only qua FileShare, Quota người cũ về Quỹ phòng ban, role không đổi | `dotnet test --filter "FullyQualifiedName~OffboardEmployeeCommandHandlerTests.Handover_To_Colleague"` |
| **Kịch bản 2: Trưởng phòng Custody** | Bàn giao vào Kho chung, Trưởng phòng quản lý, kho cá nhân Trưởng phòng sạch sẽ | `dotnet test --filter "FullyQualifiedName~OffboardEmployeeCommandHandlerTests.Handover_To_DepartmentAdmin"` |
| **Kịch bản 3: Mời người mới qua Gmail** | Tạo tài khoản Employee mới, sinh token crypto 48h, gửi email | `dotnet test --filter "FullyQualifiedName~OffboardEmployeeCommandHandlerTests.Invite_New_Employee"` |
| **EARS-24: Chặn Ghi Thư mục Bàn giao** | Thử Upload vào Thư mục Bàn giao bị từ chối 403 Forbidden | `dotnet test --filter "FullyQualifiedName~OffboardEmployeeSecurityTests.Write_To_Handover_Folder_Forbidden"` |
| **Security IDOR & Cross-Dept** | Chặn thao tác chéo phòng ban / chéo tenant (403 Forbidden) | `dotnet test --filter "FullyQualifiedName~OffboardEmployeeSecurityTests.CrossDepartment_Forbidden"` |
| **Regression Suite** | Đảm bảo 100% các bài test hiện có (bao gồm 32 tests DataHandoverEngine & OffboardDeptAdmin) tiếp tục PASS | `dotnet test --filter "FullyQualifiedName~DataHandoverEngine|FullyQualifiedName~Offboard"` |

---

## 8. v2.0.0 Delta — Cô lập lâu dài, thông báo và nhãn người tiếp nhận

### 8.1. EARS-26 — Từ chối xác nhận tiếp nhận tại Kho chung
- **Component:** `ConfirmHandoverReceiptCommandHandler.Handle`.
- **Thay đổi:** Ngay sau khi nạp `folder` và kiểm tra tồn tại, nếu `folder.DriveKind == DriveKind.DepartmentShared` → `return Result.Failure(HandoverMessages.SharedNoConfirm)`. Kiểm tra này đặt **trước** mọi truy vấn quyền, gọi provider, `physicalMoveService` hay thay đổi DB, nên không có side effect.
- **Thêm hằng số:** `HandoverMessages.SharedNoConfirm = "Thư mục bàn giao tại Kho chung không có bước xác nhận tiếp nhận."`.
- **Gỡ bỏ:** Nhánh `DepartmentShared` hiện có và helper `IsDeptSharedHandoverAuthorizedAsync` (không còn dùng). Nhánh `Personal` giữ nguyên (thuộc `offboard-department-admin`, ngoài scope).
- **HTTP:** `FoldersController.ConfirmHandoverReceipt` dùng `HandleResult` → `Result.Failure` ánh xạ `400`, khớp EARS-26. Không đổi route.
- **Ngoài scope (ghi nhận):** Lỗi `ResourceGrant` dọn sau `SaveChangesAsync` và nguy cơ FK với tệp rời ở nhánh `Personal` — không sửa trong đợt này; đề xuất mở mục riêng cho feature `offboard-department-admin`.

### 8.2. EARS-27 — Thông báo người tiếp nhận
- **`NotificationType`:** thêm `HandoverReceived = 7`. Cột `Notifications.Type` lưu dạng chuỗi (`HasConversion<string>()`, `HasMaxLength(32)`); `"HandoverReceived"` = 16 ký tự → **không cần migration**.
- **`ISystemNotifier.NotifyAsync`:** thêm tham số tùy chọn `bool sendEmail = true`. `SystemNotifier` bỏ qua bước gửi email khi `sendEmail == false`. Mặc định giữ hành vi cũ cho `QuotaLockMonitor`, `StorageProviderAlertMonitor` → không breaking với caller hiện có.
- **`OffboardEmployeeCommandHandler`:** inject `ISystemNotifier?` (tùy chọn, theo pattern constructor hiện có). Sau khối coordinator/lock-monitor, trước khi gửi Gmail kích hoạt:
  ```text
  try {
      await _systemNotifier.NotifyAsync(
          [targetUser], title, content, NotificationType.HandoverReceived,
          sendEmail: scenario != EmployeeHandoverScenario.InviteNewEmployee, ct);
  } catch (Exception ex) { _logger.LogWarning(ex, ...); }
  ```
  - Nội dung: họ tên người nghỉ việc, `HandoverFolderName`, "Kho chung phòng ban", quyền "Chỉ xem" (Custody: "Trưởng phòng lưu giữ").
  - Không chứa email/PII ngoài họ tên (SEC-04 data masking).
- **Tính nguyên tử:** Notifier tự `SaveChangesAsync` sau khi transaction offboard đã commit → không ảnh hưởng NFR-TX-01. Lỗi chỉ log (EARS-27 best-effort).

### 8.3. EARS-28 — Nhãn nhận biết
- **`FolderDto`:** thêm `bool IsHandoverRecipient` và `string? HandoverRecipientName` (init, mặc định `false`/`null`) → không breaking JSON contract.
- **`DriveChildrenReader`** (chỉ khi `drive.Kind == DepartmentShared`):
  - Người xem không phải quản lý: `IsHandoverRecipient = f.IsPendingHandover && grantedFolderIds.Contains(f.Id)` (tận dụng `grantedFolderIds` đã nạp).
  - Người xem là quản lý (DeptAdmin cùng phòng / TenantAdmin interim): với các thư mục con `IsPendingHandover`, nạp một lần (1 query, không N+1) các `ResourceGrant` `Folder`/`Viewer`/`User` trên tập ID đó, join `Users` lấy `FullName`; gán `HandoverRecipientName` (nhiều người → nối bằng ", "). Không có grant → để `null`, FE hiển thị "Trưởng phòng lưu giữ".
- **FE:**
  - `folder.types.ts`, `drive.types.ts`: thêm `isHandoverRecipient?: boolean`, `handoverRecipientName?: string | null`.
  - `DriveView.tsx`: khi `driveKind === 'DepartmentShared'` và `folder.isPendingHandover` → hiển thị nhãn EARS-28 thay cho "Chờ xác nhận"; Personal giữ nhãn cũ.
  - `SharedStoreView.tsx`: không truyền `onConfirmHandover`, xóa `handleConfirmHandover` → nút xác nhận không render ở Kho chung.
  - `EmployeeSharedStoreView.tsx`: kiểm tra không truyền `onConfirmHandover` (hiện đã không truyền — xác minh lúc thực thi).

### 8.4. Data flow (v2.0.0, phần thay đổi)
```mermaid
sequenceDiagram
    autonumber
    participant Handler as OffboardEmployeeCommandHandler
    participant DB as MySQL
    participant Notifier as ISystemNotifier
    participant B as Người tiếp nhận
    participant Reader as DriveChildrenReader
    participant Confirm as ConfirmHandoverReceiptHandler

    Handler->>DB: Commit transaction offboard (không đổi)
    Handler->>Notifier: NotifyAsync([B], HandoverReceived, sendEmail = scenario != Invite)
    Notifier->>DB: Insert Notification (InApp) + SaveChanges
    Notifier-->>B: SignalR + Email (best-effort, bỏ qua email nếu Invite)
    B->>Reader: Duyệt Kho chung
    Reader-->>B: FolderDto { IsPendingHandover, IsHandoverRecipient = true }
    Note over Confirm: Bất kỳ ai gọi confirm-handover trên thư mục DepartmentShared
    Confirm-->>Confirm: return Failure(SharedNoConfirm) trước mọi side effect
```

### 8.5. Security & Performance review
- **A01:** Không mở thêm quyền; EARS-26 chỉ thu hẹp hành vi. `HandoverRecipientName` chỉ trả cho người xem là quản lý; nhân viên thường chỉ nhận cờ boolean của chính mình.
- **PII:** Thông báo chỉ chứa họ tên, không chứa email.
- **EF Core:** Nhãn cho quản lý thêm đúng 1 query có điều kiện `IN (pending folder ids)` trên trang hiện tại; nhân viên thường không thêm query.

### 8.6. Rủi ro & Rollback
| Rủi ro | Mức | Giảm thiểu |
| :--- | :--- | :--- |
| FE cũ (cache) còn nút xác nhận ở Kho chung | Thấp | Backend trả `400` rõ ràng, không mất dữ liệu |
| Rollback để lại bản ghi `Type = "HandoverReceived"` | Thấp | Giữ enum value khi rollback hoặc xóa bản ghi loại này |
| Thêm tham số `sendEmail` làm vỡ mock/test của `ISystemNotifier` | Thấp | Tham số có default; cập nhật setup Moq nếu dùng `It.IsAny` theo số tham số |
| Rò rỉ tên người tiếp nhận cho nhân viên thường | Trung bình | Chỉ gán `HandoverRecipientName` khi người xem là quản lý; có test riêng |

Rollback: revert code; không có migration DB.

### 8.7. Verification (chỉ dùng lệnh đã approved trong `.sdd/architecture-profile.md`)
| Mục tiêu | Exact Command | Trạng thái lệnh |
| :--- | :--- | :--- |
| Build API | `dotnet build src/CleanArchCqrs.API/CleanArchCqrs.API.csproj --configuration Release --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false` | Approved |
| Toàn bộ test backend (gồm test mới EARS-26/27/28 và regression nhánh Personal) | `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore` | Approved |
| FE typecheck + build | `npm --prefix Cloud-DMS-FE run build` | Approved |
| FE unit test (Vitest) | `npm --prefix Cloud-DMS-FE run test` | Approved (Huy, 2026-11-29) |
| FE lint (`tsc --noEmit`) | `npm --prefix Cloud-DMS-FE run lint` | Approved (Huy, 2026-11-29) |

Test backend dự kiến:
- `ConfirmHandoverReceiptTests`: Kho chung bị từ chối, `IsPendingHandover`/cây thư mục/grant không đổi, `physicalMoveService` và `DeleteFolderAsync` không được gọi; các test Personal hiện có vẫn PASS.
- `OffboardEmployee*Tests`: thông báo `HandoverReceived` đúng người nhận ở 3 kịch bản; kịch bản 3 gọi `sendEmail: false`; notifier ném lỗi → offboard vẫn `Success`.
- `SystemNotifierTests` (nếu có, hoặc thêm): `sendEmail: false` không gọi `IEmailService`.
- `DriveQueryHandlerTests`: Viewer nhận `IsHandoverRecipient = true`; nhân viên khác không thấy thư mục; quản lý nhận `HandoverRecipientName`; nhân viên thường không nhận tên.

---

## Change Impact Record v2.0.0
- **Changed intent, requirement, architecture, or task assumption:** Đồng bộ PLAN với SPEC v2.0.0: EARS-26 (từ chối xác nhận tại Kho chung), EARS-27 (thông báo), EARS-28 (nhãn), EARS-10 (mô tả đúng `ReclaimEmployeeAsync`). Đánh dấu lỗi thời các mô tả `TransferOwnerAsync` 100% và `FileShare` từng file.
- **Feature Lock boundary affected:** Không mở rộng ngoài SPEC v2.0.0. Nhánh `Personal` của `ConfirmHandoverReceipt` giữ nguyên.
- **Material state-change classification:** Thay đổi public API behavior (`confirm-handover` trên Kho chung → `400`); mở rộng tương thích ngược `ISystemNotifier` (tham số mặc định), `FolderDto` (field tùy chọn), enum `NotificationType`. Không đổi schema DB.
- **Downstream artifacts invalidated:** `TASKS.md` (1.2.0 `COMPLETED`) cần thêm task cho v2.0.0.
- **Required trace, test, and sync actions:** Thêm/sửa test theo mục 8.7; gắn `@ears EARS-26/27/28` tại code và test; chạy các lệnh approved ở 8.7; `/sdd-trace`, `/sdd-sync` sau thực thi.
- **Review follow-up:** Human duyệt PLAN v2.0.0 (và quyết định có thêm lệnh Vitest/lint FE vào profile hay không) → `/sdd-update --feature=offboard-employee --artifact=tasks`.

---

## 7. AI Recommendation và Human Final Review

### AI Recommendation (v2.0.0)
- **Status:** `APPROVED` (bởi Human reviewer Huy, 2026-11-29)
- **Đề xuất:** Duyệt PLAN v2.0.0 theo mục 8: chặn xác nhận ở Kho chung trước mọi side effect; thông báo post-commit qua `ISystemNotifier` với tham số `sendEmail`; nhãn tính từ `ResourceGrant` sẵn có, không đổi schema.
- **Alternatives đã cân nhắc:** (1) Ghi `Notification` trực tiếp trong handler thay vì mở rộng `ISystemNotifier` — loại vì lặp logic SignalR/lưu trữ. (2) Lưu `HandoverRecipientId` thành cột trên `Folder` — loại vì cần migration và trùng lặp với `ResourceGrant`.
- **Human decision required:** `APPROVED` / `REVISE` / `REJECTED` cho PLAN v2.0.0; có/không bổ sung lệnh `npm --prefix Cloud-DMS-FE run test` và `run lint` vào Architecture Profile.

### Human Final Review (v2.0.0)
- **Status:** `APPROVED`
- **Reviewer:** Huy (Project Owner, Human)
- **Decision:** APPROVED
- **Reviewed At:** 2026-11-29
- **Notes / Adjustments:** Duyệt toàn bộ mục 8 (EARS-26/27/28). Duyệt bổ sung lệnh `npm --prefix Cloud-DMS-FE run test` và `npm --prefix Cloud-DMS-FE run lint` vào Architecture Profile.
- **Follow-up:** `/sdd-update --feature=offboard-employee --artifact=tasks --reason="Thêm task v2.0.0 cho EARS-26/27/28"`

### AI Recommendation (v1.2.0 — lịch sử)
- **Status:** `APPROVED`
- **Đề xuất:** Kế hoạch kiến trúc PLAN.md v1.2.0 đã được tối ưu hóa sâu bởi `efcore-performance-reviewer` (gộp query preflight, bulk insert FileShare, thin handler) và `api-security-auditor` (chống IDOR, Zero-Day Revocation tức thì, mật mã hóa token 48h, và chặn ghi EARS-24 theo Phương án A).

### Human Final Review (v1.2.0 — lịch sử, superseded bởi v2.0.0)
- **Status:** `APPROVED`
- **Reviewer:** Authorized Human Reviewer (Project Owner)
- **Decision:** APPROVED
- **Reviewed At:** 2026-10-30T13:00:00Z
- **Notes / Adjustments:** Đã phê duyệt tối ưu hóa hiệu năng và bảo mật.
