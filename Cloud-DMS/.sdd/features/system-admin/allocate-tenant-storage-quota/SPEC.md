# SPEC: Allocate Tenant Storage Quota (Cấp phát Hạn mức Lưu trữ cho Tenant)

- **Feature Slug:** `allocate-tenant-storage-quota`
- **Module:** `SystemAdmin`
- **Version:** `1.1.0`
- **Status:** `DRAFT`
- **Spec Depth:** `DETAILED`
- **Methodology Profile:**
  - Depth: `DETAILED`
  - Rationale: Cấp phát và điều phối dung lượng giữa các Tenant, kiểm soát tài nguyên tránh tình trạng cạn kiệt lưu trữ của Cloud Provider.
  - Risk Posture: `HIGH` (Toàn vẹn hạn mức lưu trữ đa tổ chức).
  - Review Route: `Architecture & Security Review Mandatory`

---

## 1. Context & Goal
Cho phép `SystemAdmin` điều chỉnh tổng `StorageQuotaBytes` của Tenant. Tăng tổng quota cấp thêm phần chênh lệch trên Provider được chọn; giảm tổng quota thu hồi qua các phần phân bổ hiện có. Không thay đổi liên kết hoặc di chuyển dữ liệu lưu trữ. Đảm bảo hai điều kiện biên quan trọng:
1. Không được cấp phát vượt quá dung lượng khả dụng của Provider.
2. Chỉ được thu hồi phần chưa phân bổ xuống phòng ban và chưa dùng. Không được giảm tổng quota Tenant xuống dưới mức bảo vệ các phòng ban/dữ liệu hiện có. Số 0 chỉ hợp lệ khi không còn cam kết hoặc dung lượng đã dùng. Các cơ chế khóa quota hiện có vẫn được giữ nguyên cho những nghiệp vụ khác.

---

## 2. Actors & Roles
- **Actor:** `SystemAdmin`, endpoint bảo vệ bằng policy `system.manage`.
- **Unauthorized:** Mọi vai trò khác bị từ chối (`403 Forbidden`).

---

## 3. Functional Requirements (EARS)
- **EARS-01 (Event-driven):** `WHEN` SystemAdmin gửi `PUT /api/admin/tenants/{tenantId}/quota` với tổng quota hợp lệ, `THEN` hệ thống `SHALL` đọc tổng hiện tại và gọi `GrantTenantStorageQuotaCommand` cho phần tăng hoặc `ReduceTenantStorageQuotaCommand` cho phần giảm; tổng không đổi trả DTO hiện tại.
- **EARS-02 (Unwanted):** `IF` không tìm thấy Tenant theo `TenantId`, `THEN` hệ thống `SHALL` ném ngoại lệ `KeyNotFoundException("Không tìm thấy Tenant với ID {request.TenantId}")`.
- **EARS-03 (Unwanted):** `IF` một yêu cầu tăng quota không tìm thấy Cloud Provider theo `StorageProviderId`, `THEN` hệ thống `SHALL` ném ngoại lệ `KeyNotFoundException("Không tìm thấy Cloud Provider với ID {request.StorageProviderId}")`.
- **EARS-04 (Unwanted):** `IF` yêu cầu tăng quota chọn Cloud Provider đang bị vô hiệu hóa (`IsActive = false`), `THEN` hệ thống `SHALL` ném ngoại lệ `InvalidOperationException("Cloud Provider '{provider.Name}' hiện đang bị vô hiệu hóa.")`.
- **EARS-05 (Unwanted):** `IF` `QuotaBytes` yêu cầu vượt quá dung lượng khả dụng chưa phân bổ của Provider (`availableForThisTenant`), `THEN` hệ thống `SHALL` ném ngoại lệ `InvalidOperationException("Vượt quá dung lượng khả dụng của Cloud Provider! Bạn yêu cầu {requestedGB} GB nhưng Cloud chỉ còn {availableGB} GB.")`.
- **EARS-06 (Unwanted):** `IF` tổng quota Tenant sau giảm thấp hơn mức bảo vệ hạn mức đã cấp cho phòng ban hoặc dữ liệu đang dùng, `THEN` backend `SHALL` từ chối bằng BusinessRuleException/HTTP 400 trước mọi thay đổi, không sửa phân bổ cấp con, không trả lại phần đó cho pool Provider và không ghi audit giảm quota thành công. Frontend chặn Save và hiển thị hạn mức tối thiểu.
- **EARS-07 (State-driven):** Mức có thể thu hồi `SHALL` xét từng root allocation theo `Granted - max(Used, AllocatedToChildren, tổng Granted của các allocation con thực tế)` và giới hạn tổng theo ngân sách Department.QuotaBytes và Tenant.StorageUsedBytes. Không chỉ tin cached AllocatedToChildrenBytes; dữ liệu thiếu/lệch không cho phép thu hồi cam kết cấp con. Giữ transaction Serializable và Version concurrency token hiện có.

---

## 4. Non-Functional Requirements (NFR)
- **NFR-RELIABILITY-01:** Bảo đảm tính toàn vẹn: Tổng hạn mức phân bổ cho các Tenant của 1 Provider không được vượt quá dung lượng đĩa thực tế của Provider đó.

---

