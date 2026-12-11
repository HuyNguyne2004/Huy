# SPEC: Department Quota by Storage Provider (Xem & Điều chỉnh Hạn mức Phòng ban theo từng Nguồn lưu trữ)

- **Feature Slug:** `department-quota-by-provider`
- **Module:** `TenantAdmin`
- **Version:** `1.0.0`
- **Status:** `APPROVED`
- **Spec Depth:** `DETAILED`
- **Methodology Profile:**
  - Depth: `DETAILED`
  - Rationale: Bổ sung API công khai mới (additive, không breaking) cho phép TenantAdmin xem và điều chỉnh phần hạn mức phòng ban nằm trên từng `StorageProvider`. Thao tác trực tiếp trên cây `QuotaAllocation` (Tenant → Department → User/DepartmentShared); sai sót làm lệch `AllocatedToChildrenBytes` giữa các cấp.
  - Risk Posture: `HIGH` (toàn vẹn cây hạn mức đa nguồn, race condition khi điều chỉnh đồng thời, IDOR liên tenant).
  - Review Route: `Architecture & Security Review Mandatory`
- **Related Spec:** [allocate-department-storage-quota](../allocate-department-storage-quota/SPEC.md) — luồng đặt **tổng** hạn mức (FIFO), được giữ nguyên.

---

## 1. Context & Goal

### 1.1 Bối cảnh

- Hạn mức phòng ban được lưu thành nhiều dòng `QuotaAllocation` (`OwnerKind = Department`), mỗi dòng gắn một `StorageProviderId` và một `ParentAllocationId` trỏ về dòng của Tenant trên cùng provider.
- Endpoint hiện tại `PUT /api/tenant/{tenantId}/departments/{departmentId}/quota` chỉ nhận **tổng** `QuotaBytes` và gọi `IQuotaAllocationService.SetTotalAsync`: tăng thì chia FIFO giữa các nguồn của Tenant, giảm thì bớt theo planner. TenantAdmin không biết và không chọn được phần quota nằm ở storage nào.
- `GrantAsync(kind, ownerId, bytes, storageProviderId)` **đã hỗ trợ** trích quota từ một provider cụ thể của cấp cha. `ReduceAsync` **chưa hỗ trợ** bớt theo provider.
- `AllocateDepartmentQuotaModal.tsx` hiện chỉ hiển thị `tenant.allocations`, tức phần **còn trống của Tenant**, không phải nguồn quota mà phòng ban đang giữ.

### 1.2 Mục tiêu

1. TenantAdmin xem được phần hạn mức phòng ban trên từng storage: đã cấp, đã chia cho cấp con, đã dùng, có thể bớt, có thể thêm.
2. TenantAdmin đặt hạn mức **đích** cho phòng ban trên một hoặc nhiều storage trong một thao tác nguyên tử.
3. Giữ nguyên luồng đặt tổng hạn mức (FIFO) hiện có. UI có 2 tab: "Tổng hạn mức" và "Theo nguồn lưu trữ".

---

## 2. Actors & Roles

| Actor | Quyền | Phạm vi |
| :--- | :--- | :--- |
| `TenantAdmin` | `storage.manage` | Actor **duy nhất** được dùng. Chỉ phòng ban thuộc Tenant của chính mình (tenant lấy từ phiên xác thực, fallback DB; không tin `tenantId` trên route). |
| `SystemAdmin` | — | **Bị từ chối** (quyết định Human 2026-12-05). Khác endpoint `PUT .../quota` cũ, vốn cho phép SystemAdmin. |
| `DepartmentAdmin` và các vai trò khác | — | Bị từ chối, kể cả khi có policy `storage.manage` (phải đi luồng yêu cầu/duyệt quota). |

---

## 3. Thuật ngữ & Công thức

Với phòng ban `D` và provider `P`. Gọi `rows(D,P)` là các dòng `QuotaAllocation` có `OwnerKind = Department`, `OwnerId = D`, `StorageProviderId = P`, và `tenantRows(P)` là các dòng của Tenant trên `P`.

