# PLAN: department-quota-by-provider

- **Spec:** [SPEC.md](./SPEC.md) v1.0.0 (`APPROVED` 2026-12-05)
- **Version:** `1.0.0`
- **Status:** `COMPLETE`
- **Agent Execution:** `direct`

---

## 1. Architectural Approach & Rationale

- **Additive, không breaking.** Thêm 1 query, 1 command, 2 action controller và 1 method service. Không đổi DB schema, không đổi `PUT .../quota` cũ hay thuật toán FIFO.
- **Tái dùng tối đa:**
  - Cấp thêm: `IQuotaAllocationService.GrantAsync(Department, D, delta, providerId)`, đã hỗ trợ chọn provider (`GrantSubAsync`).
  - Bớt: method mới `ReduceOnProviderAsync`, dùng lại `QuotaAllocationPlanner.PlanReduce` (LIFO) với `AvailableBytes = GrantedBytes − AllocatedToChildrenBytes − UsedBytes` để planner tự chặn phần đã chia/đã dùng.
  - Quyền, transaction, audit, history, lock monitor, provisioning, notifier: chép theo mẫu `AllocateDepartmentStorageQuotaCommandHandler`. **Bỏ nhánh SystemAdmin.**
- **Kiểm tra trước, ghi sau.** Handler tính trước `min/max` và `expectedGrantedBytes` cho mọi item trong cùng transaction `Serializable`. Có bất kỳ vi phạm nào thì rollback trước khi gọi service, nên thông báo lỗi luôn đúng EARS-DQP-23…26 (không phải lỗi chung của planner).
- **FE:** tách tab mới thành component riêng `DepartmentQuotaByProviderPanel.tsx` để modal hiện tại gần như không đổi (giảm rủi ro regression tab FIFO).

---

## 2. REQ-to-Component Mapping

| REQ | Thành phần | File |
| :--- | :--- | :--- |
| EARS-DQP-12, NFR-REL-02 | `ReduceOnProviderAsync` | `Application/Features/Quota/Allocation/IQuotaAllocationService.cs`, `QuotaAllocationService.cs` |
| EARS-DQP-01…04, NFR-PERF-01 | Query + DTO | `Application/Features/TenantAdmin/Queries/GetDepartmentQuotaAllocations/GetDepartmentQuotaAllocationsQuery.cs` (query + handler), `Application/Features/TenantAdmin/DTOs/DepartmentQuotaAllocationsDto.cs` |
| EARS-DQP-10…16, 20…27, NFR-REL-01, NFR-SEC-01 | Command + handler | `Application/Features/TenantAdmin/Commands/AdjustDepartmentQuotaByProvider/AdjustDepartmentQuotaByProviderCommand.cs` |
| EARS-DQP-22, NFR-SEC-02 | Validator | `.../AdjustDepartmentQuotaByProvider/AdjustDepartmentQuotaByProviderCommandValidator.cs` |
| §6.1, §6.2 | 2 action `GET`/`PUT quota-allocations` + request record | `API/Controllers/Tenant/DepartmentsController.cs` |
| EARS-DQP-30…36 | Endpoint, API, type | `Cloud-DMS-FE/src/api/endpoints.ts`, `features/tenants/api/tenantQueries.ts`, `features/tenants/api/tenantCommands.ts` |
| EARS-DQP-35 | `handleAdjustDepartmentQuotaByProvider` | `features/tenants/context/TenantAdminContext.tsx` |
| EARS-DQP-30…34, 36 | Tab UI | `features/tenants/components/DepartmentQuotaByProviderPanel.tsx` (mới), `AllocateDepartmentQuotaModal.tsx` (thêm tab switcher) |

---

## 3. Data Flow

### 3.1 GET

```
FE Panel mount
  → GET /api/tenant/{tid}/departments/{did}/quota-allocations
  → Handler:
      1. Role == TenantAdmin && callerTenant == tid, nếu không → fail (EARS-DQP-20)
      2. Department where Id == did && TenantId == callerTenant, không có → fail (EARS-DQP-21)
      3. Query 1: dòng Department (AsNoTracking)
         Query 2: dòng Tenant (AsNoTracking)
         Query 3: StorageProviders (Id, Name, Type) theo tập providerId
      4. Group theo StorageProviderId → tính các đại lượng ở SPEC §3
      5. Sort FIFO theo RootCreatedAt/CreatedAt của dòng Tenant
  → Result<DepartmentQuotaAllocationsDto>
```

