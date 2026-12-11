> Revision 2026-12-06: the Employee shared-store shortcut (DepartmentSharedLinks) and its materialization/cleanup pre-step are retired. Normal user/team/folder sharing and standard handover remain. Read [retirement record](../../user/share-to-department-shared/RETIREMENT.md).

# SPEC: Offboard Department Employee & Data Transfer (Vô hiệu hóa Nhân viên & Bàn giao Dữ liệu Phòng ban)

> **2026-12-10 retry/delivery implementation:** Employee offboarding accepts an actor/tenant-scoped Idempotency-Key, commits its original result with the handover, and serializes caller/employee rows before mutation. Matching retries resume required security submissions and replay the stored result; changed payload or later employee lifecycle state conflicts. In-app/email intents are durable, SMTP runs in a leased worker, and raw invitation tokens remain Auth-owned. Current caller/recipient permissions, Viewer/isolation policy, quota accounting and fail-closed projections remain. This supersedes older inline activation/email-delivery details and “repeat means generic failure” behavior for matching keys. See [contract, migration, tests and limits](RETRY-AND-DELIVERY.md).

> **2026-12-10 individual-file sharing correction:** Active same-department DepartmentAdmin management also applies to individual files in handover roots and nested folders. All four file-sharing handlers (recipients, candidates, share/update, revoke) use a common tenant/drive/active-role check instead of requiring the departed employee's preserved OwnerId to match the actor. Viewer, TenantAdmin and cross-scope restrictions remain. Neither authorship nor IsPendingHandover is rewritten. See [implementation and regression evidence](FOLDER-SHARING-INTEGRATION.md#individual-file-sharing-in-handover-folders--2026-12-10).

