# SPEC: Replace Pending Department Lead (Thay thế Trưởng phòng Ban Đang chờ Kích hoạt)

- **Feature Slug:** `replace-pending-department-lead` (thay thế cho `assign-vacant-department-lead`)
- **Module:** `UserLifecycle` (phối hợp với phân hệ `TenantAdmin`)
- **Version:** `2.0.0`
- **Status:** `APPROVED & LOCKED`
- **Spec Depth:** `DETAILED`
- **Methodology Profile:**
  - Depth: `DETAILED`
  - Rationale: Nghiệp vụ thay thế Trưởng phòng ban đang trong trạng thái chờ kích hoạt (`IsActive == false`), áp dụng khi Quản trị viên nhập nhầm địa chỉ email hoặc thay đổi nhân sự được chỉ định. Đảm bảo chuyển giao trực tiếp toàn bộ tài sản số (`DriveOwnerId`) và hạn mức Quota từ tài khoản pending cũ sang người mới mà không bọc lồng thư mục bàn giao cấp 2, bảo tồn dấu vết tác giả gốc (`OwnerId`), dọn dẹp sạch tài khoản pending cũ, và tuyệt đối không bao giờ để phòng ban rơi vào trạng thái khuyết Lead hay mất dữ liệu bàn giao.
  - Risk Posture: `HIGH` (Bảo mật tài khoản, quyền quản trị phòng ban, toàn vẹn Quota và tài sản số bàn giao).
  - Review Route: `Architecture & Security Review Mandatory`

---

## 1. Context & Business Goal

### 1.1 Bối cảnh (Context)
- Trong quy trình vô hiệu hóa Trưởng phòng (`offboard-department-admin`), khi chọn kịch bản `InviteNewLead`, tài khoản Trưởng phòng mới được tạo ở trạng thái chờ kích hoạt (`IsActive = false`, `EmailConfirmed = false`). Toàn bộ tệp tin cá nhân của Trưởng phòng cũ đã được bàn giao sang `DriveOwnerId = pendingLead.Id` trong một Thư mục Bàn giao `[Bàn giao] {FullName} - {yyyy-MM-dd}` (với `OwnerId` vẫn là Trưởng phòng cũ).
- **Vấn đề thực tế (Edge-case):**
  - TenantAdmin có thể gõ nhầm địa chỉ email (ví dụ: `newlead@gmai.com` thay vì `gmail.com`).
  - Hoặc ứng viên từ chối nhận việc, doanh nghiệp quyết định chọn một nhân viên nội bộ trong phòng thăng chức thay thế.
- **Rủi ro nếu xử lý bằng cách Hủy lời mời đơn lẻ:**
  - Nếu cho phép hủy lời mời `CancelInvitation` một cách đơn độc, tài khoản pending lead bị xóa có thể kéo theo việc xóa hoặc làm mồ côi toàn bộ thư mục và tệp tin bàn giao mang `DriveOwnerId = pendingLead.Id`, làm thất thoát dữ liệu và đẩy phòng ban vào trạng thái khuyết Lead không có người quản lý.

### 1.2 Mục tiêu Nghiệp vụ (Business Goals)
Tính năng **`ReplacePendingDepartmentLead`** cung cấp một giải pháp nguyên tử (`Atomic Transaction`) duy nhất:
1. **Chuyển giao Toàn vẹn Tài sản Bàn giao (Seamless Asset Succession):**
   - Chuyển toàn bộ `DriveOwnerId` của các thư mục và tệp tin đang do tài khoản pending cũ nắm giữ sang `newAdmin.Id`.
   - **Giữ nguyên `OwnerId` gốc** của tác giả tạo file ban đầu (Trưởng phòng cũ tiền nhiệm), bảo tồn cờ `IsPendingHandover = true`.
   - **Không bọc lồng thư mục bàn giao cấp 2:** Không sinh thêm bất kỳ thư mục `[Bàn giao]` con nào, giữ nguyên cây thư mục bàn giao ban đầu.
2. **Kế thừa Hạn mức Quota (Zero Quota Leakage):**
   - Chuyển giao toàn bộ QuotaAllocation cá nhân từ pending lead cũ sang `newAdmin.Id` qua `IQuotaAllocationService.TransferOwnerAsync(QuotaOwnerKind.User, oldPendingLead.Id, QuotaOwnerKind.User, newAdmin.Id)`.
3. **Hai Hình thức Thay thế Linh hoạt:**
   - *Hình thức 1 (`INVITE_EMAIL`):* Nhập địa chỉ Gmail mới, hệ thống tạo tài khoản mới với vai trò `DepartmentAdmin`, sinh token 48 giờ và gửi Gmail mời kích hoạt.
   - *Hình thức 2 (`INTERNAL_EMPLOYEE`):* Chọn một nhân viên nội bộ cùng phòng (`TargetUserId`), thu hồi vai trò `Employee`, thăng chức lên duy nhất `DepartmentAdmin`, tăng `AuthorizationVersion` để nhận quyền tức thì.
4. **Dọn dẹp Thông minh Tài khoản Chờ cũ (Smart Cleanup):**
   - Thu hồi toàn bộ token xác thực của pending lead cũ.
   - Xóa các bản ghi liên kết `UserRoles` và bản ghi hạn mức `UserStorageQuotas` của tài khoản cũ.
   - Xóa cứng tài khoản pending cũ (`Users`) khỏi CSDL (do chưa từng đăng nhập).
   - Di chuyển vật lý các thư mục/tệp từ kho vật lý của pending lead cũ sang `newAdmin.Id` và xóa thư mục gốc cũ rỗng.

---

## 2. Actors & Authorization Matrix

