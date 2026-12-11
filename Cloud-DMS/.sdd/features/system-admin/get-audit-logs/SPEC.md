# SPEC: Get Audit Logs (Truy vấn Nhật ký Kiểm toán Toàn Hệ thống)

- **Feature Slug:** `get-audit-logs`
- **Module:** `SystemAdmin`
- **Version:** `1.0.1`
- **Status:** `DRAFT`
- **Spec Depth:** `DETAILED`
- **Methodology Profile:**
  - Depth: `DETAILED`
  - Rationale: Truy vết hành động người dùng xuyên suốt toàn bộ các Tenant, phục vụ giám sát an ninh và tuân thủ.
  - Risk Posture: `MEDIUM` (Truy vấn dữ liệu lớn và nhạy cảm về bảo mật).
  - Review Route: `Standard Feature Review`

---

## 1. Context & Goal
Cung cấp cho `SystemAdmin` khả năng kiểm tra các sự kiện cấp nền tảng đủ điều kiện, xuyên Tenant. Nhật ký SystemAdmin không phải toàn bộ hoạt động nội bộ của doanh nghiệp/phòng ban hay thao tác tài liệu cá nhân. Hỗ trợ lọc theo Tenant, Hành động (`Action`), Từ khóa tìm kiếm tự do (`SearchTerm`) và tự động suy luận trạng thái kết quả (`SUCCESS`, `FAILED`, `WARNING`).

---

## 2. Actors & Roles
- **Actor:** `SystemAdmin`, endpoint yêu cầu policy `system.manage`.
- **Unauthorized:** Mọi vai trò khác bị từ chối (`403 Forbidden`).

---

## 3. Functional Requirements (EARS)
- **EARS-01 (Event-driven):** `WHEN` SystemAdmin gửi truy vấn `GetSystemAuditLogsQuery` kèm các tham số lọc, `THEN` hệ thống `SHALL` áp dụng bộ lọc trên bảng `AuditLogs`, sắp xếp giảm dần theo thời gian tạo (`CreatedAt`), phân trang và trả về `Result<PaginatedList<AuditLogDto>>`.
- **EARS-02 (State-driven):** `WHILE` xử lý kết quả, hệ thống `SHALL` tự động phân loại trạng thái:
  - Nếu Action hoặc Details chứa từ khóa lỗi ("Failed", "thất bại", "fail") → `status = "FAILED"`.
  - Nếu Action hoặc Details chứa cảnh báo ("Warning", "cảnh báo", "warn") → `status = "WARNING"`.
  - Còn lại → `status = "SUCCESS"`.
- **EARS-03 (State-driven):** `WHILE` truy vấn bảng dữ liệu lớn, hệ thống `SHALL` sử dụng `AsNoTracking()` và `AsSplitQuery()` để tối ưu hóa tài nguyên kết nối CSDL.

---

## 4. Non-Functional Requirements (NFR)
- **NFR-PERF-01:** Thời gian truy vấn phân trang phải hoàn thành trong **< 300ms** đối với bảng log có trên 100,000 dòng.
- **NFR-SEC-01:** Che giấu các dữ liệu nhạy cảm hoặc token bí mật nếu có trong trường `Details`.

---

## 5. Data Model & Error Contract
- **Query:** `GetSystemAuditLogsQuery(PageNumber = 1, PageSize = 20, SearchTerm, Action, TenantId)`
- **Response:** `Result<PaginatedList<AuditLogDto>>`

---

## 6. Acceptance Criteria (BDD)
```gherkin
Scenario: Tra cứu nhật ký kiểm toán với từ khóa
  Given hệ thống có các bản ghi log đăng nhập và thay đổi quyền
  When SystemAdmin tìm kiếm với SearchTerm "Failed"
  Then hệ thống trả về danh sách các bản ghi có Status là "FAILED"
  And danh sách được sắp xếp từ mới nhất đến cũ nhất
```

---

## 7. Out of Scope
- Tự động xóa hoặc archive log định kỳ sang cold storage (xử lý ở background worker).

---

## 8. Feature Lock
- **Locked Scope:** Truy vấn phân trang, tìm kiếm và phân loại trạng thái Audit Logs toàn hệ thống.
- **Change Path:** `/sdd-update --feature=get-audit-logs --artifact=spec --bump=patch`
- **Lock Boundary:** Feature `get-audit-logs` only.

---

## 9. AI Recommendation và Human Final Review
```text
AI RECOMMENDATION: PENDING HUMAN REVIEW
HUMAN DECISION REQUIRED: Phê duyệt bản đặc tả SPEC.md cho feature get-audit-logs.
NEXT STEP: Authorized Human reviewer records APPROVED, REVISE, or REJECTED.
```

## Activity-list presentation — 2026-12-09

The activity table no longer displays an IP column. Header/data cells were removed and loading/empty/error colspan values adjusted. Backend IP capture, DTOs, stored audit records, filtering, authorization and existing export/detail contracts remain unchanged. Employee activity cards likewise omit their inline IP text. This is presentation-only; it does not implement IP deletion or redaction from every API/detail view. See [UI implementation record](../../user/update-user-profile/UI-SIMPLIFICATION.md).

## Status-filter UI removal — 2026-12-10

User requested removing the SystemAdmin audit Trạng thái filter UI. Removed its buttons, local state and status predicate; text search and pagination remain, and the table/detail status badges and backend response/status derivation are unchanged. No audit rows or backend logic changed. Verification: frontend type checking, 6 AuditTables tests and production build to a temporary output directory passed. Existing workspace changes were retained; no commit/deployment was performed.

## Cached tenant scope and action classification correction — 2026-12-10

User explicitly approved fixing cached tenant filtering and the audit action filter while retaining every role’s audit visibility boundary. AppDbContext now installs one stable query-filter model for all first-request roles. Tenant ID and bypass state are evaluated through DbContext properties for each query, rather than captured as the first request’s constants. SystemAdmin retains system-wide tenant scope; tenant-bound actors retain their current tenant restriction. Nullable TenantId rows remain eligible at the infrastructure layer as before; audit handlers apply their own explicit tenant/department rules. Existing no-tenant background/bootstrap behavior is preserved and is not a new authorization grant. Existing FileEntry/Folder IsStoragePending filters are composed with tenant filtering, not disabled.

SystemAdmin audit visibility retains actor-role restrictions, null DepartmentId requirements and department/employee/member/user-quota exclusions. File resources (FileEntry, FileAccess, FileContentVersion, FileUploadSession, Folder, ArchiveMember) are excluded even if their action is a generic Rename/Copy. The known account event UpdateOwnProfile is allowed only with EntityName User, preventing its accidental exclusion by the legacy %File% action match. All other legacy upload/download/file/virus/share/handover exclusions remain. A profile-named event on a file resource never bypasses these rules.

TenantAdmin retains same-tenant event/actor scope and excludes SystemAdmin/foreign-tenant actors. DepartmentAdmin retains same-tenant/same-department event/actor scope and excludes SystemAdmin/TenantAdmin/foreign-department actors. Employee audit-query access remains denied where it was denied before. No IgnoreQueryFilters blanket bypass, endpoint/DTO/schema change, new audit writer or new role permission is introduced. See [implementation and verification](TENANT-SCOPE-CORRECTION.md).