> **2026-12-10 backend sharing correction:** Folder-sharing entry authorization now admits the active same-tenant/same-department DepartmentAdmin for DepartmentShared folders, including isolated handover roots and descendants. It previously accepted only Personal owners and returned 403 before mutation authorization. Viewer recipients and TenantAdmin accounts remain excluded from share management; original OwnerId, IsPendingHandover and existing mutation ACL/lock checks remain. See [backend correction](FOLDER-SHARING-INTEGRATION.md#departmentadmin-handover-sharing-backend-correction--2026-12-10).

> **2026-12-10 frontend correction:** DepartmentAdmin Kho chung now connects folder/file sharing to the existing ShareModal. The same-department manager can share ordinary folders, isolated handover containers and descendants without clearing IsPendingHandover or confirming receipt. Read-only views do not expose sharing actions; Employee recipients, other-department admins and TenantAdmin sharing exclusions remain. This implements the existing EARS-25 intent, not a new permission policy. See [execution and verification](FOLDER-SHARING-INTEGRATION.md#departmentadmin-kho-chung-sharing-ui-correction--2026-12-10).

> **2026-11-29 v2.0.0 amendment (BREAKING):** Thư mục Bàn giao tại Kho chung **không còn bước "xác nhận tiếp nhận" để mở khóa**. Thư mục tồn tại lâu dài ở trạng thái cô lập: chỉ người tiếp nhận (Viewer) và cấp quản lý truy cập; nhân viên khác trong phòng không thấy. `ConfirmHandoverReceipt` trên thư mục `DepartmentShared` bị từ chối. Bổ sung thông báo in-app/email cho người tiếp nhận (EARS-27) và nhãn nhận biết trên thư mục (EARS-28). Xem [Change Impact Record v2.0.0](#change-impact-record-v200).
>
> **2026-11-29 v1.3.0 amendment:** Làm rõ quyền quản trị của Trưởng phòng (`DepartmentAdmin`) trên Thư mục Bàn giao ở cả 3 kịch bản: Trưởng phòng và TenantAdmin quản lý tạm (`InterimManaged`) được phép ghi (sắp xếp, chia sẻ lại, dọn dẹp); nhân viên tiếp nhận và nhân viên thường vẫn chỉ đọc. `HandoverLockGuard` bypass cho hai đối tượng trên. Bổ sung EARS-25, EARS-26 và BDD Scenarios 9–11. Xem [Change Impact Record v1.3.0](#change-impact-record-v130).
>
> **2026-11-26 implementation amendment:** Employee offboarding returns unused quota to the department allocation pool and retains charged-data quota in Kho chung. Cancellation refunds reservations exactly once and preserves their amounts. This supersedes older full reusable-return/zero-size instructions. See [quota reclamation implementation](QUOTA-RECLAMATION.md).

- **Feature Slug:** `offboard-employee`
- **Module:** `UserLifecycle`
- **Version:** `2.0.0`
- **Status:** `APPROVED & LOCKED`
- **Spec Depth:** `DETAILED`
- **Methodology Profile:**
  - Depth: `DETAILED`
  - Rationale: Nghiệp vụ vô hiệu hóa tài khoản nhân viên phòng ban (`Employee`), thu hồi quyền truy cập tức thì (Zero-Day Access Revocation), bàn giao toàn bộ tài sản số (Files & Folders) về Kho chung phòng ban (`DriveKind.DepartmentShared`, `DriveOwnerId = DepartmentId`) trong Thư mục Bàn giao cô lập `[Bàn giao] {Tên nhân sự} - {yyyy-MM-dd}` dưới dạng Bản chụp Chỉ đọc (Read-Only Snapshot Policy), thu hồi Quota cá nhân (phần chưa dùng về Quỹ phòng ban, phần đã dùng sang hạn mức Kho chung), ngăn chặn triệt để nguy cơ tải rác làm tràn Quota phòng ban, dọn dẹp các phiên tải dở dang và đảm bảo an toàn phân vùng Multi-Tenant / Multi-Department.
  - Risk Posture: `HIGH` (Bảo mật tài khoản, quyền truy cập tài liệu mật, toàn vẹn Quota phòng ban, chống lạm dụng kho chung và chống rò rỉ dữ liệu chéo phòng ban).
  - Review Route: `Architecture & Security Review Mandatory`

---

## 1. Context & Goal

Khi một Nhân viên (`Employee`) trong phòng ban nghỉ việc hoặc chuyển công tác:
1. **Ngắt quyền truy cập tức thì (Zero-Day Access Revocation):**
   - Khóa tài khoản (`IsActive = false`), tăng phiên cấp quyền (`AuthorizationVersion`) để vô hiệu hóa ngay lập tức mọi JWT Access Token đang lưu hành (độ trễ 0 giây), thu hồi toàn bộ Refresh Tokens và hủy các mã xác nhận email chưa dùng.
   - **Người cũ mất trắng toàn bộ quyền truy cập:** Không thể đăng nhập, không thể xem hay tải file, và tuyệt đối không còn bất kỳ quyền thao tác nào trên hệ thống.
2. **Bàn giao toàn bộ tài sản số về Kho chung phòng ban (Department Shared Drive Handover):**
   - Tài liệu công việc của nhân viên là tài sản của phòng ban. Toàn bộ tài sản số (Files & Folders) của người nghỉ việc được chuyển giao quyền quản lý về **Kho chung của phòng ban (`DriveKind.DepartmentShared`, `DriveOwnerId = DepartmentId`)** thông qua `IDataHandoverEngine.TransferUserAssetsAsync`.
   - Dữ liệu bàn giao được gom gọn gàng vào Thư mục Bàn giao cô lập: `[Bàn giao] {Tên nhân sự} - {yyyy-MM-dd}` đặt tại cấp cao nhất của Kho chung phòng ban (`ParentFolderId = null`).
   - Cây thư mục con và tệp tin bên dưới được giữ nguyên cấu trúc phân cấp ban đầu, tuyệt đối không bị làm phẳng (No Tree Flattening).
3. **Chính sách Bản chụp Chỉ đọc (Read-Only Snapshot Policy) — Chống Lạm dụng Dung lượng:**
   - **Bản chất nghiệp vụ:** Thư mục Bàn giao là bản chụp lịch sử công việc (Snapshot) của người nghỉ việc tại thời điểm rời đi.
   - **Quyền hạn của Người tiếp nhận:** Người tiếp quản (Đồng nghiệp trong cùng phòng hoặc Nhân sự mới) chỉ được cấp quyền **Xem, Đọc nội dung, Tra cứu metadata và Tải về (View / Read / Download)** trên Thư mục Bàn giao.
   - **Chặn triệt để hành vi Ghi/Tải lên (Write/Upload Restrictions):** Người tiếp nhận **tuyệt đối KHÔNG ĐƯỢC tải tệp mới lên (Upload)**, không thể sửa nội dung tệp trực tiếp, không thể tạo thư mục con mới và không thể xóa tệp trong Thư mục Bàn giao. Cơ chế này loại bỏ hoàn toàn (100%) nguy cơ nhân viên lợi dụng Kho chung để đẩy file rác, phim ảnh hay dữ liệu cá nhân nặng làm tràn Quota của phòng ban.
   - **Ngoại lệ dành cho cấp Quản trị (Management Bypass):** Trưởng phòng (`DepartmentAdmin`) của chính phòng sở hữu Kho chung và TenantAdmin đang quản lý tạm phòng đó (`IsInterimManaged = true`) được miễn trừ khỏi chính sách Chỉ đọc. Hai đối tượng này có toàn quyền ghi trên Thư mục Bàn giao ở **cả 3 kịch bản** (sắp xếp lại cấu trúc, chia sẻ cho nhân viên khác, di chuyển, đổi tên, dọn dẹp hoặc xóa tệp không còn giá trị). Cờ `IsPendingHandover` vẫn được duy trì để ẩn thư mục khỏi nhân viên thường trong phòng ban (`FileAclQuery`, `DriveChildrenReader`); `HandoverLockGuard` kiểm tra vai trò trước khi áp dụng khóa ghi.
   - **Cô lập lâu dài, không có bước mở khóa (v2.0.0):** Thư mục Bàn giao tại Kho chung không có thao tác "xác nhận tiếp nhận"; cờ `IsPendingHandover` giữ nguyên `true` suốt vòng đời thư mục. Nhân viên khác trong phòng chỉ truy cập được phần tài liệu mà cấp quản lý **chủ động** chia sẻ cho họ hoặc di chuyển ra ngoài Thư mục Bàn giao.
   - **Người tiếp nhận được thông báo (v2.0.0):** Ngay sau khi offboard thành công, người tiếp nhận nhận thông báo cho biết tên Thư mục Bàn giao, vị trí trong Kho chung và quyền chỉ xem; khi duyệt Kho chung, thư mục hiển thị nhãn nhận biết dành riêng cho người tiếp nhận.
   - **Quy trình tiếp tục phát triển công việc (Work Continuity via Copying):** Khi người tiếp quản cần tiếp tục chỉnh sửa, cập nhật báo cáo hoặc hợp đồng dang dở của người cũ, họ sử dụng thao tác **Sao chép (Copy)** tệp tin đó sang Kho cá nhân (`DriveKind.Personal`) của mình hoặc thư mục dự án riêng có thẩm quyền. Lúc này, dung lượng của tệp sao chép mới phát sinh sẽ được tính vào Quota cá nhân của chính người tiếp nhận theo đúng quy định.
4. **Phân quyền Tiếp quản Công việc mà Không Làm Xáo Trộn Kho Cá nhân:**
   - **Kịch bản 1 (Bàn giao cho Đồng nghiệp trong cùng phòng ban):** Chỉ định một nhân viên khác trong cùng phòng ban (`TargetUser.DepartmentId == Employee.DepartmentId`) tiếp quản công việc đang chạy. Người nhận **giữ nguyên vai trò `Employee` (không thăng chức)**. Đồng nghiệp này được cấp quyền Truy cập Chỉ đọc (Viewer/Read-only) trên Thư mục Bàn giao tại Kho chung phòng ban. Kho riêng cá nhân (`DriveKind.Personal`) của đồng nghiệp hoàn toàn không bị xáo trộn.
   - **Kịch bản 2 (Bàn giao cho Trưởng phòng - DepartmentAdmin Custody):** Khi chưa phân công được nhân sự cụ thể, dữ liệu được gom về Kho chung phòng ban dưới sự quản lý trực tiếp của Trưởng phòng (`DepartmentAdmin`) để lưu trữ tập trung tài liệu chuyên môn. Trưởng phòng có **toàn quyền ghi** trên Thư mục Bàn giao: sắp xếp lại cấu trúc, chia sẻ cho nhân viên khác, di chuyển tệp, đổi tên, dọn dẹp hoặc xóa. Kho cá nhân của Trưởng phòng hoàn toàn sạch sẽ, không bị lẫn lộn dữ liệu của nhân viên cũ.
   - **Kịch bản 3 (Mời Nhân sự Mới qua Email & Kế thừa Dữ liệu - Gmail Invitation):** Nhập Email của nhân viên mới tuyển dụng từ bên ngoài (`NewEmployeeEmail`); hệ thống khởi tạo tài khoản mới với vai trò `Employee`, sinh mã kích hoạt (48 giờ) và gửi Gmail mời nhận việc, đồng thời phân công nhân sự mới quyền truy cập chỉ đọc vào Thư mục Bàn giao tại Kho chung phòng ban.
5. **Cơ chế Kế thừa & Tái bàn giao Linh hoạt Sau này (Flexible Re-handover):**
   - Vì toàn bộ tài liệu nằm an toàn, tập trung tại Thư mục Bàn giao trong Kho chung phòng ban, khi nào phòng ban tuyển dụng được nhân sự mới gia nhập sau này hoặc khi cần phân công lại dự án, Trưởng phòng (`DepartmentAdmin`) có toàn quyền tiếp tục bàn giao / phân phối / chuyển giao thư mục này cho nhân viên mới đó hoặc cho đồng nghiệp khác mà không gặp bất kỳ rào cản kỹ thuật hay xung đột phân vùng nào.
   - Khi Trưởng phòng vắng mặt (đang trong quy trình offboard hoặc vacant), TenantAdmin đang quản lý tạm phòng ban (`IsInterimManaged = true`) kế thừa toàn quyền quản trị trên Thư mục Bàn giao để đảm bảo không có thư mục nào bị kẹt vĩnh viễn.
6. **Thu hồi Quota Cá nhân: trả phần chưa dùng, giữ phần đã dùng cho Kho chung (Zero Quota Leakage):**
   - Quota cá nhân của người nghỉ việc được tách làm hai phần theo từng phần phân bổ (theo provider):
     - **Phần chưa dùng** `max(0, Granted − Used)` được **trả về quỹ phòng ban** (giảm `AllocatedToChildrenBytes` của phòng), Trưởng phòng có thể cấp lại cho nhân sự khác.
     - **Phần đã dùng** (dung lượng dữ liệu bàn giao) được **chuyển sang hạn mức Kho chung phòng ban** (`QuotaOwnerKind.DepartmentShared`), giữ nguyên provider và liên kết file. Kho chung được cấp thêm đúng bằng dung lượng dữ liệu nhận vào, nên dung lượng còn trống của Kho chung không đổi.
   - Trường hợp người nghỉ việc đang vượt quota (`Used > Granted`): không có phần trả về; Kho chung nhận toàn bộ `Granted` và toàn bộ `Used`, nên dung lượng trống của Kho chung giảm tương ứng (có thể dẫn tới khóa upload Kho chung; hệ thống đánh giá lại trạng thái khóa sau offboard). Không tự tạo thêm dung lượng.
   - Sau thu hồi, quota cá nhân của người nghỉ việc về 0. Thực thi qua `QuotaAllocationService.ReclaimEmployeeAsync`. Chi tiết kỹ thuật: [QUOTA-RECLAMATION.md](QUOTA-RECLAMATION.md).
   - Dữ liệu trong Thư mục Bàn giao chiếm hạn mức Kho chung lâu dài (kể cả khi chỉ người tiếp nhận được xem). Khi cấp quản lý xóa tệp trong Thư mục Bàn giao, dung lượng được trả về Kho chung (không tự động về quỹ phòng ban); muốn trả về quỹ phòng ban, Trưởng phòng chủ động giảm hạn mức Kho chung.
   - Quota cá nhân (`UserStorageQuota`) của người nhận (Đồng nghiệp hay Trưởng phòng) được giữ nguyên 100%, không bị cộng dồn hay thâm hụt dung lượng lưu trữ riêng.
7. **Dọn dẹp phiên tải dở dang (In-flight Upload Cleanup):** Tự động hủy (`Abort`) toàn bộ `FileUploadSession` đang pending của người nghỉ việc và giải phóng `QuotaReservation` tương ứng về 0 qua `IDataHandoverEngine.RevokeUserAccessAsync`.
8. **Thẩm quyền thực hiện:** Quản trị viên Tổ chức (`TenantAdmin`) lẫn Trưởng phòng ban trực tiếp (`DepartmentAdmin`).

---

## 2. Actors & Permissions Matrix

- **Actors có thẩm quyền thực hiện:**
  - `DepartmentAdmin`: Trưởng phòng trực tiếp của nhân viên nghỉ việc (`Caller.DepartmentId == Employee.DepartmentId`).
  - `TenantAdmin`: Quản trị viên Tổ chức (`Caller.TenantId == Employee.TenantId`).
- **Target User (Người tiếp nhận bàn giao / Phụ trách công việc):**
  - Đồng nghiệp trong cùng phòng ban (`Role = Employee`, có `DepartmentId == Employee.DepartmentId`).
  - Trưởng phòng (`Role = DepartmentAdmin`, thuộc cùng `DepartmentId`).
  - Nhân viên mới từ bên ngoài (`NewEmployeeEmail`), được mời qua Gmail.
- **Offboarded User (Người nghỉ việc):** Nhân viên (`Employee`) đang hoạt động (`IsActive = true`) trong phòng ban.

### Ma trận Quyền Hạn Sau Khi Hoàn tất Offboard (Chính sách Phương án A)

| Đối tượng | Đăng nhập hệ thống | Kho cá nhân của mình (`Personal Drive`) | Thư mục bàn giao `[Bàn giao]...` tại Kho chung | Hành vi Ghi / Tải lên mới vào Thư mục Bàn giao | Quyền tái bàn giao sau này |
| :--- | :---: | :---: | :---: | :---: | :---: |
| **Nhân viên CŨ (Nghỉ việc)** | ❌ **BỊ CHẶN 100%** | ❌ Bị thu hồi / Quota = 0 | ❌ **KHÔNG CÓ QUYỀN** | ❌ Bị chặn | ❌ Không |
| **Nhân viên ĐƯỢC CHỈ ĐỊNH** |  Bình thường |  Nguyên vẹn (không xáo trộn) | 👁️ **Chỉ đọc (Xem & Tải về)** | ❌ **BỊ CHẶN (403 Forbidden)**<br/>*(Phải copy sang kho cá nhân)* | ❌ Không |
| **Trưởng phòng (Lead)** |  Bình thường |  Nguyên vẹn (không bị ô nhiễm) |  **Toàn quyền Quản trị & Giám sát** |  Quản trị theo quyền Lead |  **Có (Tái bàn giao cho người khác)** |
| **TenantAdmin quản lý tạm** |  Bình thường |  Nguyên vẹn |  **Toàn quyền Quản trị (kế thừa khi Lead vắng)** |  Quản trị theo quyền Interim |  **Có (Thay Lead tái bàn giao)** |
| **Đồng nghiệp khác trong phòng** |  Bình thường |  Nguyên vẹn | ❌ **Không thấy thư mục** (chỉ thấy phần được quản lý chủ động chia sẻ hoặc di chuyển ra ngoài) | ❌ Bị chặn | ❌ Không |

---

## 3. Functional Requirements (EARS)

### Nhóm 1: Xác thực & Khóa quyền truy cập tức thì (Zero-Day Revocation)
- **EARS-01 (Event-driven):** `WHEN` Quản trị viên (`TenantAdmin` hoặc `DepartmentAdmin` trực tiếp) gửi yêu cầu `OffboardEmployeeCommand` hợp lệ, hệ thống `SHALL` lập tức cập nhật trạng thái của nhân viên nghỉ việc sang `IsActive = false` và tăng giá trị `AuthorizationVersion` lên 1 đơn vị.
- **EARS-02 (Ubiquitous):** Hệ thống `SHALL` từ chối ngay lập tức mọi yêu cầu API mang JWT Access Token có `auth_ver` nhỏ hơn `User.AuthorizationVersion` của tài khoản nhân viên nghỉ việc (độ trễ từ chối 0 giây).
- **EARS-03 (Event-driven):** `WHEN` tài khoản bị vô hiệu hóa, hệ thống `SHALL` thu hồi toàn bộ `RefreshToken` và hủy bỏ các `EmailVerificationToken` chưa sử dụng của tài khoản đó.
- **EARS-04 (Event-driven / Cleanup):** `WHEN` vô hiệu hóa tài khoản, hệ thống `SHALL` tự động chuyển trạng thái toàn bộ các phiên tải lên (`FileUploadSession`) đang ở trạng thái `Pending` hoặc `InProgress` của người đó sang `Failed/Aborted`, đồng thời giải phóng `QuotaReservation` tương ứng về 0 (thực thi qua `IDataHandoverEngine.RevokeUserAccessAsync`).

### Nhóm 2: Bàn giao Tệp tin & Thư mục về Kho chung Phòng ban (Data Transfer)
- **EARS-05 (Event-driven):** `WHEN` thực thi bàn giao dữ liệu, hệ thống `SHALL` tự động tạo một Thư mục Bàn giao cô lập trong Kho chung của phòng ban (`DriveKind.DepartmentShared`, `DriveOwnerId = DepartmentId`, `DepartmentId = dept.Id`, `ParentFolderId = null`) với tên định dạng `[Bàn giao] {OffboardedUser.FullName} - {yyyy-MM-dd}` dưới dạng Bản chụp Chỉ đọc (Read-only Snapshot).
- **EARS-06 (Event-driven):** `WHEN` chuyển giao dữ liệu, hệ thống `SHALL` thông qua `IDataHandoverEngine.TransferUserAssetsAsync` để cập nhật `DriveKind = DepartmentShared` và `DriveOwnerId = DepartmentId` cho toàn bộ các `Folder` và `FileEntry` thuộc sở hữu của người nghỉ việc, đồng thời chuyển các thư mục cấp cao nhất và các tệp tin rời rạc (loose files) làm con của Thư mục Bàn giao vừa tạo. Cây thư mục phân cấp bên dưới giữ nguyên cấu trúc phân cấp, tuyệt đối không bị làm phẳng.
- **EARS-07 (State-driven):** `WHILE` chuyển giao dữ liệu, hệ thống `SHALL` bảo lưu toàn bộ các liên kết chia sẻ nội bộ (`FileShare`) của các file bàn giao (outgoing shares) để các thành viên khác trong phòng ban tiếp tục truy cập làm việc bình thường.
- **EARS-08 (Event-driven):** `WHEN` hoàn tất chuyển giao, hệ thống `SHALL` thu hồi toàn bộ quyền truy cập của người nghỉ việc đối với các tệp tin được người khác chia sẻ cho họ (incoming shares).
- **EARS-09 (Optional / Re-handover Capability):** `WHERE` thư mục `[Bàn giao] {OffboardedUser.FullName} - {yyyy-MM-dd}` đã nằm trong Kho chung phòng ban, Trưởng phòng `DepartmentAdmin` `SHALL` có thẩm quyền phân công, di chuyển hoặc tái bàn giao lại thư mục này cho nhân viên mới tuyển dụng sau này hoặc cho đồng nghiệp khác trong phòng ban khi phát sinh nhu cầu tiếp quản.

### Nhóm 3: Điều phối Quota & Bảo toàn Vai trò (Quota & Role Integrity)
- **EARS-10 (Event-driven / Thu hồi Quota người cũ — làm rõ v2.0.0):** `WHEN` vô hiệu hóa nhân viên, với mỗi phần phân bổ quota cá nhân của người nghỉ việc, hệ thống `SHALL`:
  - trả phần chưa dùng `max(0, GrantedBytes − UsedBytes)` về quỹ phòng ban (giảm `AllocatedToChildrenBytes` của phân bổ phòng ban tương ứng);
  - chuyển phần còn lại (cả `GrantedBytes` còn lại và toàn bộ `UsedBytes`) sang hạn mức Kho chung phòng ban (`QuotaOwnerKind.DepartmentShared`), giữ nguyên provider, root allocation và liên kết `FileEntry`;
  - đặt quota cá nhân của người cũ về 0 và cập nhật tổng `SharedQuotaBytes`/`SharedUsedBytes` của phòng ban;
  - ghi `AuditLog` `EmployeeQuotaReclaimed` gồm `PreviousQuotaBytes`, `RetainedQuotaBytes`, `ReturnedQuotaBytes`.
  - `IF` dữ liệu quota không nhất quán (phân bổ cá nhân không có cha là phòng ban của nhân viên, sai provider/root, bộ đếm âm hoặc bộ đếm phòng ban không đủ), `THEN` hệ thống `SHALL` từ chối offboard và rollback toàn bộ, yêu cầu đối soát trước.
- **EARS-11 (State-driven / Bảo toàn Quota Kho cá nhân Người nhận):** `WHEN` bàn giao dữ liệu vào Kho chung phòng ban, hệ thống `SHALL` tính dung lượng tài sản chuyển giao vào Kho chung phòng ban, giữ nguyên Quota cá nhân (`UserStorageQuota`) của người tiếp nhận (đồng nghiệp hoặc Trưởng phòng), tuyệt đối không làm cộng dồn hay thâm hụt dung lượng lưu trữ riêng của họ.
- **EARS-12 (Event-driven / Kịch bản 1: Bàn giao cho Đồng nghiệp):** `WHEN` bàn giao dữ liệu cho đồng nghiệp trong cùng phòng ban (`TargetUser`), hệ thống `SHALL` giữ nguyên vai trò `Employee` của `TargetUser` (tuyệt đối không thăng chức lên `DepartmentAdmin`), và cấp quyền Chỉ đọc (`Viewer/Read-only`) trên Thư mục Bàn giao trong Kho chung phòng ban để người nhận tra cứu và sao chép phục vụ công việc.
- **EARS-13 (Optional / Kịch bản 2: Bàn giao cho Trưởng phòng Custody):** `WHERE` `TargetUser` là Trưởng phòng (`DepartmentAdmin`), hệ thống `SHALL` gom dữ liệu về Kho chung phòng ban dưới sự quản lý trực tiếp của Trưởng phòng để làm tài liệu chuyên môn chung của phòng ban khi chưa phân công được người nhận cụ thể; kho riêng của Trưởng phòng hoàn toàn sạch sẽ. Trưởng phòng có toàn quyền ghi trên Thư mục Bàn giao theo EARS-25a (sắp xếp, chia sẻ lại, dọn dẹp); không cấp thêm `ResourceGrant` riêng vì quyền DepartmentAdmin trên Kho chung đã bao hàm.
- **EARS-14 (Optional / Kịch bản 3: Mời nhân viên mới qua Email):** `WHERE` Caller cung cấp `NewEmployeeEmail`, hệ thống `SHALL` khởi tạo tài khoản `User` mới (`Email = NewEmployeeEmail`, `IsActive = false`, `EmailConfirmed = false`, vai trò `Employee`, `DepartmentId = department.Id`), cấp Quota ban đầu từ Quỹ phòng ban cho nhân sự mới theo chính sách phòng ban, tạo mã kích hoạt 48 giờ và gửi Gmail mời nhận việc. Thông tin về tài liệu bàn giao được truyền đạt qua thông báo in-app theo EARS-27 (nội dung Gmail kích hoạt không thay đổi).
- **EARS-15 (Event-driven / Audit Trail):** `WHEN` quy trình hoàn tất thành công, hệ thống `SHALL` ghi bản ghi `AuditLog` loại `OFFBOARD_EMPLOYEE` chứa chi tiết: `OffboardedUserId`, `TargetUserId`, `HandoverScenario`, số file, tổng số byte chuyển giao, và ID của Thư mục Bàn giao.

### Nhóm 4: Xử lý Điều kiện Ngoại lệ (Unwanted Behaviors)
- **EARS-16 (Unwanted / Cross-Tenant IDOR):** `IF` `TenantId` trong request không khớp với `TenantId` từ JWT Token của caller, hoặc nhân viên nghỉ việc không thuộc cùng `TenantId`, `THEN` hệ thống `SHALL` từ chối với lỗi `403 Forbidden` (`"Không có quyền thao tác trên tổ chức khác."`).
- **EARS-17 (Unwanted / Cross-Department Unauthorized):** `IF` Caller là `DepartmentAdmin` nhưng `EmployeeId` không thuộc phòng ban do Caller quản lý, `THEN` hệ thống `SHALL` từ chối với lỗi `403 Forbidden` (`"Trưởng phòng chỉ có quyền vô hiệu hóa nhân viên thuộc phòng ban của mình."`).
- **EARS-18 (Unwanted / Offboard Non-Employee):** `IF` người bị vô hiệu hóa có vai trò là `DepartmentAdmin` hoặc `TenantAdmin`, `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Tài khoản chỉ định không phải là Nhân viên (Employee). Vui lòng sử dụng chức năng bàn giao Trưởng phòng tương ứng."`).
- **EARS-19 (Unwanted / Target Not In Same Department):** `IF` `TargetUser` được chỉ định là `Employee` nhưng không thuộc cùng `DepartmentId` với nhân viên nghỉ việc, `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Đồng nghiệp tiếp nhận bàn giao phải thuộc cùng phòng ban với người nghỉ việc."`).
- **EARS-20 (Unwanted / Self Handover):** `IF` `EmployeeId == TargetUserId`, `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Không thể tự bàn giao dữ liệu cho chính người đang nghỉ việc."`).
- **EARS-21 (Unwanted / Target Inactive):** `IF` `TargetUser` được chỉ định không tồn tại hoặc đang bị vô hiệu hóa (`IsActive = false`), `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Người tiếp nhận bàn giao không tồn tại hoặc đang bị vô hiệu hóa."`).
- **EARS-22 (Unwanted / Dual Or Missing Target):** `IF` request không cung cấp `TargetUserId` lẫn `NewEmployeeEmail`, hoặc cung cấp đồng thời cả hai, `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Vui lòng chọn duy nhất một hình thức: Chỉ định người tiếp nhận có sẵn hoặc Mời nhân viên mới qua Email."`).
- **EARS-23 (Unwanted / New Employee Email Conflict):** `IF` `NewEmployeeEmail` đã tồn tại trong hệ thống và đang hoạt động (`IsActive = true`), `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Email '{NewEmployeeEmail}' đã tồn tại trong hệ thống. Vui lòng chọn người dùng có sẵn hoặc sử dụng email khác."`).
- **EARS-24 (Unwanted / Write Attempt in Read-Only Handover Folder):** `IF` Người tiếp nhận hoặc bất kỳ nhân sự nào không phải cấp quản lý (`DepartmentAdmin`/`TenantAdmin`) gửi yêu cầu tải tệp tin lên (`UploadFileCommand`), tạo thư mục con mới, chỉnh sửa hoặc xóa tệp tin bên trong Thư mục Bàn giao `[Bàn giao]...`, `THEN` hệ thống `SHALL` từ chối với mã lỗi `403 Forbidden` (`"Thư mục bàn giao là bản chụp chỉ đọc (Read-only Snapshot). Vui lòng sao chép tệp tin sang kho của bạn để tiếp tục chỉnh sửa."`).