| Actor | Vai trò | Điều kiện Tiền đề | Quyền hạn trong Use-case |
| :--- | :--- | :--- | :--- |
| **Caller (TenantAdmin)** | Quản trị viên Doanh nghiệp | Thuộc cùng `TenantId` với phòng ban, có quyền quản lý nhân sự/phòng ban. | Thực thi lệnh `ReplacePendingDepartmentLeadCommand`. |
| **Old Pending Lead** | Trưởng phòng cũ đang chờ kích hoạt | Thuộc phòng ban, có vai trò `DepartmentAdmin`, `IsActive == false`. | Bị thu hồi token, chuyển toàn bộ tài sản và Quota sang người mới, xóa tài khoản khỏi CSDL. |
| **New Lead (INVITE_EMAIL)** | Trưởng phòng mới được mời qua Email | Email chưa kích hoạt trong hệ thống. | Nhận Gmail mời kích hoạt trong 48 giờ, tiếp quản toàn bộ dữ liệu bàn giao. |
| **New Lead (INTERNAL_EMPLOYEE)** | Nhân viên nội bộ cùng phòng ban | `IsActive == true`, role `Employee`, cùng `DepartmentId`. | Được thăng chức lên `DepartmentAdmin`, tiếp quản ngay lập tức dữ liệu bàn giao. |
| **Unauthorized Caller** | Người dùng ngoài Tenant / Employee | Token không hợp lệ hoặc khác Tenant. | Bị từ chối với mã lỗi `401 Unauthorized` hoặc `403 Forbidden`. |

---

## 3. Functional Requirements (EARS)

### Nhóm 1: Xác thực & Điều kiện Tiền đề
- **EARS-01 (Precondition):** Hệ thống `SHALL` xác thực phòng ban tồn tại và thuộc cùng `TenantId` với người gọi (`TenantAdmin`).
- **EARS-02 (State-driven):** Hệ thống `SHALL` kiểm tra trong phòng ban đang có một tài khoản `DepartmentAdmin` ở trạng thái chờ kích hoạt (`user.IsActive == false`). `IF` phòng ban đã có Trưởng phòng đang hoạt động (`IsActive == true`) hoặc không có tài khoản pending lead nào, `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest`.

### Nhóm 2: Chuyển giao Dữ liệu & Quota
- **EARS-03 (Event-driven / Asset Transfer):** `WHEN` thực thi lệnh thay thế, hệ thống `SHALL` cập nhật `DriveOwnerId = newAdmin.Id` cho toàn bộ các `Folder` và `FileEntry` đang có `DriveOwnerId == oldPendingLead.Id` (kèm `IgnoreQueryFilters` để bao gồm cả mục trong thùng rác), đồng thời **giữ nguyên `OwnerId` của Trưởng phòng cũ tiền nhiệm** và **giữ nguyên cờ `IsPendingHandover = true`**.
- **EARS-04 (Event-driven / Zero Second-Level Wrap):** Hệ thống `SHALL NOT` tạo thêm bất kỳ thư mục bàn giao bọc ngoài nào, bảo toàn nguyên vẹn cấu trúc thư mục bàn giao ban đầu.
- **EARS-05 (Event-driven / Quota Succession):** Hệ thống `SHALL` chuyển giao toàn bộ hạn mức `QuotaAllocation` cá nhân từ `oldPendingLead.Id` sang `newAdmin.Id` thông qua `IQuotaAllocationService.TransferOwnerAsync`.

### Nhóm 3: Dọn dẹp Tài khoản Pending Cũ
- **EARS-06 (Event-driven / Smart Cleanup):** Hệ thống `SHALL` thu hồi toàn bộ token xác thực của `oldPendingLead`, xóa bản ghi `UserRoles`, xóa bản ghi `UserStorageQuota` và xóa bản ghi `User` của `oldPendingLead` khỏi CSDL.
- **EARS-07 (Event-driven / Storage Move):** `WHEN` giao dịch CSDL hoàn tất thành công, hệ thống `SHALL` di chuyển vật lý các thư mục con và tệp tin từ thư mục gốc của pending lead cũ sang thư mục gốc của `newAdmin` qua `IPhysicalMoveService`, sau đó xóa thư mục gốc rỗng của pending lead cũ.

### Nhóm 4: Xử lý Kế nhiệm Mới
- **EARS-08a (Event-driven / INVITE_EMAIL):** `WHERE` thay thế bằng mời Gmail mới, hệ thống `SHALL` khởi tạo tài khoản mới ở trạng thái `IsActive = false`, gán vai trò `DepartmentAdmin`, sinh token 48 giờ và gửi Gmail mời kích hoạt.
- **EARS-08b (Event-driven / INTERNAL_EMPLOYEE):** `WHERE` thay thế bằng nhân viên nội bộ, hệ thống `SHALL` gỡ bỏ vai trò `Employee`, gán duy nhất `DepartmentAdmin`, tăng `AuthorizationVersion` để làm mới quyền hạn tức thì.
- **EARS-09 (Event-driven / Audit Log):** Hệ thống `SHALL` ghi nhận bản ghi `AuditLog` loại `REPLACE_PENDING_DEPARTMENT_LEAD` chứa chi tiết: `DepartmentId`, `OldPendingLeadId`, `NewAdminId`, hình thức thay thế, và số lượng tài sản bàn giao.

---

## 4. Human Final Review

- **Status:** APPROVED
- **Reviewer:** Authorized Human Reviewer (Project Owner)
- **Decision:** APPROVED & LOCKED — Thay thế hoàn toàn tính năng assign-vacant-department-lead bằng replace-pending-department-lead chuẩn v2.0.0.
- **Reviewed At:** 2026-12-01T00:00:00+07:00
- **Notes:** Áp dụng Cách B theo quyết định đã duyệt trong implementation_plan.md.