| Đại lượng | Công thức |
| :--- | :--- |
| `grantedBytes` | `Σ rows(D,P).GrantedBytes` |
| `allocatedToChildrenBytes` | `Σ rows(D,P).AllocatedToChildrenBytes` (đã chia cho User + DepartmentShared) |
| `usedBytes` | `Σ rows(D,P).UsedBytes` |
| `reducibleBytes` | `Σ max(0, Granted − max(cached AllocatedToChildren, actual child Granted) − Used)` trên `rows(D,P)`, giới hạn thêm bởi phần có thể thu hồi của toàn phòng sau khi bảo vệ ngân sách nhân viên/Kho chung. |
| `tenantFreeBytes` | `Σ max(0, row.GrantedBytes − row.AllocatedToChildrenBytes)` trên `tenantRows(P)` |
| `minTargetBytes` | `grantedBytes − reducibleBytes` |
| `maxTargetBytes` | `grantedBytes + tenantFreeBytes` |

**Contract đích (target):** client gửi giá trị mong muốn cuối cùng `targetBytes` cho từng provider. Server tự tính `delta = targetBytes − grantedBytes`: dương thì cấp thêm, âm thì bớt, bằng 0 thì bỏ qua. Mỗi item kèm `expectedGrantedBytes` (giá trị client đã thấy khi mở modal) để phát hiện thay đổi đồng thời.

---

## 4. Functional Requirements (EARS)

### UC-DQP-01: Xem nguồn hạn mức phòng ban theo provider

- **EARS-DQP-01 (Event-driven):** `WHEN` caller gọi `GET /api/tenant/{tenantId}/departments/{departmentId}/quota-allocations` và vượt qua kiểm tra quyền, `THEN` hệ thống `SHALL` trả về `DepartmentQuotaAllocationsDto` gồm một item cho mỗi provider thuộc hợp `{P | rows(D,P) ≠ ∅} ∪ {P | tenantFreeBytes(P) > 0}`, mỗi item có đủ các đại lượng ở mục 3.
- **EARS-DQP-02 (Ubiquitous):** Danh sách item `SHALL` sắp theo thứ tự FIFO của dòng Tenant gốc (`RootCreatedAt`, rồi `CreatedAt`), cùng thứ tự với planner hiện tại.
- **EARS-DQP-03 (Ubiquitous):** Response `SHALL` kèm tổng `totalGrantedBytes = Σ grantedBytes` và `totalGrantedBytes` `SHALL` bằng `department.StorageQuotaBytes`.
- **EARS-DQP-04 (Ubiquitous):** Response `SHALL NOT` chứa thông tin xác thực hoặc cấu hình bí mật của provider (credential, token, root folder id). Chỉ trả `storageProviderId`, `storageProviderName`, `providerType`.

### UC-DQP-02: Điều chỉnh hạn mức phòng ban theo provider

- **EARS-DQP-10 (Event-driven):** `WHEN` caller gửi `PUT /api/tenant/{tenantId}/departments/{departmentId}/quota-allocations` với `items[]` hợp lệ, `THEN` hệ thống `SHALL` mở transaction `IsolationLevel.Serializable`, áp dụng mọi item theo thứ tự **bớt trước, cấp sau**, ghi `AuditLog`, commit và trả về `DepartmentQuotaAllocationsDto` sau thay đổi.
- **EARS-DQP-11 (Event-driven):** `WHEN` một item có `delta > 0`, `THEN` hệ thống `SHALL` gọi `GrantAsync(Department, D, delta, P)`. Toàn bộ `delta` `SHALL` được trích từ `tenantRows(P)`, không lan sang provider khác.
- **EARS-DQP-12 (Event-driven):** `WHEN` một item có `delta < 0`, `THEN` hệ thống `SHALL` gọi `ReduceOnProviderAsync(Department, D, P, |delta|)`. Method chỉ giảm `GrantedBytes` trên provider được chọn (LIFO), kiểm tra lại reducibleBytes có bảo vệ allocation con thực tế và ngân sách nhân viên/Kho chung trước mọi thay đổi, rồi trừ tương ứng AllocatedToChildrenBytes của cha. Không dùng phần trống provider khác để thu hồi quota đã cấp trên provider này.
- **EARS-DQP-13 (Event-driven):** `WHEN` một item có `delta = 0`, `THEN` hệ thống `SHALL` bỏ qua item đó.
- **EARS-DQP-14 (Event-driven):** `WHEN` transaction commit thành công và tổng hạn mức thay đổi, `THEN` hệ thống `SHALL`, ngoài transaction: (a) ghi `QuotaHistory` (`ManualAdjusted`) cho trưởng phòng đang hoạt động, (b) gọi `IQuotaLockMonitor.ReevaluateAsync` cho owner `Department D`, (c) gọi `IAccountFolderProvisioningService.EnsureQuotaOwnerFoldersAsync(Department, D)` (best-effort) để tạo folder phòng ban trên provider mới được cấp, (d) gửi `IQuotaAdjustmentNotifier.NotifyQuotaAdjustedAsync` (best-effort). Mục (a) được ghi trong transaction, giống luồng hiện tại.
- **EARS-DQP-15 (Ubiquitous):** `AuditLog` `SHALL` có `Action = "AdjustDepartmentQuotaByProvider"` và `Details` liệt kê từng provider thay đổi theo dạng `"{providerName}: {old} → {new}"`, kèm tổng cũ → mới.
- **EARS-DQP-16 (Ubiquitous):** Sau khi commit, các bất biến sau `SHALL` đúng: `department.StorageQuotaBytes = Σ rows(D,*).GrantedBytes`; với mọi dòng Tenant `t`, `t.AllocatedToChildrenBytes = Σ GrantedBytes` của các dòng con trỏ về `t`; với mọi dòng `r`, `0 ≤ r.AllocatedToChildrenBytes + r.UsedBytes ≤ r.GrantedBytes`.