### Nhóm 5: Quyền Quản trị Thư mục Bàn giao (Handover Folder Management)
- **EARS-25 (State-driven / HandoverLockGuard Bypass):** `WHILE` Thư mục Bàn giao có cờ `IsPendingHandover = true` trong Kho chung phòng ban (`DriveKind.DepartmentShared`), `HandoverLockGuard` `SHALL` cho phép thao tác ghi (tạo thư mục, tải lên, đổi tên, di chuyển, xóa vào thùng rác, xóa hẳn, chia sẻ, quản lý quyền truy cập) khi người thực hiện thỏa một trong hai điều kiện sau:
  - (a) Là `DepartmentAdmin` của chính phòng ban sở hữu Kho chung (`caller.DepartmentId == folder.DepartmentId`), **bất kể kịch bản bàn giao nào** (DesignatedColleague, DepartmentAdminCustody hay InviteNewEmployee).
  - (b) Là `TenantAdmin` đang quản lý tạm phòng ban đó (`Department.IsInterimManaged = true` và `Department.InterimManagedByUserId == caller.Id`).
  - Mọi đối tượng khác (người tiếp nhận có quyền Viewer, nhân viên thường, DepartmentAdmin phòng khác) vẫn bị chặn ghi như EARS-24.
  - Cờ `IsPendingHandover` **không được bỏ** khi cho phép ghi: cờ này đồng thời đóng vai trò ẩn thư mục khỏi danh sách thư mục Kho chung đối với nhân viên thường (`FileAclQuery`, `DriveChildrenReader`).
  - Khi cấp quản lý di chuyển thư mục con hoặc tệp ra ngoài Thư mục Bàn giao, phần được di chuyển không còn chịu cô lập và hiển thị (chỉ đọc) với nhân viên trong phòng theo quyền Kho chung. Đây được coi là hành động công khai chủ động của quản lý, không phải lỗi rò rỉ.