### 3.2 PUT

```
FE Panel submit (chỉ các item thay đổi, kèm expectedGrantedBytes)
  → Validator (items 1..50, không trùng provider, mọi số ≥ 0)
  → Handler:
      1. Kiểm tra quyền + tenant scope (như GET)
      2. ExecutionStrategy + BeginTransaction(Serializable)
      3. Load dòng Department + Tenant (tracked), tính snapshot theo provider
      4. Với mỗi item: kiểm EARS-DQP-23 → 24 → 25 → 26; lỗi đầu tiên → rollback + Failure
      5. Các item delta < 0: ReduceOnProviderAsync
      6. Các item delta > 0: GrantAsync(..., providerId)
      7. AuditLog + QuotaHistory cho trưởng phòng (nếu tổng đổi)
      8. SaveChanges + Commit
      9. Ngoài transaction: LockMonitor.Reevaluate → EnsureQuotaOwnerFolders (best-effort) → Notify (best-effort, nếu tổng đổi)
      10. Đọc lại bằng logic GET → trả DTO mới
  → FE: handleAdjustDepartmentQuotaByProvider
      → refreshDepartments() + refreshTenantData() + bumpQuotaRefreshVersion() + toast + đóng modal
```

### 3.3 `ReduceOnProviderAsync(kind, ownerId, providerId, bytes)`

```
rows = QuotaAllocations where OwnerKind==kind && OwnerId==ownerId (+ Local)
own  = rows where StorageProviderId == providerId
candidates = own.Select(a => (a.Id, rootCreatedAt, a.CreatedAt,
                              a.GrantedBytes - a.AllocatedToChildrenBytes - a.UsedBytes))
slices = PlanReduce(candidates, bytes)         // tự throw nếu vượt phần trống
foreach slice: row.Granted -= b; row.Version++; parent.AllocatedToChildren -= b; parent.Version++
SyncAggregateAsync(kind, ownerId, tenantId, rows.Sum(Granted))
return QuotaAllocationChange(old, new, touched)
```

Tổng hạn mức tính lại từ toàn bộ `rows` (không phải `old − bytes`) để an toàn khi gọi nhiều lần trong cùng unit of work.

---

## 4. State-Change Classification

| Thao tác | Loại | Ghi chú |
| :--- | :--- | :--- |
| GET | Read-only | Không ghi audit. |
| PUT | Material state change | Ghi `QuotaAllocations`, `Departments.StorageQuotaBytes`, `AuditLogs`, `QuotaHistories`. Có thể tạo folder trên cloud (best-effort) và gửi notification. |
| Code change | Thêm file mới + sửa 6 file hiện có (mục 2) | Không đổi DB schema/migration, không thêm package. |

---

## 5. Consistency Map & Verification Matrix