### Unwanted behaviours

- **EARS-DQP-20 (Unwanted):** `IF` caller không phải `TenantAdmin` của chính tenant chứa phòng ban (kể cả `SystemAdmin`), `THEN` hệ thống `SHALL` từ chối với `"Bạn không có quyền điều chỉnh hạn mức phòng ban của tổ chức này."` (GET dùng `"Bạn không có quyền xem hạn mức phòng ban của tổ chức này."`).
- **EARS-DQP-21 (Unwanted):** `IF` phòng ban không tồn tại hoặc thuộc tenant khác, `THEN` hệ thống `SHALL` trả `"Không tìm thấy Phòng ban tương ứng trong tổ chức."` (cùng một thông báo cho cả hai trường hợp, không rò thông tin).
- **EARS-DQP-22 (Unwanted):** `IF` `items` rỗng, hoặc có `storageProviderId` trùng lặp, hoặc có `targetBytes < 0`, `THEN` hệ thống `SHALL` từ chối trước khi mở transaction với `"Danh sách điều chỉnh không hợp lệ."`.
- **EARS-DQP-23 (Unwanted):** `IF` một `storageProviderId` không có trong `rows(D,P)` và cũng không có trong `tenantRows(P)`, `THEN` hệ thống `SHALL` rollback và trả `"Nguồn lưu trữ '{providerId}' không thuộc hạn mức của tổ chức."`.
- **EARS-DQP-24 (Unwanted):** `IF` với bất kỳ item nào `expectedGrantedBytes ≠ grantedBytes` hiện tại trong DB, `THEN` hệ thống `SHALL` rollback toàn bộ và trả `"Hạn mức phòng ban trên '{providerName}' đã thay đổi. Vui lòng tải lại và thử lại."`.
- **EARS-DQP-25 (Unwanted):** `IF` `targetBytes < minTargetBytes`, tức phần cần bớt lớn hơn phần còn trống chưa chia/chưa dùng trên provider đó, `THEN` hệ thống `SHALL` rollback toàn bộ và trả `"Không thể giảm hạn mức trên '{providerName}' xuống dưới {FormatBytes(minTargetBytes)} vì phần này đã được chia cho thành viên/thư mục chung hoặc đã sử dụng. Hãy thu hồi ở cấp phòng ban trước."`.
- **EARS-DQP-26 (Unwanted):** `IF` `targetBytes > maxTargetBytes`, `THEN` hệ thống `SHALL` rollback toàn bộ và trả `"Nguồn '{providerName}' của tổ chức chỉ còn trống {FormatBytes(tenantFreeBytes)}."`.
- **EARS-DQP-27 (Unwanted):** `IF` bất kỳ item nào thất bại, `THEN` hệ thống `SHALL` rollback **tất cả** item (all-or-nothing) và không gửi notification hay chạy provisioning.

### UC-DQP-03: Frontend