## 5. Data Model & Error Contract
- **Request:** `PUT /api/admin/tenants/{tenantId}/quota`, JSON `{ storageProviderId, quotaBytes }`. `quotaBytes` bắt buộc, là số nguyên bytes không âm; thiếu/null/âm trả HTTP 400. Số 0 hợp lệ. DTO nullable phục vụ phân biệt thiếu giá trị với 0.
- **Response:** `TenantStorageQuotaDto`
- GET quota bổ sung `minimumQuotaBytes` (computed, nullable trên response write/phiên bản cũ); editor refresh GET để nhận floor hiện tại. Không thêm cột DB. UI vẫn kiểm tra tối thiểu từ phân bổ/usage hiện có nếu response cũ thiếu field.
- **Exceptions:**
  - `KeyNotFoundException`: Tenant hoặc Provider không tồn tại.
  - `InvalidOperationException`: Provider bị tắt hoặc phần tăng vượt quá dung lượng có thể cấp; giữ nguyên lỗi nghiệp vụ hiện có.

---

### Editor refresh and input contract — implemented 2026-12-06

- On each tenant open/reopen/change (including tenants sharing one Provider), load the current quota and Provider availability again. Provider changes also trigger a fresh availability request. Ignore responses from previous tenants, providers or editor generations.
- Validate limits in integer bytes. The maximum total is current Tenant quota plus the selected Provider's available-to-allocate bytes. Display rounding must not alter stored quota or permit an increase above the raw-byte maximum. No invented UI capacity is allowed when requests fail.
- Keep explicit zero visible and preserve it on reset. An empty/invalid field is an unfinished draft; disable Save and do not convert it to zero. Preserve exact bytes on initialization and opted-in unit changes. The shared input retains the numeric callback contract for other callers.
- Save is disabled until the current Tenant quota is loaded. Increases require confirmed Provider availability; reductions may proceed without that availability only when they preserve the protected minimum. Duplicate submission is blocked while the operation and its refresh are pending.
- Await the write, re-read Tenant quota, refresh current Provider availability, and refresh the parent dashboard/Provider summaries and filtered tenant page. Dashboard writes must complete before restoring the paginated tenant list. Existing allocation/locking services are unchanged.
- If a write succeeds but refresh fails, report that the quota was saved and refresh is incomplete; block additional increases until the user reloads quota data. A failed write must not display a success message. Opening another Tenant always fetches its own data.
- A reduction can touch multiple Provider allocations; the selected Provider is the source for increases only. Refresh global Provider summaries and fetch availability again on opening another tenant/provider. Changing quota does not transfer files or automatically redistribute departmental allocations.
- Backend availability and allocation capacity checks remain authoritative under concurrent administrators. There is no polling, cross-session push refresh, quota-service rewrite or database migration in this correction.

## 6. Acceptance Criteria (BDD)
```gherkin
Scenario: Cấp phát hạn mức lưu trữ cho Tenant thành công
  Given Tenant "Tenant-A" đang dùng 5 GB
  And Provider "Google Drive" còn khả dụng 40 GB
  When SystemAdmin cấp phát 20 GB cho "Tenant-A"
  Then StorageQuotaBytes của Tenant-A được cập nhật thành 20 GB
  And phản hồi TenantStorageQuotaDto chính xác
```

---

Additional regression scenarios:

| Scenario | Required result |
| --- | --- |
| Raise/lower Tenant A quota, then open Tenant B on the same Provider | Availability is fetched again and reflects the changed Provider pool. |
| Clear input and press Save | Save disabled, no write; missing/null API field rejected. |
| Explicitly enter 0 while Tenant has used/allocated quota | Zero remains visible as a draft, but Save is disabled and backend rejects the reduction. |
| Pool has 0.4 GB available and requested increase is 0.5 GB | Reject increase using byte precision. |
| Availability fails | No fake capacity; block increases, allow valid reductions. |
| Save succeeds but refresh fails | Show saved-with-refresh-warning; require reload before further increases. |
| Switch tenant while an earlier request/write is pending | Old responses do not overwrite the current Tenant editor. |

## 7. Out of Scope
- Tự động di chuyển dữ liệu giữa các Provider khi Tenant được đổi sang Provider khác.

---

## 8. Feature Lock
- **Locked Scope:** Kiểm tra ràng buộc dung lượng và gán quota cho Tenant.
- **Change Path:** `/sdd-update --feature=allocate-tenant-storage-quota --artifact=spec --bump=patch`
- **Lock Boundary:** Feature `allocate-tenant-storage-quota` only.

---

## 9. AI Recommendation và Human Final Review
```text
AI RECOMMENDATION: PENDING HUMAN REVIEW
HUMAN DECISION REQUIRED: Phê duyệt bản đặc tả SPEC.md cho feature allocate-tenant-storage-quota.
NEXT STEP: Authorized Human reviewer records APPROVED, REVISE, or REJECTED.
```

## 10. Implementation and authorization record — 2026-12-06

The project owner explicitly requested: “Fix the quota refresh and zero/empty input issues together, keep the existing backend quota-locking behavior, and update the SDD.” This authorizes this local correction; it does not approve unrelated historical draft specifications or deployment.

Implementation: frontend TenantDetailsModal delegates quota state to useTenantQuotaEditor; QuotaUnitInput supports a separate empty-draft callback and precision-preserving conversions; SystemAdminPortal awaits dashboard/provider and filtered tenant-list refresh. Backend TenantQuotaController rejects absent/null/negative quotaBytes and continues routing valid targets through existing grant/reduce handlers. No schema or lock-service changes.

Validation: frontend selected regression/UX suites 26 passed; backend controller/allocation/capacity/locking suites 82 passed. Tests use mocked network calls and EF InMemory where applicable; they do not prove live MySQL/Redis or multi-browser concurrency. See IMPLEMENTATION.md for commands and final build evidence.