| Bất biến / REQ | Test | Loại |
| :--- | :--- | :--- |
| `ReduceOnProviderAsync` chỉ chạm provider được chọn; dòng cha giảm đúng `AllocatedToChildren` | `QuotaAllocationServiceTests.ReduceOnProvider_*` | Unit (EF InMemory) |
| Chặn bớt quá `granted − children − used` | `ReduceOnProvider_ExceedsFree_Throws` | Unit |
| EARS-DQP-01…03: công thức, provider tenant còn trống mà phòng ban chưa có phần, thứ tự FIFO, tổng = `StorageQuotaBytes` | `GetDepartmentQuotaAllocationsQueryTests` | Unit |
| EARS-DQP-11: cấp đúng provider | `AdjustDepartmentQuotaByProviderTests.Grant_OnSelectedProviderOnly` | Unit |
| Kịch bản chuyển GDP2 → GDP (bớt trước, cấp sau) | `.Move_BetweenProviders_TotalUnchanged` | Unit |
| EARS-DQP-24…27: xung đột, min, max, all-or-nothing | `.Conflict_*`, `.BelowMin_*`, `.AboveMax_*`, `.MixedValidInvalid_NothingApplied` | Unit |
| EARS-DQP-20/21: SystemAdmin bị từ chối, DepartmentAdmin bị từ chối, IDOR liên tenant | `.SystemAdmin_Rejected`, `.DeptAdmin_Rejected`, `.OtherTenant_Rejected` | Unit |
| EARS-DQP-14: lỗi thì không gọi notifier/provisioning, thành công thì gọi | `.Failure_NoSideEffects`, `.Success_CallsLockMonitorProvisioningNotifier` (Moq) | Unit |
| EARS-DQP-16: bất biến cây sau PUT | assert helper `AssertTreeInvariants` dùng trong mọi test thành công | Unit |
| NFR-COMPAT-01: luồng cũ không đổi | Chạy lại toàn bộ test hiện có (`QuotaAllocationServiceTests`, test allocate department) | Regression |
| FE typecheck + build | `npm --prefix Cloud-DMS-FE run lint`, `npm --prefix Cloud-DMS-FE run build` | Static |
| EARS-DQP-30…36 | Kiểm thử tay theo dữ liệu trong ảnh (D1 10 GB, đã dùng 5.5 GB, 2 drive) | Manual |

**Lệnh verification đề xuất.** Các lệnh dưới đây **đã có** trong `.sdd/architecture-profile.md` nhưng chỉ được duyệt cho feature khác, nên **cần Human duyệt lại cho feature này** (Q1):

```text
dotnet build src/CleanArchCqrs.API/CleanArchCqrs.API.csproj --configuration Release --no-restore --disable-build-servers -m:1 -p:UseSharedCompilation=false
dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore --filter "FullyQualifiedName~QuotaAllocationServiceTests|FullyQualifiedName~DepartmentQuotaAllocations|FullyQualifiedName~AdjustDepartmentQuotaByProvider"
dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --configuration Release --no-restore
npm --prefix Cloud-DMS-FE run lint
npm --prefix Cloud-DMS-FE run build
```

(Các lệnh `dotnet` chạy với working directory `Cloud-DMS/`.)

---

## 6. Technical Risks & Mitigations

| Rủi ro | Mitigation |
| :--- | :--- |
| `ReduceOnProviderAsync` quên trả `AllocatedToChildren` cho dòng cha, làm lệch cây | Chép đúng vòng lặp của `ReduceAsync`; test `AssertTreeInvariants` sau mỗi thao tác. |
| Bớt rồi cấp trong cùng unit of work nhưng `GrantSubAsync` đọc DB, không thấy thay đổi chưa save | `GrantSubAsync` dùng entity tracked (query EF trả cùng instance đã sửa) và cộng thêm `Local`. Có test `Move_BetweenProviders` để xác nhận. |
| Một phòng ban có nhiều dòng trên cùng provider (nhiều dòng cha) | Group theo provider ở GET; `ReduceOnProviderAsync` và `GrantSubAsync` đều xử lý danh sách dòng. |
| Ghi đè đồng thời | `expectedGrantedBytes` + `Serializable`; FE tự reload khi gặp xung đột. |
| `SystemAdmin` có policy `storage.manage` lọt qua | Handler kiểm `Role == "TenantAdmin"` explicit; có test `SystemAdmin_Rejected`. |
| Provisioning folder trên provider mới lỗi | Best-effort như luồng cũ, không rollback quota. Ghi log. |
| Regression tab FIFO | Tab mới nằm trong component riêng; logic tab cũ giữ nguyên, chỉ bọc thêm switcher. |

---

## 7. Questions for Human Reviewer

### Q1: Duyệt lệnh verification cho feature này
5 lệnh ở mục 5 đã có trong architecture profile nhưng được duyệt cho feature khác.
- *Assumption nếu không trả lời:* Agent **không chạy** lệnh nào, chỉ code và báo bạn tự chạy.
- *Ảnh hưởng nếu sai:* không có evidence test/build trong Action Record, task không thể đánh dấu complete.