- **EARS-DQP-30 (Event-driven):** `WHEN` TenantAdmin mở `AllocateDepartmentQuotaModal`, `THEN` modal `SHALL` hiển thị 2 tab: "Tổng hạn mức" (luồng hiện tại, không đổi hành vi) và "Theo nguồn lưu trữ".
- **EARS-DQP-31 (Event-driven):** `WHEN` tab "Theo nguồn lưu trữ" được mở, `THEN` FE `SHALL` gọi API GET (EARS-DQP-01) và hiển thị mỗi provider một dòng gồm: tên storage, đang cấp, đã chia/đã dùng, còn thêm được, và ô nhập `QuotaUnitInput` có `minBytes = minTargetBytes`, `maxBytes = maxTargetBytes`.
- **EARS-DQP-32 (State-driven):** `WHILE` có ít nhất một dòng có giá trị ngoài `[minTargetBytes, maxTargetBytes]`, tổng sau giảm nhỏ hơn `minimumTotalQuotaBytes`, hoặc không dòng nào thay đổi, FE `SHALL` vô hiệu hóa nút xác nhận. GET bổ sung minimumTotalQuotaBytes tính từ toàn phòng; bảo vệ cả ngân sách legacy chưa có allocation con. Backend vẫn kiểm tra lại trong transaction.
- **EARS-DQP-33 (Ubiquitous):** FE `SHALL` hiển thị dòng tổng (tổng cũ → tổng mới) và highlight các dòng đã thay đổi.
- **EARS-DQP-34 (Event-driven):** `WHEN` TenantAdmin xác nhận, `THEN` FE `SHALL` chỉ gửi các item có thay đổi, mỗi item kèm `expectedGrantedBytes` lấy từ dữ liệu GET.
- **EARS-DQP-35 (Event-driven):** `WHEN` PUT thành công, `THEN` FE `SHALL` gọi `handleAdjustDepartmentQuotaByProvider` trong `TenantAdminContext`. Handler này `SHALL` tải lại danh sách phòng ban và thông tin tenant (quota chưa phân bổ, `tenant.allocations`), gọi `bumpQuotaRefreshVersion()` để các widget quota khác làm mới, hiển thị toast thành công, rồi đóng modal.
- **EARS-DQP-36 (Event-driven):** `WHEN` PUT trả lỗi, `THEN` FE `SHALL` giữ modal mở, hiển thị thông báo lỗi từ BE. Nếu lỗi là xung đột (EARS-DQP-24), FE `SHALL` tự tải lại dữ liệu GET.

---

## 5. Non-Functional Requirements

- **NFR-REL-01:** Command chạy trong `IsolationLevel.Serializable` qua `Database.CreateExecutionStrategy()`, cùng mẫu với `AllocateDepartmentStorageQuotaCommandHandler`.
- **NFR-REL-02:** `ReduceOnProviderAsync` tuân thủ hợp đồng của `IQuotaAllocationService`: không gọi `SaveChangesAsync`, không mở transaction, cập nhật `Version` của mọi dòng chạm tới, đồng bộ aggregate (`department.StorageQuotaBytes`) qua `SyncAggregateAsync`.
- **NFR-SEC-01:** Chỉ chấp nhận `Role == "TenantAdmin"` (không có nhánh SystemAdmin). Kiểm tra phạm vi tenant như IDOR C-1: tenant của caller lấy từ phiên xác thực, phòng ban load với điều kiện `TenantId == callerTenant`.
- **NFR-SEC-02:** Validate input tại transport boundary: `storageProviderId` là GUID hợp lệ, `targetBytes` và `expectedGrantedBytes` ≥ 0, `items.Count ≤ 50`.
- **NFR-COMPAT-01:** Không sửa request/response của `PUT .../quota` hiện có. Luồng FIFO và mọi màn hình đang gọi `allocateDepartmentQuotaApi` giữ nguyên hành vi.
- **NFR-PERF-01:** GET dùng `AsNoTracking`, tối đa 3 query (dòng Department, dòng Tenant, tên provider), không N+1.

---

## 6. Data Model & API Contract

Không đổi DB schema; dùng bảng `QuotaAllocations` hiện có.

### 6.1 GET

`GET /api/tenant/{tenantId}/departments/{departmentId}/quota-allocations`, Policy `storage.manage`, Response `Result<DepartmentQuotaAllocationsDto>`

```json
{
  "departmentId": "guid",
  "departmentName": "D1",
  "totalGrantedBytes": 10737418240,
  "items": [
    {
      "storageProviderId": "guid",
      "storageProviderName": "Google Drive Primary",
      "providerType": "GoogleDrive",
      "grantedBytes": 10415497216,
      "allocatedToChildrenBytes": 0,
      "usedBytes": 5905580032,
      "reducibleBytes": 4509917184,
      "tenantFreeBytes": 10415497216,
      "minTargetBytes": 5905580032,
      "maxTargetBytes": 20830994432
    }
  ]
}
```

### 6.2 PUT