- **EARS-26 (Unwanted / Không có bước mở khóa tại Kho chung — v2.0.0):** `IF` bất kỳ ai (kể cả `DepartmentAdmin` hoặc TenantAdmin quản lý tạm) gửi yêu cầu xác nhận tiếp nhận bàn giao (`ConfirmHandoverReceipt`) trên Thư mục Bàn giao thuộc Kho chung (`DriveKind.DepartmentShared`), `THEN` hệ thống `SHALL` từ chối với mã lỗi `400 BadRequest` (`"Thư mục bàn giao tại Kho chung không có bước xác nhận tiếp nhận."`), `SHALL NOT` thay đổi cờ `IsPendingHandover`, cấu trúc thư mục, `ResourceGrant` hay dữ liệu trên Storage Provider. Hành vi xác nhận trên thư mục `DriveKind.Personal` (thuộc feature `offboard-department-admin`) không bị ảnh hưởng.

### Nhóm 6: Người tiếp nhận nhận biết tài liệu bàn giao (Recipient Awareness — v2.0.0)
- **EARS-27 (Event-driven / Thông báo người tiếp nhận):** `WHEN` offboard nhân viên hoàn tất và transaction đã commit, hệ thống `SHALL` tạo thông báo in-app loại `HandoverReceived` cho người tiếp nhận (`TargetUser` ở cả 3 kịch bản, gồm Trưởng phòng ở kịch bản Custody), nội dung gồm: họ tên người nghỉ việc, tên Thư mục Bàn giao, vị trí "Kho chung phòng ban" và quyền "Chỉ xem" (với kịch bản Custody: "Trưởng phòng lưu giữ").
  - Với kịch bản 1 và 2, hệ thống `SHALL` đồng thời gửi email best-effort cùng nội dung.
  - Với kịch bản 3 (nhân sự mới chưa kích hoạt), hệ thống `SHALL` chỉ tạo thông báo in-app (hiển thị khi đăng nhập lần đầu) và `SHALL NOT` gửi email riêng.
  - Lỗi khi tạo thông báo hoặc gửi email `SHALL NOT` làm rollback hay làm thất bại thao tác offboard; lỗi chỉ được ghi log.
- **EARS-28 (State-driven / Nhãn nhận biết trên Thư mục Bàn giao):** `WHILE` người dùng duyệt Kho chung phòng ban và Thư mục Bàn giao có `IsPendingHandover = true`, hệ thống `SHALL` cung cấp thông tin nhận biết theo người xem:
  - Người có `ResourceGrant` Viewer trên Thư mục Bàn giao thấy nhãn **"Bàn giao cho bạn · Chỉ xem"**.
  - Cấp quản lý (EARS-25a/b) thấy nhãn **"Bàn giao cho: {Họ tên người tiếp nhận}"**; nếu thư mục không có `ResourceGrant` Viewer nào (kịch bản Custody) thì thấy **"Trưởng phòng lưu giữ"**.
  - Nhãn `"Chờ xác nhận"` và nút xác nhận tiếp nhận `SHALL NOT` hiển thị trên thư mục thuộc Kho chung.
  - Thông tin nhận biết được suy ra từ dữ liệu hiện có (`ResourceGrant`, `IsPendingHandover`); không bổ sung cột hay bảng mới.

---

## 4. Non-Functional Requirements (NFR)

- **NFR-SEC-01 (Zero-Day Revocation):** Độ trễ từ chối JWT Access Token cũ phải bằng 0 giây (Middleware xác thực kiểm tra tức thì `claim.auth_ver == user.AuthorizationVersion`).
- **NFR-DATA-01 (Zero Quota Leakage):** Bảo đảm toàn vẹn dung lượng lưu trữ: `Tổng Quota Phòng ban = Tổng Đã Dùng + Tổng Khả Dụng`; sai số bằng đúng 0 byte.
- **NFR-PERF-01 (Thời gian phản hồi):** Quá trình khóa tài khoản và bàn giao đồng bộ cho tập dữ liệu thông thường (<= 500 files) phải hoàn tất trong vòng <= 2000ms.
- **NFR-TX-01 (Tính nguyên tử Atomic):** Thao tác khóa tài khoản, thu hồi token, dọn sessions, tạo thư mục bàn giao trong Kho chung phòng ban, đổi `DriveKind/DriveOwnerId` của Files/Folders và hoàn trả Quota phải được đóng gói trong một Database Transaction duy nhất (`IsolationLevel.ReadCommitted`). Nếu bất kỳ bước nào thất bại, toàn bộ giao dịch phải được rollback 100%. Gửi Gmail và thông báo người tiếp nhận (EARS-27) được thực hiện sau khi commit transaction thành công, theo cơ chế best-effort.

---

## 5. Data Model & Error Contract

### Handover Scenario Enum
```csharp
namespace CleanArchCqrs.Application.Features.UserLifecycle.Commands.OffboardEmployee;

public enum EmployeeHandoverScenario
{
    DesignatedColleague = 1,     // Bàn giao cho đồng nghiệp trong cùng phòng ban (Read-only access)
    DepartmentAdminCustody = 2,  // Bàn giao cho Trưởng phòng gom về kho chung chuyên môn
    InviteNewEmployee = 3        // Mời nhân sự mới qua Gmail và cấp quyền tiếp nhận (Read-only access)
}
```

### Command (Application Layer)
```csharp
namespace CleanArchCqrs.Application.Features.UserLifecycle.Commands.OffboardEmployee;

public record OffboardEmployeeCommand(
    Guid TenantId,
    Guid EmployeeId,
    Guid? TargetUserId = null,
    string? NewEmployeeEmail = null,
    string? NewEmployeeFirstName = null,
    string? NewEmployeeLastName = null,
    string? NewEmployeePhoneNumber = null,
    string? HandoverReason = null
) : IRequest<Result<OffboardEmployeeResultDto>>;
```

### Request Payload (API Layer)
```csharp
public record OffboardEmployeeRequest(
    Guid EmployeeId,
    Guid? TargetUserId = null,
    string? NewEmployeeEmail = null,
    string? NewEmployeeFirstName = null,
    string? NewEmployeeLastName = null,
    string? NewEmployeePhoneNumber = null,
    string? HandoverReason = null
);
```

### Response DTO
```csharp
public record OffboardEmployeeResultDto(
    Guid OffboardedUserId,
    Guid TargetUserId,
    string TargetUserName,
    EmployeeHandoverScenario Scenario,
    Guid HandoverFolderId,
    string HandoverFolderName,
    int TransferredFilesCount,
    long TransferredBytes,
    int TransferredFoldersCount,
    int AbortedUploadSessionsCount,
    long ReclaimedQuotaBytes,             // Tổng quota cá nhân trước offboard (giữ để tương thích)
    DateTime OffboardedAt,
    long ReturnedQuotaBytes = 0,          // Phần chưa dùng trả về quỹ phòng ban
    long RetainedQuotaBytes = 0,          // Phần chuyển sang Kho chung (gồm cả quota tệp liên kết được chuyển thật)
    long ReleasedUploadReservationBytes = 0 // Quota logic hoàn lại từ các phiên upload bị hủy
);
```

### HTTP Endpoints & Authorization
- **URL 1 (Dành cho TenantAdmin):** `POST /api/tenant/{tenantId}/employees/offboard`
  - Policy: `tenant.admin` hoặc `user.manage`
- **URL 2 (Dành cho DepartmentAdmin):** `POST /api/department/employees/offboard`
  - Policy: `department.manage` hoặc `department.admin`
- **Status Codes:**
  - `200 OK`: Vô hiệu hóa và bàn giao thành công vào Kho chung phòng ban (Chế độ Chỉ đọc).
  - `400 Bad Request`: Vi phạm ràng buộc dữ liệu hoặc logic nghiệp vụ (sai phòng ban, tự bàn giao, email trùng...).
  - `401 Unauthorized`: Chưa đăng nhập hoặc token không hợp lệ.
  - `403 Forbidden`: IDOR / Truy cập trái phép tổ chức/phòng ban khác / Cố tình ghi vào Thư mục Bàn giao Chỉ đọc.
  - `500 Internal Server Error`: Lỗi hạ tầng hoặc giao dịch CSDL thất bại.

---

## 6. Acceptance Criteria (BDD Gherkin Scenarios)

