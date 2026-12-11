# Feature Specification: Recycle Bin Management (SPEC.md)

- **Feature Slug:** `file-trash-list`
- **Module:** `Core Document Management / Storage Subsystem`
- **Version:** `1.1.0`
- **Status:** `PENDING HUMAN REVIEW`
- **Spec Depth Baseline:** `DETAILED`
- **Risk Posture:** `MEDIUM`
- **Review Route:** `Architecture & Security Review Mandatory`
- **Decision Owner:** Tech Lead & Security Lead (@arch-board)

---

## 1. Context & Goal

### 1.1 Bối cảnh
Người dùng cần một giao diện Thùng rác (Recycle Bin) để theo dõi các tệp tin đã xóa mềm, biết được ai đã xóa và dung lượng đang chiếm dụng. Endpoint `GET /api/files/trash` tiếp nhận yêu cầu và trả về danh sách tệp tin trong thùng rác có phân quyền chặt chẽ theo Role.

### 1.2 Mục tiêu
- Phân quyền hiển thị nghiêm ngặt: **mỗi người (Employee và DepartmentAdmin) chỉ có một thùng rác cá nhân và tự quản lý nó**; Quản trị viên tổ chức thấy toàn bộ.
- **Thùng rác phòng ban = thùng rác của Kho chung** (ổ `DepartmentShared`), không chứa tệp cá nhân của nhân viên. Xem mục 3.4.
- Hỗ trợ phân trang an toàn (1 đến 100 bản ghi/trang), tìm kiếm theo tên tệp tin và tính toán tổng dung lượng rác (`totalSizeBytes`).
- Truy vấn hiệu năng cao với `AsNoTracking()`.

---

## 2. Actors & Permissions

| Actor / Role | Policy / Permission | Phạm vi hiển thị trong Thùng rác |
| :--- | :--- | :--- |
| **Employee (User)** | `file.read` | Chỉ thấy thùng rác cá nhân: file có `DriveKind == Personal && DriveOwnerId == callerId`. |
| **DepartmentAdmin** | `file.read` | Qua endpoint này: chỉ thấy thùng rác cá nhân của chính mình (như Employee). **Không** xem được thùng rác cá nhân của nhân viên. Thùng rác phòng ban (Kho chung) đi qua `GET /api/drive/trash?drive=shared` — mục 3.4. |
| **TenantAdmin** | `file.read`, `file.*` | Xem toàn bộ file trong thùng rác của toàn tổ chức, có thể lọc theo `DepartmentId`. |
| **SystemAdmin** | Toàn quyền | Xem thùng rác theo bất kỳ `TenantId` nào được truyền trong query. |
| **Unauthenticated** | Không có quyền | Bị từ chối với HTTP `401 Unauthorized`. |

---

## 3. Functional Requirements (EARS Specifications)

### 3.1 Tiếp nhận & Xác thực Request
- **REQ-TL-01 (Event-driven):** `WHEN` client gửi yêu cầu `GET /api/files/trash` kèm các query parameter (`tenantId`, `departmentId`, `pageNumber`, `pageSize`, `searchTerm`), hệ thống `SHALL` kiểm tra chính sách `[Authorize(Policy = "file.read")]`.
- **REQ-TL-02 (Unwanted):** `IF` request thiếu token xác thực hợp lệ, `THEN` hệ thống `SHALL` trả về HTTP `401 Unauthorized`.

### 3.2 Xác định Tổ chức & Phân Quyền Vai Trò
- **REQ-TL-03 (State-driven):** `WHILE` caller là `SystemAdmin`, hệ thống `SHALL` yêu cầu tham số `request.TenantId`. Nếu thiếu, trả về lỗi: `"Vui lòng chỉ định Tổ chức (Tenant) để xem thùng rác."`
- **REQ-TL-04 (State-driven):** `WHILE` caller không phải `SystemAdmin`, hệ thống `SHALL` tự động lấy `tenantId` từ token của caller. Nếu không xác định được Tenant, trả về lỗi: `"Không xác định được tổ chức/tenant."`
- **REQ-TL-05 (State-driven):** `WHILE` caller không có quyền đọc metadata ở cấp tổ chức (Employee, DepartmentAdmin), hệ thống `SHALL` bổ sung bộ lọc thùng rác cá nhân: `f.DriveKind == Personal && f.DriveOwnerId == callerId`.
- **REQ-TL-06 (State-driven, v1.1.0):** `WHILE` caller có vai trò là `DepartmentAdmin`, hệ thống `SHALL` áp dụng đúng bộ lọc của REQ-TL-05 và `SHALL NOT` lọc theo `f.DepartmentId == callerDepartmentId` (bộ lọc đó kéo cả thùng rác cá nhân của nhân viên vào, vì tệp cá nhân vẫn mang `DepartmentId` của phòng).
- **REQ-TL-07 (Event-driven):** `WHEN` request có truyền `departmentId` hợp lệ, hệ thống `SHALL` lọc chính xác theo phòng ban đó.