`PUT /api/tenant/{tenantId}/departments/{departmentId}/quota-allocations`, Policy `storage.manage`

```json
{
  "items": [
    { "storageProviderId": "guid", "expectedGrantedBytes": 10415497216, "targetBytes": 12884901888 },
    { "storageProviderId": "guid", "expectedGrantedBytes": 321921024,   "targetBytes": 0 }
  ]
}
```

Response: `Result<DepartmentQuotaAllocationsDto>` (trạng thái sau thay đổi).

### 6.3 Thành phần mới

| Tầng | Thành phần |
| :--- | :--- |
| Application | `IQuotaAllocationService.ReduceOnProviderAsync(QuotaOwnerKind kind, Guid ownerId, Guid storageProviderId, long bytes, CancellationToken ct)` |
| Application | `GetDepartmentQuotaAllocationsQuery` + handler, `DepartmentQuotaAllocationsDto`, `DepartmentQuotaAllocationItemDto` |
| Application | `AdjustDepartmentQuotaByProviderCommand(TenantId, DepartmentId, IReadOnlyList<ProviderQuotaTarget> Items)` + handler + validator |
| API | 2 action mới trong `Controllers/Tenant/DepartmentsController.cs` |
| FE | `getDepartmentQuotaAllocationsApi`, `adjustDepartmentQuotaByProviderApi`, type `DepartmentQuotaAllocationItem`, `handleAdjustDepartmentQuotaByProvider` trong `TenantAdminContext`, tab mới trong `AllocateDepartmentQuotaModal.tsx` |

### 6.4 Error contract

Mọi lỗi nghiệp vụ trả `400 Bad Request` với `Result.Failure(message)` theo đúng thông báo ở EARS-DQP-20…27. Chưa xác thực trả `401`.

---

## 7. Acceptance Criteria (BDD)

```gherkin
Background:
  Given Tenant có 2 nguồn: "Google Drive Primary" (GDP) và "Google Drive Primary 2" (GDP2)
  And phòng ban "D1" giữ 9.7 GB trên GDP và 0.3 GB trên GDP2 (tổng 10 GB)
  And tenant còn trống 9.7 GB trên GDP và 0.3 GB trên GDP2

Scenario: Xem nguồn hạn mức theo provider
  When TenantAdmin gọi GET quota-allocations của D1
  Then response có 2 item GDP (granted 9.7 GB) và GDP2 (granted 0.3 GB)
  And totalGrantedBytes = 10 GB = department.StorageQuotaBytes

Scenario: Cấp thêm đúng trên một provider
  When TenantAdmin đặt GDP: expected 9.7 GB, target 12 GB
  Then D1 trên GDP = 12 GB, D1 trên GDP2 vẫn = 0.3 GB
  And tenant trống trên GDP giảm 2.3 GB, trên GDP2 không đổi
  And department.StorageQuotaBytes = 12.3 GB

Scenario: Chuyển quota giữa hai provider trong một lần
  When TenantAdmin đặt GDP2: target 0 và GDP: target 10 GB
  Then hệ thống bớt GDP2 trước rồi cấp GDP
  And tổng của D1 vẫn là 10 GB, toàn bộ nằm trên GDP

Scenario: Từ chối giảm phần đã chia cho thành viên
  Given trên GDP, D1 đã chia 6 GB cho thành viên (allocatedToChildren = 6 GB)
  When TenantAdmin đặt GDP: target 5 GB
  Then hệ thống rollback và trả lỗi "Không thể giảm hạn mức trên 'Google Drive Primary' xuống dưới 6 GB ..."
  And không có dòng QuotaAllocation nào thay đổi

Scenario: Từ chối vượt phần trống của tenant trên provider
  When TenantAdmin đặt GDP2: target 1 GB
  Then hệ thống trả lỗi "Nguồn 'Google Drive Primary 2' của tổ chức chỉ còn trống 0.3 GB."

Scenario: All-or-nothing
  When TenantAdmin gửi GDP: target 12 GB (hợp lệ) và GDP2: target 5 GB (vượt)
  Then không item nào được áp dụng

Scenario: Xung đột đồng thời
  Given một admin khác vừa đổi D1 trên GDP thành 8 GB
  When TenantAdmin gửi GDP: expected 9.7 GB, target 11 GB
  Then hệ thống trả lỗi "Hạn mức phòng ban trên 'Google Drive Primary' đã thay đổi ..."
  And FE tự tải lại dữ liệu

Scenario: IDOR liên tenant
  When TenantAdmin của tenant B gọi GET hoặc PUT cho phòng ban thuộc tenant A
  Then hệ thống từ chối, không tiết lộ phòng ban có tồn tại hay không

Scenario: SystemAdmin bị từ chối
  When SystemAdmin gọi GET hoặc PUT quota-allocations của D1
  Then hệ thống từ chối với thông báo không có quyền
  And không có dòng QuotaAllocation nào thay đổi

Scenario: Luồng tổng (FIFO) không bị ảnh hưởng
  When TenantAdmin dùng tab "Tổng hạn mức" đặt D1 = 15 GB
  Then hành vi giống hệt allocate-department-storage-quota hiện tại
```