### Kịch bản 1: Bàn giao dữ liệu nhân viên nghỉ việc cho đồng nghiệp trong cùng phòng ban (Read-Only)
```gherkin
Scenario: DepartmentAdmin bàn giao dữ liệu nhân viên nghỉ việc cho đồng nghiệp trong cùng phòng ban
  Given Trưởng phòng "lead_it@acme.com" quản lý phòng "Kỹ Thuật"
  And Nhân viên "dev_a@acme.com" thuộc phòng "Kỹ Thuật" xin nghỉ việc (có 10 files, dung lượng 2GB, Quota 10GB)
  And Đồng nghiệp "dev_b@acme.com" đang hoạt động trong phòng "Kỹ Thuật" (Quota cá nhân 10GB, đã dùng 3GB)
  When "lead_it@acme.com" gửi yêu cầu Offboard cho "dev_a@acme.com" với TargetUser là "dev_b@acme.com"
  Then tài khoản "dev_a@acme.com" bị vô hiệu hóa (IsActive = false)
  And AuthorizationVersion của "dev_a@acme.com" tăng lên 1 đơn vị
  And toàn bộ RefreshToken của "dev_a@acme.com" bị thu hồi
  And hệ thống tạo thư mục "[Bàn giao] Dev A - {Hôm nay}" trong Kho chung của phòng "Kỹ Thuật" (DriveKind = DepartmentShared)
  And toàn bộ 10 files và các thư mục của "dev_a@acme.com" được chuyển quyền quản lý sang Kho chung phòng ban
  And vai trò của "dev_b@acme.com" VẪN GIỮ NGUYÊN là "Employee" (tuyệt đối không thăng chức lên DepartmentAdmin)
  And "dev_b@acme.com" được cấp quyền Chỉ đọc (Viewer/Read-only) trên thư mục bàn giao này
  And Quota cá nhân của "dev_b@acme.com" KHÔNG BỊ XÁO TRỘN (vẫn giữ nguyên 10GB Quota và 3GB UsedBytes)
  And 8GB chưa dùng trong quota của "dev_a@acme.com" được trả về quỹ phòng ban "Kỹ Thuật" (ReturnedQuotaBytes = 8GB)
  And 2GB đã dùng được chuyển sang hạn mức Kho chung phòng "Kỹ Thuật" (RetainedQuotaBytes = 2GB; SharedQuotaBytes và SharedUsedBytes cùng tăng 2GB, dung lượng trống Kho chung không đổi)
  And quota cá nhân của "dev_a@acme.com" về 0
  And tổng hạn mức Quota của phòng "Kỹ Thuật" được bảo toàn (Zero Quota Leakage)
  And ghi nhận AuditLog cho sự kiện "OFFBOARD_EMPLOYEE" với Scenario là "DesignatedColleague"
  And trả về mã HTTP 200 OK
```

### Kịch bản 2: Người tiếp nhận cố tình tải tệp mới vào Thư mục Bàn giao bị từ chối 403 Forbidden
```gherkin
Scenario: Đồng nghiệp tiếp nhận cố tình tải thêm file mới trực tiếp vào Thư mục Bàn giao
  Given Thư mục "[Bàn giao] Dev A - 2026-10-30" tại Kho chung phòng ban đang ở chế độ Chỉ đọc (Read-only)
  And Đồng nghiệp "dev_b@acme.com" có quyền truy cập chỉ đọc vào thư mục này
  When "dev_b@acme.com" gửi yêu cầu UploadFileCommand tải tệp "phim_4k.mkv" vào Thư mục Bàn giao này
  Then hệ thống từ chối yêu cầu với mã HTTP 403 Forbidden
  And thông báo lỗi: "Thư mục bàn giao là bản chụp chỉ đọc (Read-only Snapshot). Vui lòng sao chép tệp tin sang kho của bạn để tiếp tục chỉnh sửa."
  And dung lượng Quota của phòng ban không bị thay đổi
```

### Kịch bản 3: Người tiếp nhận sao chép tệp từ Thư mục Bàn giao sang Kho cá nhân để tiếp tục công việc
```gherkin
Scenario: Đồng nghiệp tiếp nhận sao chép tệp báo cáo từ Thư mục Bàn giao sang Kho cá nhân để cập nhật
  Given Thư mục "[Bàn giao] Dev A - 2026-10-30" chứa tệp "BaoCaoTienDo.docx" (dung lượng 5MB)
  And Đồng nghiệp "dev_b@acme.com" có Quota cá nhân 10GB, đã dùng 3GB
  When "dev_b@acme.com" thực hiện sao chép (Copy) tệp "BaoCaoTienDo.docx" sang Kho cá nhân của mình
  Then hệ thống tạo bản sao tệp mới trong Kho cá nhân của "dev_b@acme.com"
  And tệp gốc trong Thư mục Bàn giao vẫn giữ nguyên nguyên trạng
  And dung lượng Quota cá nhân của "dev_b@acme.com" được tính thêm 5MB (UsedBytes = 3GB + 5MB)
  And "dev_b@acme.com" có toàn quyền chỉnh sửa và cập nhật trên bản sao này
```

### Kịch bản 4: Bàn giao trực tiếp cho Trưởng phòng gom về kho chuyên môn của phòng ban (Custody)
```gherkin
Scenario: TenantAdmin hoặc DepartmentAdmin chỉ định bàn giao dữ liệu nhân viên cho Trưởng phòng (Custody)
  Given Nhân viên "tester@acme.com" thuộc phòng "QA" nghỉ việc (Quota 15GB, đã dùng 10GB)
  And Trưởng phòng "lead_qa@acme.com" quản lý phòng "QA" (Quota cá nhân 20GB, đã dùng 15GB)
  When gửi yêu cầu Offboard cho "tester@acme.com" với TargetUser là "lead_qa@acme.com"
  Then tài khoản "tester@acme.com" bị vô hiệu hóa và ngắt quyền tức thì (Zero-Day Revocation)
  And toàn bộ files và folders được chuyển vào thư mục "[Bàn giao] Tester - {Hôm nay}" trong Kho chung của phòng "QA" (DriveKind = DepartmentShared)
  And Trưởng phòng "lead_qa@acme.com" trực tiếp quản lý và giám sát thư mục này tại Kho chung
  And Kho riêng và Quota cá nhân của Trưởng phòng hoàn toàn sạch sẽ, không bị lẫn lộn dữ liệu người cũ (giữ nguyên 20GB Quota và 15GB UsedBytes)
  And 5GB chưa dùng trong quota của "tester@acme.com" được trả về quỹ phòng ban "QA" (ReturnedQuotaBytes = 5GB)
  And 10GB đã dùng được chuyển sang hạn mức Kho chung phòng "QA" (RetainedQuotaBytes = 10GB)
  And tổng dung lượng Quota toàn phòng ban được bảo toàn (Zero Quota Leakage)
  And trả về mã HTTP 200 OK
```

### Kịch bản 5: Mời nhân sự mới qua Gmail và bàn giao tài liệu kế thừa
```gherkin
Scenario: Offboard nhân viên và mời nhân sự mới qua Gmail để kế thừa công việc
  Given Nhân viên "dev_old@acme.com" thuộc phòng "Kỹ Thuật" nghỉ việc (Quota 10GB, đã dùng 4GB)
  When gửi yêu cầu Offboard cho "dev_old@acme.com" kèm NewEmployeeEmail = "dev_new@acme.com"
  Then tài khoản "dev_old@acme.com" bị vô hiệu hóa ngay lập tức
  And hệ thống khởi tạo tài khoản mới cho "dev_new@acme.com" với vai trò Employee (IsActive = false)
  And tạo thư mục "[Bàn giao] Dev Old - {Hôm nay}" trong Kho chung phòng ban "Kỹ Thuật" chứa toàn bộ files của "dev_old@acme.com" dưới dạng Chỉ đọc
  And sinh mã kích hoạt thời hạn 48 giờ và gửi Gmail mời nhận việc cho "dev_new@acme.com"
  And trả về mã HTTP 200 OK
```

### Kịch bản 6: Tái bàn giao tài liệu từ Kho chung cho nhân viên mới tuyển dụng sau này
```gherkin
Scenario: Trưởng phòng tái bàn giao thư mục tài liệu từ Kho chung cho nhân viên mới tuyển dụng sau này
  Given Thư mục "[Bàn giao] Dev Old - 2026-10-30" đang nằm trong Kho chung phòng ban "Kỹ Thuật"
  And Nhân viên mới "fresher@acme.com" vừa hoàn tất thử việc và gia nhập phòng "Kỹ Thuật"
  When Trưởng phòng "lead_it@acme.com" thực hiện phân công / bàn giao thư mục này cho "fresher@acme.com"
  Then quyền truy cập chỉ đọc vào thư mục được phân phối cho "fresher@acme.com"
  And cấu trúc thư mục không bị gián đoạn hay xáo trộn kho riêng của các nhân sự khác
```

### Kịch bản 7: Từ chối khi Trưởng phòng cố tình offboard nhân viên phòng ban khác
```gherkin
Scenario: Trưởng phòng IT cố tình gửi yêu cầu offboard nhân viên phòng Kế Toán
  Given Trưởng phòng "lead_it@acme.com" thuộc phòng "IT"
  And Nhân viên "accountant@acme.com" thuộc phòng "Kế Toán"
  When "lead_it@acme.com" gửi yêu cầu offboard cho "accountant@acme.com"
  Then hệ thống từ chối yêu cầu với mã HTTP 403 Forbidden
  And thông báo lỗi: "Trưởng phòng chỉ có quyền vô hiệu hóa nhân viên thuộc phòng ban của mình."
  And không có dữ liệu nào bị thay đổi
```

### Kịch bản 8: Từ chối khi chỉ định đồng nghiệp nhận bàn giao thuộc phòng ban khác
```gherkin
Scenario: Chỉ định người tiếp nhận không thuộc cùng phòng ban với nhân viên nghỉ việc
  Given Nhân viên "dev@acme.com" thuộc phòng "IT" nghỉ việc
  And Nhân viên "sales@acme.com" thuộc phòng "Kinh Doanh"
  When gửi yêu cầu offboard cho "dev@acme.com" với TargetUser là "sales@acme.com"
  Then hệ thống từ chối với mã HTTP 400 BadRequest
  And thông báo lỗi: "Đồng nghiệp tiếp nhận bàn giao phải thuộc cùng phòng ban với người nghỉ việc."
```