### 3.3 Tìm Kiếm, Đếm & Phân Trang
- **REQ-TL-08 (Ubiquitous):** Hệ thống `SHALL` áp dụng bộ lọc cơ sở: `f.TenantId == tenantId && f.IsDeleted == true`.
- **REQ-TL-09 (Event-driven):** `WHEN` request có chứa `searchTerm`, hệ thống `SHALL` tìm kiếm theo mẫu `LIKE %searchTerm%` trên cột `f.Name`.
- **REQ-TL-10 (Ubiquitous):** Hệ thống `SHALL` thực hiện đếm tổng số lượng bản ghi thỏa mãn (`totalCount`) và tính tổng dung lượng chiếm dụng (`totalSizeBytes`) bằng `SumAsync(f => f.SizeBytes)`.
- **REQ-TL-11 (Ubiquitous):** Hệ thống `SHALL` chuẩn hóa kích thước trang: `pageNumber = pageNumber <= 0 ? 1 : pageNumber`, `pageSize = Math.Clamp(pageSize <= 0 ? 20 : pageSize, 1, 100)`.
- **REQ-TL-12 (Ubiquitous):** Hệ thống `SHALL` sắp xếp giảm dần theo thời gian xóa: `f.DeletedAt ?? f.CreatedAt DESC`.
- **REQ-TL-13 (Event-driven):** `WHEN` lấy dữ liệu thành công, hệ thống `SHALL` ánh xạ sang `TrashFileItemDto` (gồm thông tin người xóa `DeletedByUser`, phòng ban, tên provider) và trả về HTTP `200 OK` với DTO `TrashFileListDto`.

### 3.4 Thùng rác phòng ban (Kho chung) và thùng rác cá nhân (v1.1.0)
- **REQ-TL-14 (Ubiquitous):** "Thùng rác phòng ban" `SHALL` là thùng rác của ổ `DepartmentShared` (Kho chung) của phòng, truy cập qua `GET`/`DELETE /api/drive/trash?drive=shared&departmentId={id}`, lọc theo `DriveKind == DepartmentShared && DriveOwnerId == departmentId`.
- **REQ-TL-15 (State-driven):** `WHILE` caller không phải `DepartmentAdmin` của chính `departmentId` đó, hệ thống `SHALL` từ chối truy cập thùng rác phòng ban (`DriveAccessService.ResolveAsync`).
- **REQ-TL-16 (Ubiquitous):** Mỗi Employee và DepartmentAdmin `SHALL` có một thùng rác cá nhân (`GET /api/drive/trash?drive=personal`, chủ ổ = caller) và tự quản lý nó. Thùng rác cá nhân của nhân viên `SHALL NOT` hiển thị trong thùng rác phòng ban.
- **REQ-TL-17 (Event-driven, FE):** `WHEN` DepartmentAdmin mở nav "Thùng rác phòng ban", giao diện `SHALL` hiện thùng rác Kho chung; thùng rác cá nhân của DepartmentAdmin `SHALL` nằm ở tab "Thùng rác cá nhân" trong "Tài liệu & Upload".
- **REQ-TL-18 (Event-driven):** `WHEN` DepartmentAdmin xóa mềm tệp của nhân viên (ví dụ từ Báo cáo kiểm toán), tệp `SHALL` giữ nguyên `DriveKind`/`DriveOwnerId` và nằm trong thùng rác cá nhân của nhân viên sở hữu.

---

## 4. Non-Functional Requirements (NFR)

- **NFR-SEC-01 (Privacy Protection):** Không ai (kể cả DepartmentAdmin) xem được thùng rác cá nhân của người khác; chỉ quyền đọc metadata cấp tổ chức mới thấy toàn bộ.
- **NFR-PERF-01 (Read Optimization):** Toàn bộ truy vấn sử dụng `AsNoTracking()` để loại bỏ overhead theo dõi thực thể của EF Core.

---

## 5. Data Contracts

```csharp
public record GetTrashFilesQuery : IRequest<Result<TrashFileListDto>>
{
    public Guid? TenantId { get; init; }
    public Guid? DepartmentId { get; init; }
    public int PageNumber { get; init; } = 1;
    public int PageSize { get; init; } = 20;
    public string? SearchTerm { get; init; }
}

public record TrashFileListDto(
    List<TrashFileItemDto> Items,
    int TotalCount,
    int PageNumber,
    int PageSize,
    long TotalSizeBytes
);
```

---

## 6. Definition of Done (DoD)

- [x] Phân quyền hiển thị theo Role chặt chẽ.
- [x] Tính toán chính xác tổng số lượng và tổng dung lượng rác `TotalSizeBytes`.
- [x] Phân trang chuẩn hóa với giới hạn an toàn tối đa 100 bản ghi/trang.

---

## 7. AI Recommendation & Human Review

### AI Agent Recommendation
- **Status:** `PENDING HUMAN REVIEW`
- **Assessment (v1.1.0, 2026-12-10):** Đổi REQ-TL-05/06 và NFR-SEC-01 cho khớp code hiện tại (`GetTrashFilesQuery`: người không có quyền cấp tổ chức chỉ thấy `Personal` của chính mình). Thêm mục 3.4 tách "Thùng rác phòng ban = Kho chung" khỏi thùng rác cá nhân, theo quyết định của Project Owner trong hội thoại 2026-12-10. Backend không đổi; frontend Department Admin Portal đã sửa theo REQ-TL-17/18.
- **Evidence:** `npm --prefix Cloud-DMS-FE run lint` PASS; `npm --prefix Cloud-DMS-FE run build` PASS; `npm --prefix Cloud-DMS-FE run test` 381/383 PASS — 2 FAIL ở `TenantDepartmentDetailView.invitations.test.tsx`, không liên quan (không import file nào bị sửa).
- **Risk:** Low–Medium (đổi điều hướng UI; không đổi API/DB).
- **Residual:** `driveApi.getTrashFiles` (FE, gọi `GET /api/files/trash`) không còn nơi dùng — đề xuất gỡ ở đợt sau.

### Changelog
- **v1.1.0 (2026-12-10):** Thùng rác phòng ban = thùng rác Kho chung; mỗi người tự quản lý thùng rác cá nhân; DepartmentAdmin không xem thùng rác cá nhân của nhân viên.
- **v1.0.0:** Bản đầu.

### Human Final Review
- **Reviewer:** PENDING HUMAN REVIEW
- **Decision:** PENDING HUMAN REVIEW
- **Timestamp:** PENDING HUMAN REVIEW
