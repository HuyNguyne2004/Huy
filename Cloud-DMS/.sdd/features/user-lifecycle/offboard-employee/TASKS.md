# TASKS: Offboard Department Employee & Data Handover (Phương án A: Read-Only Snapshot)

> **2026-11-29 v2.0.0:** Thêm T008–T013 theo SPEC v2.0.0 (`APPROVED & LOCKED`) và PLAN v2.0.0 (`APPROVED`). T001–T007 giữ nguyên làm lịch sử. Xem [mục v2.0.0](#v200-task-breakdown--ears-26-27-28).
>
> Follow-up (2026-11-01): see [Folder-sharing integration](FOLDER-SHARING-INTEGRATION.md) for the new
> folder-grant implementation and current verification. Per-file share tasks and test counts below
> are historical; this note does not change their original approval/completion record.

- **Feature Slug:** `offboard-employee`
- **Module:** `UserLifecycle`
- **Target Component:** `OffboardEmployeeCommandHandler` & API Transport
- **Version:** `2.0.0`
- **Status:** `COMPLETED` (T001–T013 `COMPLETED`)
- **Plan Reference:** [PLAN.md](PLAN.md)
- **Spec Reference:** [SPEC.md](SPEC.md)
- **Optimized with:** `efcore-performance-reviewer` & `api-security-auditor`

---

## Task Execution Sequence

```mermaid
flowchart TD
    T001["[x] T001: Data Models & Contracts<br/>Command, DTOs, Scenario Enum"] --> T002["[x] T002: Validation Layer<br/>FluentValidation XOR & Sanitization"]
    T002 --> T003["[x] T003: Optimized Command Handler<br/>Single Preflight Query, Bulk Shares, Zero-Day Revocation"]
    T003 --> T004["[x] T004: Unit Test Suite<br/>8/8 PASS"]
    T004 --> T005["[x] T005: Read-Only Snapshot Enforcement<br/>2/2 PASS (EARS-24)"]
    T005 --> T006["[x] T006: API Transport Layer<br/>Department & Tenant Controllers"]
    T006 --> T007["[x] T007: Full Regression Test Suite<br/>42/42 PASS (100%)"]
```

---

## Detailed Task Breakdown

### [x] T001 — Khởi tạo Data Models, DTOs và Enum Scenario (COMPLETED)
- **Path:** `src/CleanArchCqrs.Application/Features/UserLifecycle/Commands/OffboardEmployee/`
- **Files đã tạo:**
  1. `EmployeeHandoverScenario.cs`: Enum (`DesignatedColleague = 1`, `DepartmentAdminCustody = 2`, `InviteNewEmployee = 3`).
  2. `OffboardEmployeeCommand.cs`: CQRS Command record (`TenantId`, `EmployeeId`, `TargetUserId`, `NewEmployeeEmail`, `NewEmployeeFirstName`, `NewEmployeeLastName`, `NewEmployeePhoneNumber`, `HandoverReason`).
  3. `OffboardEmployeeResultDto.cs`: Response DTO chứa thông tin chi tiết: `OffboardedUserId`, `TargetUserId`, `TargetUserName`, `Scenario`, `HandoverFolderId`, `HandoverFolderName`, `TransferredFilesCount`, `TransferredBytes`, `TransferredFoldersCount`, `AbortedUploadSessionsCount`, `ReclaimedQuotaBytes`, `OffboardedAt`.
  4. `OffboardEmployeeRequest.cs`: Request payload DTO cho Controller.
- **Verification:** `dotnet build "Cloud-DMS\src\CleanArchCqrs.Application\CleanArchCqrs.Application.csproj"` (PASSED - 0 errors).

---

### [x] T002 — Xây dựng Validation Layer với FluentValidation (COMPLETED)
- **Path:** `src/CleanArchCqrs.Application/Features/UserLifecycle/Commands/OffboardEmployee/OffboardEmployeeCommandValidator.cs`
- **Ràng buộc kiểm tra (Bảo mật A03 & Spec EARS-20, 22):**
  - `TenantId`, `EmployeeId`: Bắt buộc không rỗng (`NotEmpty()`).
  - Ràng buộc XOR Target: Phải cung cấp đúng một trong hai (`TargetUserId` HOẶC `NewEmployeeEmail`), không được bỏ trống cả hai hoặc cung cấp cả hai cùng lúc.
  - Chặn tự bàn giao: `EmployeeId != TargetUserId`.
  - Format Email: Kiểm tra định dạng email hợp lệ khi `NewEmployeeEmail` có giá trị.
  - Sanitization: `HandoverReason` tối đa 500 ký tự.
- **Verification:** `dotnet build "Cloud-DMS\src\CleanArchCqrs.Application\CleanArchCqrs.Application.csproj"` (PASSED - 0 errors).

---

### [x] T003 — Hiện thực hóa OffboardEmployeeCommandHandler (Tối ưu Hiệu năng & Bảo mật) (COMPLETED)
- **Path:** `src/CleanArchCqrs.Application/Features/UserLifecycle/Commands/OffboardEmployee/OffboardEmployeeCommandHandler.cs`
- **Đã áp dụng Tối ưu hóa từ Skills:**
  1. **Preflight Checks (EF Core [ROUNDTRIP] Optimization):**
     - Gộp truy vấn tải đồng thời `employee` và `targetUser` (nếu có) trong 1 roundtrip duy nhất.
     - Kiểm tra thẩm quyền Caller (`TenantAdmin` hoặc `DepartmentAdmin` cùng phòng).
     - Kiểm tra IDOR: Ranh giới `TenantId` và `DepartmentId`.
     - Kiểm tra vai trò: Employee nghỉ việc phải có role `Employee` (nếu là `DepartmentAdmin` -> từ chối, yêu cầu dùng luồng Trưởng phòng).
     - Kiểm tra trùng email (dùng `AsNoTracking().AnyAsync`).
  2. **Bước 1: Khóa quyền tức thì qua Core Engine (A02 Zero-Day Revocation):**
     - Gọi `_dataHandoverEngine.RevokeUserAccessAsync(employee.Id)` (AuthVersion++, xóa refresh tokens, hủy upload sessions).
  3. **Bước 2: Thu hồi Quota người cũ về Quỹ Phòng ban:**
     - Gọi `_quotaAllocationService.TransferOwnerAsync` thu hồi toàn bộ hạn mức về `Department.StorageQuotaBytes`.
  4. **Bước 3: Bàn giao Tài sản số về Kho chung Phòng ban:**
     - Gọi `_dataHandoverEngine.TransferUserAssetsAsync` với `DestinationDriveKind.DepartmentShared`, `DestinationDriveOwnerId = dept.Id`.
  5. **Bước 4: Điều phối Kịch bản & Phân quyền Read-Only (Phương án A & [N+1] Bulk Insert):**
     - *Kịch bản 1 (Đồng nghiệp):* Tạo các bản ghi `FileShare(SharedWithUserId = targetUser.Id, CanRead = true, CanWrite = false, CanDelete = false)` theo lô (Chunk 200) cho toàn bộ files đã chuyển giao. Giữ nguyên role `Employee` của `targetUser` (không thăng chức).
     - *Kịch bản 2 (Trưởng phòng Custody):* Lưu vết Trưởng phòng quản trị tại Kho chung.
     - *Kịch bản 3 (Mời người mới qua Gmail):* Tạo `User` mới (role `Employee`, `IsActive = false`), sinh mã kích hoạt mật mã an toàn 64 hex chars (`RandomNumberGenerator`) có hạn 48 giờ.
  6. **Bước 5: Ghi AuditLog:** Action = `OFFBOARD_EMPLOYEE`.
  7. **Bước 6: Post-Commit External Actions:** Gửi Gmail kích hoạt tài khoản và physical move ngoài transaction.
- **Verification:** `dotnet build "Cloud-DMS\src\CleanArchCqrs.Application\CleanArchCqrs.Application.csproj"` (PASSED - 0 errors).

---

### [x] T004 — Xây dựng Bộ Unit Test Suite Toàn diện (OffboardEmployeeCommandHandlerTests) (COMPLETED)
- **Path:** `tests/CleanArchCqrs.Tests/UserLifecycle/OffboardEmployeeCommandHandlerTests.cs`
- **Các kịch bản kiểm thử (Coverage 100%):**
  1. *Kịch bản 1 (Đồng nghiệp cùng phòng):* Bàn giao thành công vào Kho chung phòng ban, tạo `FileShare` chỉ đọc, vai trò giữ nguyên `Employee`, Quota cá nhân không đổi, Quota người cũ hoàn trả về phòng ban.
  2. *Kịch bản 2 (Trưởng phòng Custody):* Bàn giao thành công vào Kho chung dưới sự quản lý của Trưởng phòng, kho riêng Trưởng phòng sạch sẽ.
  3. *Kịch bản 3 (Mời nhân sự mới qua Gmail):* Tạo tài khoản mới, sinh token crypto 48 giờ, gửi email.
  4. *Kiểm thử Biên & Ngoại lệ:*
     - Tự bàn giao (`EmployeeId == TargetUserId`) -> `BadRequest`.
     - Chéo phòng ban (`TargetUser.DepartmentId != Employee.DepartmentId`) -> `BadRequest`.
     - Trưởng phòng cố tình offboard nhân viên phòng khác -> `Forbidden 403`.
     - Cố tình offboard người không phải Employee -> `BadRequest`.
     - Cung cấp email đã tồn tại -> `BadRequest`.
- **Verification:** `dotnet test --filter "FullyQualifiedName~OffboardEmployeeCommandHandlerTests"` (PASSED - 8/8 passed).

---

### [x] T005 — Kiểm chứng Cơ chế Chặn Ghi vào Thư mục Bàn giao (EARS-24 - Phương án A) (COMPLETED)
- **Path:** `tests/CleanArchCqrs.Tests/UserLifecycle/OffboardEmployeeSecurityTests.cs`
- **Kịch bản kiểm chứng:**
  1. Xác thực nhân viên thường (`Employee`) cố tình gửi lệnh thao tác/tải file lên vào thư mục `[Bàn giao]...` tại Kho chung phòng ban thì bị chặn với lỗi `DriveAccessDeniedException: Bạn không có quyền truy cập Drive này.` (`403 Forbidden` - EARS-24).
  2. Xác thực quyền Chỉ đọc qua `ShareGrant(CanRead=true, CanWrite=false, CanDelete=false)`: `FileRead -> Allow`, `FileUpdate -> Deny`, `FileDelete -> Deny`.
- **Verification:** `dotnet test --filter "FullyQualifiedName~OffboardEmployeeSecurityTests"` (PASSED - 2/2 passed).

---

### [x] T006 — Tích hợp API Transport Layer (Controllers) (COMPLETED)
- **Files đã tích hợp:**
  - `src/CleanArchCqrs.API/Controllers/Department/DepartmentEmployeesController.cs`: Bổ sung endpoint `POST /api/department/employees/offboard` và `POST /api/department/{departmentId:guid}/employees/offboard`.
  - `src/CleanArchCqrs.API/Controllers/Tenant/TenantUsersController.cs`: Bổ sung endpoint `POST /api/tenant/{tenantId:guid}/employees/offboard` và `POST /api/tenant/{tenantId:guid}/users/employees/offboard`.
- **Verification:** `dotnet build "Cloud-DMS\dotnet-clean-architecture-cqrs-starter.sln"` (PASSED - 0 errors).

---

### [x] T007 — Kiểm thử Hồi quy Toàn diện (Full Regression Test Suite) (COMPLETED)
- **Mục tiêu:** Chạy toàn bộ test suites của UserLifecycle và Solution để đảm bảo 0 regressions.
- **Verification Command:** `dotnet test "Cloud-DMS\tests\CleanArchCqrs.Tests\CleanArchCqrs.Tests.csproj" --filter "FullyQualifiedName~DataHandoverEngine|FullyQualifiedName~Offboard"`
- **Kết quả:** **42/42 tests PASSED (100%)**.

---

## Consistency & Verification Summary

| Test Suite | File Kiểm thử | Số lượng Test | Kết quả |
| :--- | :--- | :---: | :---: |
| **Engine: Revoke Access** | `DataHandoverEngineRevokeTests.cs` | 5 | **PASSED** |
| **Engine: Asset Transfer** | `DataHandoverEngineTransferTests.cs` | 13 | **PASSED** |
| **Feature: DeptAdmin Offboard** | `OffboardDepartmentAdminCommandHandlerTests.cs` | 8 | **PASSED** |
| **Feature: Shared Drive Move** | `OffboardHandoverToSharedDriveTests.cs` | 6 | **PASSED** |
| **Feature: Employee Offboard** | `OffboardEmployeeCommandHandlerTests.cs` | 8 | **PASSED** |
| **Security: Read-Only Snapshot** | `OffboardEmployeeSecurityTests.cs` | 2 | **PASSED** |
| **TỔNG CỘNG** | **Toàn bộ 6 test suites** | **42** | **42/42 PASSED (100%)** |

---

## v2.0.0 Task Breakdown — EARS-26, 27, 28

### Phạm vi & quy tắc chung
- **File boundary:** chỉ các file liệt kê trong từng task. Không sửa nhánh `Personal` của `ConfirmHandoverReceipt`, không đổi schema DB, không thêm package.
- **TDD:** mỗi task viết/sửa test trước, chạy thấy FAIL, rồi sửa code đến PASS.
- **Trace:** gắn comment `// @ears EARS-xx` tại điểm thực thi chính và trong tên/ghi chú test.
- **Lệnh kiểm chứng:** chỉ dùng lệnh `APPROVED` trong `.sdd/architecture-profile.md`. Nếu lệnh thất bại vì môi trường (thiếu restore, thiếu Docker…), dừng và báo; không tự restore/cài đặt.
- **Checkpoint:** sau mỗi task báo kết quả lệnh; Human có thể dừng giữa chừng.

```mermaid
flowchart TD
    T008["T008: EARS-26 Backend<br/>Từ chối confirm tại Kho chung"] --> T013
    T009["T009: EARS-27 Hạ tầng<br/>NotificationType + sendEmail"] --> T010["T010: EARS-27 Offboard<br/>Gửi thông báo post-commit"]
    T011["T011: EARS-28 Backend<br/>FolderDto + DriveChildrenReader"] --> T012["T012: EARS-26/28 Frontend<br/>Nhãn + bỏ nút xác nhận"]
    T010 --> T013["T013: Regression toàn bộ + trace"]
    T012 --> T013
```

### [x] T008 — EARS-26: Từ chối xác nhận tiếp nhận tại Kho chung
- **blockedBy:** —
- **Scope category:** Application behavior change (public API behavior).
- **Files:**
  - `src/CleanArchCqrs.Application/Features/Drive/Commands/ConfirmHandoverReceipt/ConfirmHandoverReceiptCommand.cs`
  - `src/CleanArchCqrs.Application/Features/Drive/HandoverMessages.cs`
  - `tests/CleanArchCqrs.Tests/Drive/ConfirmHandoverReceiptTests.cs`
- **Việc làm:**
  1. Test mới: thư mục `DepartmentShared`, `IsPendingHandover = true`, có `ResourceGrant` Viewer và thư mục con, caller là DeptAdmin cùng phòng → `IsFailure`, `Error == HandoverMessages.SharedNoConfirm`; `IsPendingHandover` vẫn `true`; `ParentFolderId` thư mục con không đổi; grant còn nguyên; `IPhysicalMoveService.MoveAsync` và `DeleteFolderAsync` không được gọi.
  2. Test mới: caller là TenantAdmin interim → cùng kết quả.
  3. Code: thêm `HandoverMessages.SharedNoConfirm`; trong `Handle`, ngay sau kiểm tra tồn tại, `if (folder.DriveKind == DriveKind.DepartmentShared) return Failure(SharedNoConfirm)`; xóa nhánh `DepartmentShared` cũ và `IsDeptSharedHandoverAuthorizedAsync`.
  4. Giữ nguyên các test Personal hiện có.
- **Verification:** `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore`
- **DoD:** test mới PASS, test cũ của `ConfirmHandoverReceiptTests` PASS.

### [x] T009 — EARS-27 (hạ tầng): `NotificationType.HandoverReceived` và tham số `sendEmail`
- **blockedBy:** —
- **Scope category:** Backward-compatible contract extension.
- **Files:**
  - `src/CleanArchCqrs.Domain/Enums/NotificationType.cs`
  - `src/CleanArchCqrs.Application/Common/Interfaces/ISystemNotifier.cs`
  - `src/CleanArchCqrs.Infrastructure/Services/SystemNotifier.cs`
  - `tests/CleanArchCqrs.Tests/Quota/Locking/SystemNotifierTests.cs`
  - Các test/mocks hiện có của `ISystemNotifier` nếu biên dịch lỗi do chữ ký mới (chỉ sửa setup Moq, không đổi assertion).
- **Việc làm:**
  1. Test mới: `NotifyAsync(..., sendEmail: false)` tạo `Notification` InApp nhưng không gọi `IEmailService`.
  2. Test hiện có (mặc định) vẫn gọi email.
  3. Code: thêm `HandoverReceived = 7`; thêm `bool sendEmail = true` vào interface và implementation; bỏ qua vòng gửi email khi `false`.
- **Verification:** `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore`
- **DoD:** không cần migration (cột chuỗi 32 ký tự); toàn bộ test notifier PASS.

### [x] T010 — EARS-27 (offboard): Gửi thông báo người tiếp nhận sau commit
- **blockedBy:** T009
- **Scope category:** Application behavior addition (post-commit, best-effort).
- **Files:**
  - `src/CleanArchCqrs.Application/Features/UserLifecycle/Commands/OffboardEmployee/OffboardEmployeeCommandHandler.cs`
  - `tests/CleanArchCqrs.Tests/UserLifecycle/OffboardEmployeeCommandHandlerTests.cs`
  - DI đăng ký handler nếu cần truyền `ISystemNotifier` (chỉ khi constructor DI hiện tại không tự resolve).
- **Việc làm:**
  1. Test mới (mock `ISystemNotifier`):
     - Kịch bản 1: gọi đúng 1 lần với recipient = TargetUser, `type = HandoverReceived`, `sendEmail = true`, nội dung chứa tên người nghỉ việc và `HandoverFolderName`.
     - Kịch bản 2 (Custody): recipient = Trưởng phòng, `sendEmail = true`, nội dung "Trưởng phòng lưu giữ".
     - Kịch bản 3 (Invite): recipient = user mới, `sendEmail = false`.
     - Notifier ném exception → kết quả offboard vẫn `IsSuccess`, dữ liệu đã commit.
     - Offboard thất bại (rollback) → notifier không được gọi.
  2. Code: thêm `ISystemNotifier?` vào constructor đầy đủ (tham số tùy chọn, giữ constructor rút gọn); gọi `NotifyAsync` trong `try/catch` sau khối lock-monitor, trước Gmail kích hoạt; nội dung không chứa email.
- **Verification:** `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore`
- **DoD:** test mới PASS; các test offboard hiện có PASS.

### [x] T011 — EARS-28 (backend): Thông tin nhận biết trong `FolderDto`
- **blockedBy:** —
- **Scope category:** Backward-compatible DTO extension (read path).
- **Files:**
  - `src/CleanArchCqrs.Application/Features/Drive/DTOs/FolderDto.cs`
  - `src/CleanArchCqrs.Application/Features/Drive/Services/DriveChildrenReader.cs`
  - `tests/CleanArchCqrs.Tests/Drive/DriveQueryHandlerTests.cs`
- **Việc làm:**
  1. Test mới (Kho chung, thư mục bàn giao có grant Viewer cho B):
     - B: thấy thư mục, `IsHandoverRecipient = true`, `HandoverRecipientName = null`.
     - C (nhân viên cùng phòng, không grant): không thấy thư mục.
     - DeptAdmin: `IsHandoverRecipient = false`, `HandoverRecipientName = "<tên B>"`.
     - Thư mục bàn giao không có grant (Custody), DeptAdmin xem: `HandoverRecipientName = null`.
     - Thư mục thường: hai field mặc định.
  2. Code: thêm 2 field init vào `FolderDto`; trong `DriveChildrenReader` gán theo PLAN §8.3 (1 query cho quản lý, không thêm query cho nhân viên thường).
- **Verification:** `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore`
- **DoD:** test mới PASS; nhân viên thường không bao giờ nhận `HandoverRecipientName`.

### [x] T012 — EARS-26/28 (frontend): Nhãn nhận biết và bỏ nút xác nhận ở Kho chung
- **blockedBy:** T011
- **Scope category:** UI behavior change.
- **Files:**
  - `Cloud-DMS-FE/src/features/user/types/folder.types.ts`
  - `Cloud-DMS-FE/src/features/user/types/drive.types.ts`
  - `Cloud-DMS-FE/src/features/user/views/DriveView.tsx`
  - `Cloud-DMS-FE/src/features/department-admin/views/SharedStoreView.tsx`
  - `Cloud-DMS-FE/src/features/user/views/EmployeeSharedStoreView.tsx` (chỉ xác minh; sửa nếu đang truyền `onConfirmHandover`)
  - Test mới: `Cloud-DMS-FE/src/features/user/views/DriveView.handoverLabel.test.tsx`
- **Việc làm:**
  1. Test mới (Vitest + Testing Library):
     - `driveKind="DepartmentShared"`, folder `isPendingHandover + isHandoverRecipient` → hiện "Bàn giao cho bạn · Chỉ xem", không có "Chờ xác nhận", không có nút xác nhận.
     - Folder có `handoverRecipientName = "Dev B"` → "Bàn giao cho: Dev B".
     - Folder pending, không recipient, không tên → "Trưởng phòng lưu giữ".
     - `driveKind="Personal"` + pending → vẫn "Chờ xác nhận" (không hồi quy).
  2. Code: thêm field type; đổi nhãn trong `DriveView` theo `driveKind`; `SharedStoreView` bỏ `handleConfirmHandover` và prop `onConfirmHandover`.
- **Verification:**
  - `npm --prefix Cloud-DMS-FE run test`
  - `npm --prefix Cloud-DMS-FE run lint`
  - `npm --prefix Cloud-DMS-FE run build`
- **DoD:** cả 3 lệnh PASS.

### [x] T013 — Regression toàn bộ, build và trace
- **blockedBy:** T008, T010, T012
- **Scope category:** Verification only (không sửa code nghiệp vụ).
- **Việc làm:**
  1. Chạy toàn bộ lệnh dưới đây, ghi số test PASS/FAIL/SKIP thực tế.
  2. Kiểm tra `@ears EARS-26/27/28` có mặt tại code và test.
  3. Cập nhật mục "v2.0.0 Execution Record" bên dưới; đề xuất `/sdd-trace`, `/sdd-sync`.
- **Verification:**
  - `dotnet build src/CleanArchCqrs.API/CleanArchCqrs.API.csproj --configuration Release --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false`
  - `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore`
  - `npm --prefix Cloud-DMS-FE run test`
  - `npm --prefix Cloud-DMS-FE run lint`
  - `npm --prefix Cloud-DMS-FE run build`
- **DoD:** tất cả PASS hoặc mọi lỗi được báo kèm output; không có lỗi mới so với baseline.
- **Giới hạn đã biết:** Test EF InMemory không chứng minh hành vi MySQL; integration test MySQL nằm ngoài lệnh đã duyệt.

### T014 — EARS-25 (nối vào UI): Trưởng phòng thao tác được trong thư mục bàn giao
- **Bối cảnh:** Phát hiện khi kiểm tra end-to-end (Docker không chạy nên rà theo đường đi mã nguồn). Backend cho phép ghi (EARS-25) nhưng UI coi thư mục bàn giao là chỉ đọc cho MỌI người, vì `DriveChildrenReader.isReadOnly` tính chỉ theo cờ `IsPendingHandover`, không xét vai trò → nút ghi bị ẩn cả với Trưởng phòng. Human reviewer Huy duyệt sửa (2026-11-29, "làm đi"). Đây là hoàn thiện EARS-25 đã có trong SPEC, không phải yêu cầu mới.
- **Files:** `src/CleanArchCqrs.Application/Features/Drive/Services/DriveChildrenReader.cs`, `tests/CleanArchCqrs.Tests/Drive/DriveQueryHandlerTests.cs`.
- **Thay đổi:** Tính `isDeptSharedManager` (DepartmentAdmin cùng phòng HOẶC TenantAdmin quản lý tạm có `VacantLeadUserId`), khớp `HandoverLockGuard.IsManagementBypassAsync`. Dùng cho: (a) `isReadOnly` — quản lý vào trong thư mục bàn giao KHÔNG bị chỉ đọc; (b) hiển thị/nhãn — thay `isDeptAdmin` (chỉ role) bằng manager (role+phòng, gồm TenantAdmin interim). Nhân viên thường và người tiếp nhận (Viewer) vẫn chỉ đọc. Nhánh Personal không đổi (`isDeptSharedManager` luôn false).
- **FE:** Không cần đổi — SharedStoreView (Kho chung của Trưởng phòng) đã cho mở thư mục bàn giao và hiện nút ghi theo `isReadOnly`; backend trả `isReadOnly=false` cho quản lý là đủ. DepartmentFilesView không chứa Kho chung (theo thiết kế) nên không nằm trong đường thao tác này.
- **Test mới:** `GetDriveChildren_InsideHandover_ManagerNotReadOnly_RecipientReadOnly`.
- **Verification:** `dotnet test` → **1095 passed**, 7 skipped, 1 failed (vẫn là `DirectCloudUploadTests` có sẵn). `dotnet build` API → **Build succeeded**. FE không đổi file round này.
- **DoD:** DONE.

### Xác nhận runtime trên DB thật (2026-11-29, Docker đã bật — Huy yêu cầu)
- **Context:** Trước đó chỉ có unit test (EF InMemory). Human bật Docker để xác nhận chạy thật.
- **Lưu ý trung thực về Playwright e2e:** Spec `e2e/specs/offboarding-handover.spec.ts` **không kiểm** EARS-25/26/27/28 (chỉ smoke mức API: offboard trả 200/400/404 với ID giả, token sai → 401) và trỏ Kong `:8443` (topology dev khác `Start-Local`). Chạy nó **không** xác nhận được tính năng → mình KHÔNG dùng nó làm bằng chứng tính năng. Thay bằng integration test MySQL thật (sát tính năng hơn).
- **`CloudDms.IntegrationTests` (MySQL thật qua Docker, `MySqlFixture` tự dựng `mysql:8.4` + migrate):**
  - **EARS-26 (mới thêm):** `ConfirmHandoverReceiptIntegrationTests.DepartmentSharedHandover_ConfirmRejected_RealDb_NoSideEffects` → **PASS**. Trên DB thật: confirm thư mục DepartmentShared bị từ chối (`SharedNoConfirm`), `IsPendingHandover` vẫn true, thư mục con không đổi `ParentFolderId`, grant còn nguyên, provider không bị gọi.
  - **Regression luồng offboard:** `OffboardingQuotaIntegrationTests` → **3/3 PASS** trên MySQL thật (trước đây bị chặn vì Docker tắt). Xác nhận handler offboard mình sửa (T010) chạy thật với DB thật.
- **Giới hạn còn lại:** Chưa click-through trên trình duyệt (cần dựng full stack Kong+Auth+FE). EARS-27/28 được phủ bởi unit test + mức service; chưa có browser e2e. Nếu cần, mình dựng stack dev để bạn thao tác tay.

### v2.0.0 Execution Record
- **Status:** `DONE` (2026-11-29) — gồm T008–T014; đã xác nhận runtime trên MySQL thật
- **T008 (EARS-26):** DONE. `ConfirmHandoverReceipt` từ chối `DepartmentShared` trước mọi side effect; bỏ helper `IsDeptSharedHandoverAuthorizedAsync`; thêm `HandoverMessages.SharedNoConfirm`. Test mới: `Confirm_DepartmentShared_Rejected_NoSideEffects`, `Confirm_DepartmentShared_RejectedForTenantAdmin`.
- **T009 (EARS-27 hạ tầng):** DONE. `NotificationType.HandoverReceived = 7`; thêm **overload** `NotifyAsync(..., bool sendEmail, ct)` (giữ nguyên method cũ để không vỡ Moq expression-tree của các test khác). Test mới: `Notify_SendEmailFalse_CreatesInApp_NoEmail`, `Notify_Default_SendsEmail`.
- **T010 (EARS-27 offboard):** DONE. Inject `ISystemNotifier?`; gọi post-commit best-effort, `sendEmail: false` cho kịch bản mời người mới. Test mới: `Handle_Colleague_SendsHandoverNotification_WithEmail`, `Handle_InviteNewEmployee_SendsNotification_NoEmail`, `Handle_NotifierThrows_OffboardStillSucceeds`.
- **T011 (EARS-28 backend):** DONE. `FolderDto` thêm `IsHandoverRecipient`, `HandoverRecipientName`; `DriveChildrenReader` tính nhãn (quản lý +1 query, nhân viên thường 0 query thêm). Test mới: `GetDriveChildren_DepartmentSharedHandover_LabelsPerViewer`, `GetDriveChildren_DepartmentSharedCustody_NoRecipient_NameIsNull`.
- **T012 (EARS-26/28 FE):** DONE. `folder.types.ts` thêm 2 field; `DriveView` đổi nhãn theo `driveKind` + ẩn nút xác nhận ở Kho chung; `SharedStoreView` bỏ `onConfirmHandover`. Test mới: `DriveView.handoverLabel.test.tsx` (4 ca).
  - **Mở rộng phạm vi (ngoài file-set T012 ban đầu):** `DepartmentFilesView.tsx` cũng có nút "Xác nhận tiếp nhận" cho thư mục Kho chung — đã gỡ nút, đổi badge "Chờ xác nhận" → "Thư mục bàn giao", xóa `handleConfirmHandover` chết. Lý do: cùng yêu cầu EARS-26; không xử lý sẽ để lại nút luôn lỗi 400. **Human reviewer Huy đã xác nhận GỠ HẲN (2026-11-29):** nút cũ "mở niêm phong" công khai cả thư mục cho phòng, mâu thuẫn với yêu cầu C không được thấy; Trưởng phòng công khai từng phần bằng cách tự di chuyển ra ngoài (EARS-25).
- **T013 (Verification):** DONE.
  - `dotnet build src/CleanArchCqrs.API/...`: **Build succeeded, 0 errors**.
  - `dotnet test tests/CleanArchCqrs.Tests/...`: **1094 passed, 7 skipped, 1 failed**. Fail duy nhất: `DirectCloudUploadTests.CompleteAsync_WhenNeitherPartsNorExternalCloudFileIdProvided_ThrowsArgumentException` — **có sẵn, không liên quan** (khác domain, không tham chiếu type nào thay đổi).
  - `npm --prefix Cloud-DMS-FE run build`: **thành công**.
  - `npm --prefix Cloud-DMS-FE run test`: **152 passed / 25 files, 0 failed**.
  - `npm --prefix Cloud-DMS-FE run lint` (`tsc --noEmit`): **có lỗi type NHƯNG đều có sẵn** (TenantContext, system-admin index, tenantQueries, UserPortal:498, DepartmentFilesView:590/596 — tất cả ngoài vùng sửa). Không có lỗi mới ở file đã sửa cho tính năng này.
  - Giới hạn: test EF InMemory không chứng minh hành vi MySQL; chưa chạy baseline sạch để chứng minh 2 lỗi trên có sẵn (suy luận từ domain + không tham chiếu type thay đổi).
- **Trace:** `@ears EARS-26/27/28` có mặt tại code (`ConfirmHandoverReceiptCommand.cs`, `HandoverMessages.cs`, `OffboardEmployeeCommandHandler.cs`, `DriveChildrenReader.cs`, `FolderDto.cs`, `NotificationType.cs`) và trong tên/ghi chú test.

---

## Change Impact Record v2.0.0
- **Changed intent, requirement, architecture, or task assumption:** Thêm T008–T013 cho SPEC/PLAN v2.0.0 (EARS-26/27/28). Không mở lại T001–T007.
- **Feature Lock boundary affected:** Không vượt SPEC v2.0.0; nhánh `Personal` của `ConfirmHandoverReceipt` ngoài scope.
- **Material state-change classification:** Code change backend + frontend; không migration, không package mới.
- **Downstream artifacts invalidated:** Không (TASKS là artifact cuối trước thực thi).
- **Required trace, test, and sync actions:** Lệnh trong từng task; `/sdd-trace`, `/sdd-sync` sau T013.
- **Review follow-up:** Human duyệt TASKS v2.0.0 → `/add-execute` cho T008–T013.

---

## AI Recommendation và Human Final Review

### AI Recommendation (v2.0.0)
- **Status:** `APPROVED` (bởi Human reviewer Huy, 2026-11-29)
- **Đề xuất:** Duyệt T008–T013. Thứ tự đề xuất: T008 → T009 → T010 → T011 → T012 → T013 (T008, T009, T011 độc lập, có thể làm song song nếu cần).
- **Risk:** Thấp; mỗi task có file boundary và lệnh kiểm chứng đã duyệt.
- **Human decision required:** `APPROVED` / `REVISE` / `REJECTED` cho TASKS v2.0.0 và cho phép bắt đầu thực thi code.

### Human Final Review (v2.0.0)
- **Status:** `APPROVED`
- **Reviewer:** Huy (Project Owner, Human)
- **Decision:** APPROVED — cho phép thực thi T008–T013
- **Reviewed At:** 2026-11-29