### Kịch bản 9: Trưởng phòng quản lý Thư mục Bàn giao ở kịch bản Đồng nghiệp (EARS-25a)
```gherkin
Scenario: Trưởng phòng sắp xếp lại Thư mục Bàn giao sau khi offboard cho đồng nghiệp
  Given Nhân viên "dev_a@acme.com" thuộc phòng "IT" đã bị offboard với TargetUser là đồng nghiệp "dev_b@acme.com"
  And Thư mục "[Bàn giao] Dev A - 2026-11-29" đang ở Kho chung phòng "IT" với IsPendingHandover = true
  And Trưởng phòng "lead_it@acme.com" quản lý phòng "IT"
  When "lead_it@acme.com" tạo thư mục con "Dự án Alpha" bên trong Thư mục Bàn giao
  Then hệ thống cho phép tạo thành công (HandoverLockGuard bypass theo EARS-25a)
  When "lead_it@acme.com" di chuyển tệp "BaoCao.docx" vào thư mục con "Dự án Alpha"
  Then hệ thống cho phép di chuyển thành công
  When "lead_it@acme.com" chia sẻ thư mục con "Dự án Alpha" cho nhân viên "dev_c@acme.com"
  Then hệ thống cho phép chia sẻ thành công
  And IsPendingHandover vẫn giữ nguyên true (thư mục vẫn ẩn với nhân viên thường)
  And Đồng nghiệp "dev_b@acme.com" (Viewer) vẫn KHÔNG THỂ tạo, sửa, xóa bên trong Thư mục Bàn giao
```

### Kịch bản 10: Đồng nghiệp có quyền Viewer bị chặn ghi mặc dù Trưởng phòng được phép (EARS-24 vs EARS-25)
```gherkin
Scenario: Đồng nghiệp tiếp nhận cố ghi vào thư mục mà Trưởng phòng vừa sắp xếp
  Given Thư mục "[Bàn giao] Dev A - 2026-11-29" đang ở Kho chung phòng "IT" với IsPendingHandover = true
  And "dev_b@acme.com" có ResourceGrant Viewer trên thư mục này
  When "dev_b@acme.com" cố đổi tên tệp "BaoCao.docx" thành "BaoCao_v2.docx"
  Then hệ thống từ chối với mã HTTP 403 Forbidden
  And thông báo lỗi: "Thư mục bàn giao là bản chụp chỉ đọc (Read-only Snapshot). Vui lòng sao chép tệp tin sang kho của bạn để tiếp tục chỉnh sửa."
```

### Kịch bản 11: TenantAdmin quản lý tạm quản trị Thư mục Bàn giao khi phòng ban thiếu Trưởng phòng (EARS-25b)
```gherkin
Scenario: TenantAdmin quản lý tạm dọn dẹp Thư mục Bàn giao khi phòng ban đang vacant Lead
  Given Phòng "QA" đang ở trạng thái IsInterimManaged = true, InterimManagedByUserId = "tenant_admin@acme.com"
  And Thư mục "[Bàn giao] Tester - 2026-11-29" đang ở Kho chung phòng "QA" với IsPendingHandover = true
  When "tenant_admin@acme.com" xóa tệp "FileRac.tmp" trong Thư mục Bàn giao
  Then hệ thống cho phép xóa thành công (HandoverLockGuard bypass theo EARS-25b)
  And IsPendingHandover vẫn giữ nguyên true
```

### Kịch bản 12: Xác nhận tiếp nhận trên Thư mục Bàn giao tại Kho chung bị từ chối (EARS-26)
```gherkin
Scenario: Trưởng phòng cố xác nhận tiếp nhận thư mục bàn giao tại Kho chung
  Given Thư mục "[Bàn giao] Dev A - 2026-11-29" đang ở Kho chung phòng "IT" với IsPendingHandover = true
  And "dev_b@acme.com" có ResourceGrant Viewer trên thư mục này
  When Trưởng phòng "lead_it@acme.com" gửi yêu cầu xác nhận tiếp nhận bàn giao trên thư mục này
  Then hệ thống từ chối với mã HTTP 400 BadRequest
  And thông báo lỗi: "Thư mục bàn giao tại Kho chung không có bước xác nhận tiếp nhận."
  And IsPendingHandover vẫn giữ nguyên true
  And cấu trúc thư mục con, ResourceGrant của "dev_b@acme.com" và dữ liệu trên Storage Provider không thay đổi
```

### Kịch bản 13: Chỉ người tiếp nhận thấy Thư mục Bàn giao, đồng nghiệp khác không thấy (EARS-25, EARS-28)
```gherkin
Scenario: Người tiếp nhận và đồng nghiệp khác cùng duyệt Kho chung
  Given Thư mục "[Bàn giao] Dev A - 2026-11-29" đang ở Kho chung phòng "IT" với IsPendingHandover = true
  And "dev_b@acme.com" có ResourceGrant Viewer trên thư mục này
  And "dev_c@acme.com" là nhân viên phòng "IT" không có ResourceGrant trên thư mục này
  When "dev_b@acme.com" mở Kho chung phòng "IT"
  Then "dev_b@acme.com" thấy thư mục với nhãn "Bàn giao cho bạn · Chỉ xem" và không thấy nút xác nhận tiếp nhận
  And "dev_b@acme.com" mở được thư mục con và tải tệp về
  When "dev_c@acme.com" mở Kho chung phòng "IT"
  Then "dev_c@acme.com" không thấy thư mục "[Bàn giao] Dev A - 2026-11-29"
  And "dev_c@acme.com" không đọc được tệp nào bên trong thư mục này
  When "lead_it@acme.com" mở Kho chung phòng "IT"
  Then "lead_it@acme.com" thấy thư mục với nhãn "Bàn giao cho: Dev B"
```

### Kịch bản 14: Người tiếp nhận được thông báo khi offboard hoàn tất (EARS-27)
```gherkin
Scenario: Đồng nghiệp tiếp nhận nhận thông báo in-app và email
  Given Nhân viên "dev_a@acme.com" thuộc phòng "IT" được offboard với TargetUser là "dev_b@acme.com"
  When quy trình offboard commit thành công
  Then "dev_b@acme.com" nhận thông báo in-app loại HandoverReceived nêu tên "Dev A", thư mục "[Bàn giao] Dev A - {Hôm nay}", vị trí Kho chung phòng ban và quyền Chỉ xem
  And hệ thống gửi email best-effort cùng nội dung cho "dev_b@acme.com"

Scenario: Nhân sự mới được mời chỉ nhận thông báo in-app
  Given Nhân viên "dev_old@acme.com" được offboard kèm NewEmployeeEmail = "dev_new@acme.com"
  When quy trình offboard commit thành công
  Then "dev_new@acme.com" có thông báo in-app loại HandoverReceived hiển thị khi đăng nhập lần đầu
  And hệ thống không gửi email bàn giao riêng cho "dev_new@acme.com" (chỉ có Gmail kích hoạt như EARS-14)

Scenario: Lỗi gửi thông báo không làm hỏng offboard
  Given dịch vụ thông báo hoặc email đang lỗi
  When gửi yêu cầu offboard hợp lệ cho "dev_a@acme.com" với TargetUser là "dev_b@acme.com"
  Then quy trình offboard vẫn trả về HTTP 200 OK và dữ liệu đã bàn giao được giữ nguyên
  And lỗi thông báo được ghi log
```

---

## 7. Out of Scope

- Xóa tệp tin vật lý trên Storage Provider (S3/GDrive/Local) — áp dụng di chuyển vật lý ngoài giao dịch.
- Tự động xóa vĩnh viễn tài khoản khỏi CSDL (Database Hard-Delete) — áp dụng Soft-Delete (`IsActive = false`).
- Bàn giao dữ liệu xuyên phòng ban hoặc xuyên tổ chức (`Department/Tenant Isolation`).
- Tự động thăng chức nhân viên lên Trưởng phòng khi nhận bàn giao (đây là điểm khác biệt cốt lõi với use case `offboard-department-admin`).
- Nhân viên tự ý chuyển giao dữ liệu cho nhau mà không có sự phê duyệt của Trưởng phòng hoặc TenantAdmin.

---

## 8. Adversarial Quality Pass (Phân tích Rủi ro & Tấn công)

### 1. Pre-mortem (Giả định Thất bại & Biện pháp Phòng ngừa)
- **Rủi ro 1: Rò rỉ dữ liệu chéo phòng ban (Cross-Department Data Leak):**
  - *Kịch bản:* Người thao tác cố tình chọn `TargetUserId` là nhân viên của phòng ban khác để chuyển tài liệu dự án mật sang phòng khác.
  - *Biện pháp:* Ràng buộc kiểm tra nghiêm ngặt `targetUser.DepartmentId == employee.DepartmentId` tại cả tầng Validator và Command Handler; từ chối ngay lập tức nếu không trùng khớp.
- **Rủi ro 2: Lầm tưởng thăng chức (Unintended Role Escalation):**
  - *Kịch bản:* Developer tái sử dụng logic bàn giao Trưởng phòng khiến nhân viên nhận bàn giao vô tình được gán vai trò `DepartmentAdmin`.
  - *Biện pháp:* Độc lập hóa hoàn toàn logic vai trò trong feature này: giữ nguyên `UserRoles` của người nhận, tuyệt đối không chỉnh sửa Role của `TargetUser`.
- **Rủi ro 3: Xáo trộn kho riêng và cạn kiệt Quota cá nhân người nhận:**
  - *Kịch bản:* Dữ liệu người cũ bị ném lẫn vào thư mục gốc của đồng nghiệp, đồng thời tính dung lượng vào Quota cá nhân của họ làm tràn đĩa.
  - *Biện pháp:* Dữ liệu được gom về **Kho chung của phòng ban (`DriveKind.DepartmentShared`, `DriveOwnerId = DepartmentId`)** trong thư mục cô lập `[Bàn giao] {Tên nhân sự} - {yyyy-MM-dd}`. Quota cá nhân người nghỉ việc: phần chưa dùng trả về quỹ phòng ban, phần đã dùng chuyển sang hạn mức Kho chung. Kho riêng cá nhân của người nhận hoàn toàn sạch sẽ và không bị thâm hụt dung lượng.
- **Rủi ro 4: Bế tắc khi chưa tuyển được nhân sự thay thế ngay lập tức:**
  - *Kịch bản:* Nhân viên nghỉ việc đột ngột, phòng ban chưa có người thay thế cụ thể.
  - *Biện pháp:* Hỗ trợ Kịch bản 2 (Bàn giao Trưởng phòng Custody) gom về Kho chung phòng ban. Sau này khi tuyển được nhân sự mới, Trưởng phòng dễ dàng tái bàn giao lại thư mục tài liệu này từ Kho chung cho nhân sự mới đó.