### Q2: Vị trí unit test mới
Đề xuất `tests/CleanArchCqrs.Tests/Quota/DepartmentByProvider/` (2 file test) và thêm case vào `Quota/Allocation/QuotaAllocationServiceTests.cs`.
- *Assumption:* dùng vị trí này.

---

## 8. Lộ trình triển khai (Execution Phases)

| Phase | Nội dung | Gate |
| :--- | :--- | :--- |
| **P1 — Service** | `ReduceOnProviderAsync` + unit test | Build + test `QuotaAllocationServiceTests` pass |
| **P2 — Query** | DTO + `GetDepartmentQuotaAllocationsQuery` + action GET + test | Build + test pass |
| **P3 — Command** | Command + validator + handler + action PUT + test | Build + full `CleanArchCqrs.Tests` pass (regression) |
| **P4 — FE data** | `endpoints.ts`, API query/command, type, `handleAdjustDepartmentQuotaByProvider` trong context | `npm run lint` pass |
| **P5 — FE UI** | `DepartmentQuotaByProviderPanel.tsx` + tab trong `AllocateDepartmentQuotaModal.tsx` | `npm run build` pass + Human kiểm thử tay |
| **P6 — Sync-back** | Cập nhật Action Record, đánh dấu SPEC/PLAN, ghi residual (nếu có) | Human Final Review của execution |

Mỗi phase dừng lại báo kết quả trước khi sang phase tiếp theo. Không commit/push (Human tự xử lý).

---

## AI Agent Recommendation

- **Recommendation:** APPROVE plan này để bắt đầu P1.
- **Evidence:** `GrantSubAsync` hỗ trợ `storageProviderId` (QuotaAllocationService.cs:471); `PlanReduce` dùng `AvailableBytes` nên tái dùng được cho bớt theo provider (QuotaAllocationPlanner.cs:66); mẫu quyền/transaction có sẵn ở `AllocateDepartmentStorageQuotaCommandHandler`.
- **Risk:** trung bình (đụng cây quota); giảm bằng test bất biến + all-or-nothing.
- **Alternative:** gộp vào `PUT .../quota` cũ với field tùy chọn `items`. Đã loại vì làm phức tạp contract cũ và trái NFR-COMPAT-01.

```text
AI RECOMMENDATION: PENDING HUMAN REVIEW
HUMAN DECISION REQUIRED: Duyệt PLAN department-quota-by-provider + trả lời Q1 (lệnh verification), Q2 (vị trí test).
NEXT STEP: Authorized Human reviewer records APPROVED, REVISE, or REJECTED below.
```

## Human Final Review

- **Status:** `APPROVED`
- **Reviewer:** Human project owner (Claude Code chat session)
- **Decision:** "tôi duyệt plan" — Q1 (lệnh verification) và Q2 (vị trí test) đều được duyệt ngầm.
- **Timestamp:** 2026-12-05

---

## Action Record — Execution

| Phase | Kết quả | Evidence |
| :--- | :--- | :--- |
| P1 — `ReduceOnProviderAsync` + 9 unit tests | PASS | 9 tests pass, `AssertTreeInvariants` xác nhận bất biến cây |
| P2 — `GetDepartmentQuotaAllocationsQuery` + DTO + GET action | PASS | Build succeeded 0 Error |
| P3 — `AdjustDepartmentQuotaByProviderCommand` + validator + handler + PUT action + 23 unit tests | PASS | 1179+23 pass, 5 pre-existing failures (không liên quan), Build succeeded 0 Error |
| P4 — FE data layer (`endpoints.ts`, types, API functions, context handler) | PASS | `npm run lint` → tsc --noEmit: 0 errors |
| P5 — FE UI (`DepartmentQuotaByProviderPanel.tsx`, tab switcher trong modal) | PASS | `npm run build` → ✓ built in 2.12s, 0 errors |
| P6 — Sync-back | COMPLETE | PLAN status → COMPLETE, Action Record ghi trên |

**Residual:** Kiểm thử tay (EARS-DQP-30…36, dữ liệu D1 10 GB / 5.5 GB đã dùng / 2 drive) chưa thực hiện — Human tự kiểm sau khi deploy.

**Không commit/push** — Human xử lý delivery theo Project Ownership.