---

## 8. Test Plan

- **Unit test `QuotaAllocationService.ReduceOnProviderAsync`:** chỉ chạm `rows(D,P)`; trả `AllocatedToChildrenBytes` cho dòng cha; chặn khi vượt phần trống; đồng bộ aggregate.
- **Unit test handler command:** các scenario ở mục 7, thứ tự bớt trước cấp sau, rollback khi có item lỗi, không gọi notifier/provisioning khi lỗi, IDOR.
- **Unit test handler query:** công thức mục 3, gồm provider tenant còn trống mà phòng ban chưa có phần.
- **FE (kiểm thử tay):** dữ liệu như ảnh (D1 10 GB, đã dùng 5.5 GB, 2 drive). Các trường hợp min/max, disable nút, highlight, xung đột tự reload, tab FIFO không đổi.

---

## 9. Out of Scope

- Tự động thu hồi quota của thành viên hoặc thư mục chung khi giảm quota phòng ban theo provider.
- Di chuyển file vật lý giữa các provider (rehome). Feature này chỉ chuyển hạn mức, không chuyển dữ liệu.
- Điều chỉnh theo provider cho cấp User/DepartmentShared (DepartmentAdmin).
- Sửa endpoint `PUT .../quota` hoặc thay đổi thuật toán FIFO.

---

## 10. Resolved Questions (Human, 2026-12-05)

1. `SystemAdmin` **không** được dùng 2 endpoint này. Chỉ `TenantAdmin` (xem mục 2, EARS-DQP-20, NFR-SEC-01).
2. Công thức `reducibleBytes` **giữ việc trừ `UsedBytes`** của dòng `Department`, để an toàn dù dòng đó có `UsedBytes > 0` hay không.

---

## 11. Feature Lock

- **Locked Scope:** GET/PUT `quota-allocations` của phòng ban, `ReduceOnProviderAsync`, tab "Theo nguồn lưu trữ" trong `AllocateDepartmentQuotaModal`.
- **Change Path:** `/sdd-update --feature=department-quota-by-provider --artifact=spec --bump=patch`
- **Lock Boundary:** Feature `department-quota-by-provider` only.

---

## 12. AI Recommendation và Human Final Review

```text
AI RECOMMENDATION: APPROVE (đề xuất của Agent, không phải quyết định)
HUMAN DECISION: APPROVED — xem Human Final Review bên dưới.
```

**AI Agent Recommendation**
- Evidence: `GrantSubAsync` đã hỗ trợ `storageProviderId`; `ReduceAsync` không lọc theo provider; endpoint cũ chỉ nhận tổng.
- Risk: lệch `AllocatedToChildrenBytes` nếu `ReduceOnProviderAsync` không trả về dòng cha; ghi đè đồng thời (đã giảm thiểu bằng `expectedGrantedBytes` + `Serializable`).
- Alternative: contract delta (`deltaBytes`) — đã loại vì gửi lại khi retry sẽ cộng hai lần, và client vẫn phải tự tính từ giá trị hiện tại.
- Decisions recorded from chat (2026-12-05): giữ cả 2 tab; chặn giảm theo `granted − allocatedToChildren − used` từng provider.

### Human Final Review
- **Status:** `APPROVED`
- **Reviewer:** Human project owner (Claude Code chat session)
- **Decision:** "tôi duyệt spec này", kèm 2 điều chỉnh: SystemAdmin không được dùng; giữ trừ `UsedBytes`. Cả hai đã được đưa vào v1.0.0.
- **Timestamp:** 2026-12-05
- **Note:** Agent ghi lại theo yêu cầu explicit của Human trong chat, không tự approve. Nếu SPEC đổi sau thời điểm này, review sẽ mất hiệu lực và trở về `PENDING HUMAN REVIEW`.