- **Rủi ro 5: Lạm dụng Kho chung phòng ban để tải rác hoặc tệp cá nhân nặng (Abuse of Shared Drive Quota):**
  - *Kịch bản:* Nhân viên tiếp nhận biết rằng tải vào Thư mục Bàn giao ở Kho chung không bị trừ Quota cá nhân, nên cố tình tải video, file cài đặt nặng hoặc dữ liệu riêng vào thư mục này làm cạn kiệt dung lượng Quỹ phòng ban.
  - *Biện pháp:* Áp dụng **Chính sách Bản chụp Chỉ đọc (Read-Only Snapshot Policy - Phương án A)**: Thư mục Bàn giao bị đóng băng ghi đối với nhân viên thường (chặn `Upload`, `CreateFolder`, `Edit`, `Delete`). Người tiếp quản chỉ được phép đọc và tải về; nếu muốn chỉnh sửa phát triển tiếp thì bắt buộc phải Sao chép (Copy) sang Kho cá nhân của mình, lúc đó Quota cá nhân của họ sẽ bị trừ theo đúng dung lượng phát sinh.

---

## 9. Feature Lock

- **Locked scope:** Nghiệp vụ vô hiệu hóa tài khoản Nhân viên (`Employee`), thu hồi token tức thì qua `AuthorizationVersion`, dọn dẹp in-flight uploads qua `IDataHandoverEngine.RevokeUserAccessAsync`, bàn giao Files & Folders về Kho chung phòng ban (`DriveKind.DepartmentShared`, `DriveOwnerId = DepartmentId`) trong Thư mục Bàn giao cô lập `[Bàn giao] {Tên nhân sự} - {yyyy-MM-dd}` qua `IDataHandoverEngine.TransferUserAssetsAsync` dưới dạng **Bản chụp Chỉ đọc (Read-Only Snapshot)** với **Management Bypass cho DepartmentAdmin cùng phòng và TenantAdmin quản lý tạm** (EARS-25), **cô lập lâu dài không có bước mở khóa tại Kho chung** (EARS-26), **thông báo và nhãn nhận biết cho người tiếp nhận** (EARS-27/28), hỗ trợ 3 kịch bản quản lý (Đồng nghiệp cùng phòng, Trưởng phòng Custody, Mời nhân sự mới qua Gmail) và khả năng tái bàn giao sau này; thu hồi Quota cá nhân (phần chưa dùng về Quỹ phòng ban, phần đã dùng sang hạn mức Kho chung) bảo toàn tổng hạn mức.
- **Deferred work:** Tự động nén toàn bộ tài liệu của nhân viên nghỉ việc thành tệp `.zip` gửi về email cá nhân; khôi phục tự động khi nhân viên tái tuyển dụng (Re-hiring); **chức năng Sao chép tệp từ Kho chung sang Kho cá nhân (Copy-to-Personal)** cho người tiếp nhận muốn chỉnh sửa tiếp — hiện người tiếp nhận chỉ tải về được, chưa có nút Copy trong hệ thống; **thu hồi `ResourceGrant` Viewer trên Thư mục Bàn giao khi người tiếp nhận chuyển phòng ban hoặc bị offboard** — hiện grant không tự động bị gỡ; giao diện tab "Được chia sẻ với tôi" hiển thị lối tắt tới Thư mục Bàn giao.
- **Change path:** `/sdd-update --feature=offboard-employee --artifact=spec --bump=major --reason="v2.0.0: Bỏ bước mở khóa Thư mục Bàn giao tại Kho chung (EARS-26), thêm thông báo và nhãn nhận biết cho người tiếp nhận (EARS-27/28), BDD 11-14"`
- **Lock boundary:** Phân hệ `UserLifecycle` / Usecase `offboard-employee`.

---

## Change Impact Record v2.0.0
- **Changed intent, requirement, architecture, or task assumption:** Human owner xác định mục tiêu nghiệp vụ: tài liệu bàn giao **luôn nằm trong Kho chung**, người tiếp nhận chỉ xem, **nhân viên khác trong phòng không được xem**. EARS-26 v1.3.0 (xác nhận để mở khóa, hiển thị cho cả phòng) mâu thuẫn với mục tiêu này nên được thay bằng quy tắc từ chối xác nhận tại Kho chung. Bổ sung EARS-27 (thông báo) và EARS-28 (nhãn) để người tiếp nhận biết tài liệu được bàn giao cho mình. Sửa EARS-14 (nội dung Gmail kích hoạt không đổi), ma trận quyền (đồng nghiệp khác không thấy), EARS-25 (làm rõ di chuyển ra ngoài là công khai chủ động), NFR-TX-01, BDD 11, thêm BDD 12–14.
- **Làm rõ quota (không đổi hành vi, đồng bộ SPEC với code và amendment 2026-11-26):** Mục 1.6, EARS-10, Response DTO, Kịch bản 1 và 4, Rationale, Pre-mortem Rủi ro 3 và Locked Scope trước đây ghi "thu hồi 100% quota cá nhân về quỹ phòng ban". Hành vi thực tế (`QuotaAllocationService.ReclaimEmployeeAsync`, đã được Human chấp nhận ngày 2026-11-26 theo [QUOTA-RECLAMATION.md](QUOTA-RECLAMATION.md)): phần chưa dùng trả về quỹ phòng ban, phần đã dùng chuyển sang hạn mức Kho chung; tài khoản vượt quota không có phần trả về. Response DTO bổ sung `ReturnedQuotaBytes`, `RetainedQuotaBytes`, `ReleasedUploadReservationBytes` đúng như code hiện có. Bổ sung ghi chú dữ liệu bàn giao chiếm hạn mức Kho chung lâu dài.
- **Clarification-First đã được Human owner xác nhận (2026-11-29):**
  1. Trưởng phòng di chuyển nội dung ra ngoài Thư mục Bàn giao: chấp nhận là hành động công khai chủ động; giữ nguyên EARS-25.
  2. Kịch bản mời nhân sự mới: chỉ thông báo in-app, không gửi email riêng, không sửa Gmail kích hoạt.
  3. SemVer: `major` (hành vi API `confirm-handover` trên Kho chung đổi từ thành công sang từ chối).
  4. Thông báo: best-effort sau commit, lỗi không làm hỏng offboard.
- **Evidence phát hiện drift:** `ConfirmHandoverReceiptCommandHandler` hiện chuyển thư mục con ra gốc Kho chung và xóa Thư mục Bàn giao (khác cả EARS-26 v1.3.0), khiến nhân viên khác thấy tài liệu, grant Viewer bị bỏ lại, và có nguy cơ vi phạm FK `FileEntry → Folder` (`DeleteBehavior.Restrict`) khi thư mục chứa tệp rời.
- **Code impact (chưa thực thi, chờ approval):**
  - `ConfirmHandoverReceiptCommandHandler`: nhánh `DriveKind.DepartmentShared` trả lỗi EARS-26 trước mọi thay đổi dữ liệu; nhánh `Personal` giữ nguyên.
  - `OffboardEmployeeCommandHandler`: sau commit, gọi thông báo best-effort cho người tiếp nhận (EARS-27).
  - `NotificationType`: thêm giá trị `HandoverReceived` (cột lưu dạng chuỗi tối đa 32 ký tự → không cần migration).
  - `FolderDto` / `DriveChildrenReader`: thêm thông tin nhận biết tính toán (người xem là người tiếp nhận; tên người tiếp nhận cho quản lý) — không đổi schema.
  - FE: `SharedStoreView` không truyền `onConfirmHandover`; `DriveView` hiển thị nhãn EARS-28 thay cho "Chờ xác nhận" ở Kho chung.
- **Feature Lock boundary affected:** Locked Scope thay EARS-26 (mở khóa) bằng cô lập lâu dài; thêm EARS-27/28. Deferred Work thêm: thu hồi grant khi người tiếp nhận chuyển phòng/offboard; lối tắt ở tab "Được chia sẻ với tôi".
- **Material state-change classification:** `major` — thay đổi hành vi public API (`POST /folders/{id}/confirm-handover` trên thư mục `DepartmentShared` trả `400` thay vì `200`). Không thay đổi DB schema.
- **Migration plan:** Không có migration DB. Thư mục bàn giao Kho chung đang `IsPendingHandover = true` giữ nguyên trạng thái và tự động tuân theo quy tắc mới. Thư mục đã bị "xác nhận" theo logic cũ (đã làm phẳng và xóa) không được khôi phục tự động; nếu cần, quản lý gom lại thủ công.
- **Rollback plan:** Revert commit code (handler, FE, enum value). Do không đổi schema, rollback không cần thao tác DB; giá trị `HandoverReceived` đã ghi trong bảng `Notifications` vẫn đọc được dạng chuỗi nhưng enum cũ không parse được → khi rollback cần giữ lại enum value hoặc xóa các bản ghi thông báo loại này.
- **Risk:** Thấp–Trung bình. Rủi ro chính: FE cũ (cache) vẫn hiển thị nút xác nhận ở Kho chung → bấm sẽ nhận lỗi 400 rõ ràng, không mất dữ liệu.
- **Downstream artifacts invalidated:** `PLAN.md` (1.2.0 `APPROVED`) và `TASKS.md` (1.2.0 `COMPLETED`) của `offboard-employee`; test `ConfirmHandoverReceiptTests`, `OffboardEmployee*Tests`, `DriveQueryHandlerTests`; FE `SharedStoreView`, `DriveView`.
- **Required trace, test, and sync actions:** Unit test: confirm trên Kho chung bị từ chối và không đổi dữ liệu; confirm Personal vẫn pass; offboard tạo thông báo `HandoverReceived` đúng người nhận ở 3 kịch bản; kịch bản 3 không gửi email riêng; lỗi notifier không làm hỏng offboard; `DriveChildrenReader` trả nhãn đúng cho Viewer/quản lý, nhân viên khác không thấy thư mục. Chạy exact test command trong `.sdd/architecture-profile.md`. Sau đó `/sdd-trace` và `/sdd-sync`.
- **Review follow-up:** Human owner review SPEC v2.0.0 → cập nhật `PLAN.md`, `TASKS.md` (`/sdd-update --artifact=plan`, `--artifact=tasks`) → review → mới thực thi code.

### Change Impact Record v1.3.0 (lịch sử)
- **Changed intent, requirement, architecture, or task assumption:** Làm rõ và chuẩn hóa quyền quản trị của Trưởng phòng (`DepartmentAdmin`) trên Thư mục Bàn giao ở **cả 3 kịch bản** offboard nhân viên, không chỉ riêng kịch bản Custody. Bổ sung TenantAdmin quản lý tạm (`IsInterimManaged`) vào ma trận quyền hạn. Quy định `HandoverLockGuard` bypass theo vai trò (EARS-25) thay vì khóa ghi tuyệt đối. Mở rộng `ConfirmHandoverReceipt` cho `DriveKind.DepartmentShared` (EARS-26). Ghi nhận chức năng Copy-to-Personal là Deferred Work (chưa có trong code).
- **Code impact (chưa thực thi, chờ approval):**
  - `HandoverLockGuard`: thêm kiểm tra DepartmentAdmin cùng phòng và TenantAdmin interim trước khi throw. Không đổi schema, không thêm migration.
  - `ConfirmHandoverReceipt`: mở rộng để chấp nhận `DriveKind.DepartmentShared` khi caller là DepartmentAdmin hoặc TenantAdmin interim.
- **Feature Lock boundary affected:** Bổ sung Management Bypass (EARS-25/26) vào Locked Scope.
- **Material state-change classification:** `minor` (Thêm bypass theo vai trò cho guard hiện hữu, mở rộng endpoint hiện hữu, không thay đổi schema).
- **Downstream artifacts invalidated:** `PLAN.md` và `TASKS.md` của `offboard-employee` cần cập nhật đồng bộ.
- **Required trace, test, and sync actions:** Unit test cho HandoverLockGuard: DepartmentAdmin cùng phòng được ghi; DepartmentAdmin phòng khác bị chặn; Viewer bị chặn; Employee thường bị chặn; TenantAdmin interim được ghi; TenantAdmin không interim bị chặn. Integration test cho ConfirmHandoverReceipt trên DepartmentShared.
- **Review follow-up:** Yêu cầu Human Reviewer phê duyệt bản đặc tả SPEC.md v1.3.0 trước khi thực thi code.

### Change Impact Record v1.2.0 (lịch sử)
- **Changed intent, requirement, architecture, or task assumption:** Áp dụng **Phương án A (Read-Only Snapshot Policy)** cho Thư mục Bàn giao trong Kho chung phòng ban: Người tiếp nhận chỉ có quyền Xem & Tải về (Viewer/Read-only); Chặn triệt để (403 Forbidden) hành vi tải tệp mới lên, tạo folder hoặc sửa xóa trực tiếp trong Thư mục Bàn giao để chống nguy cơ lạm dụng dung lượng Quỹ phòng ban; Quy định rõ cơ chế sao chép (Copy) sang kho cá nhân của người tiếp nhận khi cần làm tiếp (tính Quota cá nhân người tiếp nhận); Trưởng phòng và TenantAdmin giữ quyền quản trị cao nhất; Bổ sung EARS-24 và các BDD Scenarios tương ứng.
- **Feature Lock boundary affected:** Cập nhật Locked Scope với chính sách Read-Only Snapshot và cơ chế Copy sang kho cá nhân.
- **Material state-change classification:** `minor` (Thêm chính sách quyền Read-only và bổ sung rule EARS-24, hoàn toàn tương thích với kiến trúc và entities hiện hữu).
- **Downstream artifacts invalidated:** `PLAN.md` và `TASKS.md` của `offboard-employee` cần cập nhật đồng bộ trước khi thực thi mã nguồn.
- **Required trace, test, and sync actions:** Cần cập nhật `PLAN.md` và `TASKS.md`, bổ sung unit test kiểm chứng quyền Read-Only và rule chặn ghi trên Thư mục Bàn giao.
- **Review follow-up:** Yêu cầu Human Reviewer phê duyệt bản đặc tả SPEC.md v1.2.0 trước khi lập Plan và phân rã Tasks.

---

## 10. AI Recommendation và Human Final Review

### AI Recommendation (v2.0.0)
- **Methodology Profile:** `DETAILED`
- **Status:** `APPROVED` (bởi Human reviewer Huy, 2026-11-29)
- **Đề xuất:** Phê duyệt `SPEC.md` v2.0.0 cho `offboard-employee`:
  1. **EARS-26 (thay thế):** Không có bước xác nhận/mở khóa Thư mục Bàn giao tại Kho chung; `ConfirmHandoverReceipt` trên `DepartmentShared` trả `400` và không thay đổi dữ liệu. Nhánh `Personal` (feature `offboard-department-admin`) giữ nguyên.
  2. **EARS-27 (mới):** Thông báo in-app `HandoverReceived` cho người tiếp nhận sau commit; email best-effort cho kịch bản 1–2; kịch bản 3 chỉ in-app.
  3. **EARS-28 (mới):** Nhãn "Bàn giao cho bạn · Chỉ xem" cho người tiếp nhận; "Bàn giao cho: {Tên}" / "Trưởng phòng lưu giữ" cho quản lý; bỏ nhãn "Chờ xác nhận" và nút xác nhận ở Kho chung.
  4. **Làm rõ:** Ma trận quyền (đồng nghiệp khác không thấy), EARS-14 (Gmail kích hoạt không đổi), EARS-25 (di chuyển ra ngoài là công khai chủ động), NFR-TX-01.
  5. **Đồng bộ quota với code (không đổi hành vi):** EARS-10, mục 1.6, Response DTO, Kịch bản 1 và 4 mô tả đúng cơ chế "phần chưa dùng về quỹ phòng ban, phần đã dùng sang hạn mức Kho chung" thay cho "thu hồi 100%".
- **Evidence:** Đối chiếu `ConfirmHandoverReceiptCommandHandler`, `OffboardEmployeeCommandHandler`, `DriveChildrenReader`, `FileAclQuery`, `DriveAccessService`, `NotificationConfiguration` (enum lưu dạng chuỗi), FE `SharedStoreView`/`DriveView`.
- **Risk:** Thấp–Trung bình; breaking change API có rollback đơn giản, không đổi schema.
- **Alternatives đã cân nhắc:** (A) Giữ EARS-26 v1.3.0 — xác nhận chỉ bỏ cờ, cả phòng xem: bị Human owner loại vì đồng nghiệp khác sẽ thấy tài liệu. (B) Thêm cờ cô lập mới: không cần vì `IsPendingHandover` đã đảm nhiệm.
- **Human decision required:** `APPROVED`, `REVISE` hoặc `REJECTED` cho SPEC v2.0.0.

### AI Recommendation (v1.3.0 — lịch sử)
- **Methodology Profile:** `DETAILED`
- **Status:** `APPROVED`
- **Đề xuất:** Phê duyệt bản đặc tả `SPEC.md` cho tính năng `offboard-employee` (Version 1.3.0). Thay đổi so với v1.2.0:
  1. **Quyền ghi của Trưởng phòng ở cả 3 kịch bản (EARS-25a):** Trưởng phòng (`DepartmentAdmin`) của phòng sở hữu Kho chung được phép sắp xếp, chia sẻ lại, di chuyển, đổi tên, dọn dẹp hoặc xóa tệp trong Thư mục Bàn giao — không chỉ ở kịch bản Custody mà cả khi bàn giao cho đồng nghiệp hoặc mời người mới. Lý do: đồng nghiệp được giao có thể nghỉ việc tiếp hoặc người mới không kích hoạt, Trưởng phòng phải can thiệp được.
  2. **TenantAdmin quản lý tạm (EARS-25b):** Khi phòng ban đang vacant Lead (`IsInterimManaged = true`), TenantAdmin được ủy quyền quản lý tạm kế thừa toàn quyền trên Thư mục Bàn giao để tránh kẹt vĩnh viễn.
  3. **Mở rộng ConfirmHandoverReceipt (EARS-26):** Hiện `ConfirmHandoverReceipt` chỉ hỗ trợ `DriveKind.Personal`. Cần mở rộng hoặc bổ sung endpoint cho `DepartmentShared` để Trưởng phòng/TenantAdmin tạm quyền có thể mở khóa thư mục khi hoàn tất tiếp nhận.
  4. **Giữ nguyên cờ `IsPendingHandover`:** Cờ không bị bỏ khi cho phép ghi. Nó đồng thời ẩn thư mục khỏi nhân viên thường (bảo mật). Chỉ bị xóa khi xác nhận hoàn tất tiếp nhận (EARS-26).
  5. **Copy-to-Personal:** Ghi nhận là Deferred Work — hiện người tiếp nhận chỉ tải về được, chưa có nút Copy trong hệ thống.
  6. **Code impact dự kiến:** Chỉ sửa `HandoverLockGuard` (thêm role check) và `ConfirmHandoverReceipt` (mở rộng DriveKind). Không đổi DB schema, không thêm migration.
- **Evidence:** Đối chiếu code `HandoverLockGuard`, `ConfirmHandoverReceipt`, `OffboardEmployeeCommandHandler`, `FileAclQuery`, `DriveChildrenReader` xác nhận vấn đề và phương án sửa khả thi.
- **Risk:** Thấp. Bypass chỉ áp dụng cho DepartmentAdmin cùng phòng và TenantAdmin interim; scope hẹp, không ảnh hưởng các guard khác.
- **Nội dung v1.2.0 giữ nguyên:** Read-Only Snapshot Policy, 3 kịch bản, Quota reclamation, Zero-Day Revocation, tất cả EARS-01 đến EARS-24.

### Human Final Review
- **Status:** `APPROVED & LOCKED`
- **Reviewer:** Huy (Project Owner, Human)
- **Decision:** APPROVED
- **Version under review:** `2.0.0`
- **Reviewed At:** 2026-11-29
- **Notes / Adjustments:** Duyệt SPEC v2.0.0: bỏ bước mở khóa Thư mục Bàn giao tại Kho chung (EARS-26), thêm thông báo người tiếp nhận (EARS-27) và nhãn nhận biết (EARS-28), làm rõ cơ chế thu hồi quota (EARS-10). Không sửa code ở bước này.
- **Follow-up:** `/sdd-update --feature=offboard-employee --artifact=plan --reason="Đồng bộ PLAN với SPEC v2.0.0 (EARS-10/26/27/28)"`

### Human Final Review (v1.3.0 — lịch sử, đã mất hiệu lực do v2.0.0)
- **Status:** `APPROVED & LOCKED` → superseded
- **Reviewer:** Project Owner (Human)
- **Decision:** APPROVED
- **Version under review:** `1.3.0`
- **Reviewed At:** 2026-11-29
- **Notes / Adjustments:** Duyệt toàn bộ EARS-25 (HandoverLockGuard bypass), EARS-26 (ConfirmHandoverReceipt mở rộng DepartmentShared), BDD 9–11. Tiến hành implementation.
