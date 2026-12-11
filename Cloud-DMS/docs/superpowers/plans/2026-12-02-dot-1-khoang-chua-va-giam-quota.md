# Đợt 1: Khoảng chừa provider và giảm quota không xuống dưới mức đang dùng — Kế hoạch triển khai

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** SystemAdmin không cấp được quota vượt (dung lượng thật − khoảng chừa − dùng ngoài); mọi lần giảm quota chỉ cắt phần còn trống và bị chặn dưới mức sàn; quota tạm hết hạn chỉ thu hồi phần cắt được và gia hạn phần còn lại; Trưởng phòng gửi được "Yêu cầu giải phóng dung lượng".

**Architecture:** Khoảng chừa là hai cột nullable trên `StorageProvider` và một hàm trong `ProviderCapacity` (mọi nơi tính "còn cấp được" đã đi qua `AvailableForGrant`). Quy tắc giảm sửa tại một chỗ là `QuotaAllocationService.ReduceAsync`, nên cả 4 luồng giảm và worker hết hạn cùng đổi hành vi. Luồng upload, rehome và con số "còn upload được" **không đổi** ở đợt này (spec 5.6.3).

**Tech Stack:** .NET 8, EF Core/MySQL (test bằng EF InMemory qua `TestDbContextFactory`), MediatR, FluentValidation, xUnit + FluentAssertions; React 19 + TypeScript + Vitest + Testing Library.

**Spec:** `docs/superpowers/specs/2026-12-02-chunked-multi-provider-storage-design.md` — mục A.6, A.7, A.8, A.9, A.10, 5.6.3, 7 (đợt 1), 10.

## Global Constraints

- Clean Architecture: Application không tham chiếu Infrastructure; `LayerDependencyTests` phải xanh.
- Mọi endpoint mới phải có `[Authorize(...)]`; `EndpointAuthorizationCoverageTests` phải xanh, không đụng `AnonymousAllowlist`.
- Mọi chuỗi hiển thị cho người dùng bằng tiếng Việt.
- Mọi nhánh `IsRelational()` / `ExecuteUpdate` phải có nhánh InMemory tương đương.
- Khoảng chừa mặc định: R = 10%, trần = 20 GiB (`20L * 1024 * 1024 * 1024`). Đơn vị GiB như hằng số `GB` trong test hiện có.
- Công thức: khoảng chừa = `min(cap × R / 100, trần)`, với `cap = TotalCapacityBytes > 0 ? TotalCapacityBytes : ProviderCapacity.DefaultCapacityBytes`.
- Phần còn trống của một phần quota = `max(0, GrantedBytes − max(UsedBytes, AllocatedToChildrenBytes))`.
- Mọi caller của `ReduceAsync` / `SetTotalAsync` phải chạy trong transaction `IsolationLevel.Serializable` (các caller hiện có đều đã làm vậy — giữ nguyên).
- Không sửa luồng upload, `PickForUpload`, `QuotaRehomeService`, `GetUploadableBytesAsync` ở đợt này.
- Commit message tiếng Việt không dấu.
- Build backend có thể lỗi khoá file khi API đang chạy: dừng API, hoặc thêm `-p:OutDir=$env:TEMP\clouddms-dot1` vào lệnh `dotnet test`.
- Frontend dùng `npm.cmd`; `npm.cmd run lint` phải sạch.

## Review Focus

1. **Giảm quota chạy đồng thời với upload trên cùng phần.** Kỳ vọng: sau cả hai, không phần nào có `GrantedBytes < max(UsedBytes, AllocatedToChildrenBytes)`; một trong hai bị từ chối. InMemory không chứng minh được khoá — Task 4 có một integration test trên MySQL thật.
2. **Giảm đúng bằng mức sàn.** Kỳ vọng: thành công, `GrantedBytes == UsedBytes` ở phần lá; chủ quota rơi vào trạng thái khoá theo tổng như hiện tại (không lỗi). Test ở Task 4.
3. **Provider chưa có `TotalCapacityBytes` (= 0).** Kỳ vọng: khoảng chừa tính trên 15 GiB mặc định → 1.5 GiB. Test ở Task 1.
4. **Chính sách khoảng chừa không hợp lệ** (phần trăm âm hoặc > 100, trần âm). Kỳ vọng: 400 với thông báo tiếng Việt, DB không đổi. Test ở Task 3.
5. **Client cho qua nhưng server chặn** (frontend làm tròn GB của `usedSpaceGB` thấp hơn dung lượng thật). Kỳ vọng: modal hiện đúng câu lỗi của server, không phải câu chung chung. Test ở Task 7.

---

### Task 1: Chính sách khoảng chừa trên provider và công thức "còn cấp được"

**Files:**
- Modify: `src/CleanArchCqrs.Domain/Entities/StorageProvider.cs`
- Modify: `src/CleanArchCqrs.Infrastructure/Persistence/Configurations/StorageProviderConfiguration.cs`
- Modify: `src/CleanArchCqrs.Application/Features/Quota/Allocation/ProviderCapacity.cs`
- Create: migration `AddProviderHeadroomPolicy` trong `src/CleanArchCqrs.Infrastructure/Migrations/`
- Test: `tests/CleanArchCqrs.Tests/Quota/Allocation/ProviderCapacityTests.cs`

**Interfaces:**
- Produces:
  - `StorageProvider.HeadroomPercent : int?` và `StorageProvider.HeadroomCapBytes : long?` (null = dùng mặc định hệ thống).
  - `ProviderCapacity.DefaultHeadroomPercent = 10`, `ProviderCapacity.DefaultHeadroomCapBytes = 20L * 1024 * 1024 * 1024`.
  - `ProviderCapacity.HeadroomBytes(StorageProvider provider) : long`.
  - `ProviderCapacity.AvailableForGrant(provider, grantedToTenants)` giữ chữ ký, trừ thêm `HeadroomBytes(provider)`.

- [ ] **Step 1: Viết test hỏng**

Trong `ProviderCapacityTests`, thêm:

```csharp
[Theory]
[InlineData(15L, 1536L)]      // 15 GiB → chừa 1.5 GiB (đơn vị MiB)
[InlineData(100L, 10240L)]    // 100 GiB → 10 GiB
[InlineData(2048L, 20480L)]   // 2 TiB → trần 20 GiB
public void HeadroomBytes_DefaultPolicy_IsMinOfTenPercentAndTwentyGiB(long totalGiB, long expectedMiB)
{
    var p = new StorageProvider { Id = Guid.NewGuid(), Name = "P", TotalCapacityBytes = totalGiB * GB, ConfigEncrypted = "" };
    ProviderCapacity.HeadroomBytes(p).Should().Be(expectedMiB * 1024 * 1024);
}

[Fact]
public void HeadroomBytes_UnknownCapacity_UsesFifteenGiBDefault()
    // TotalCapacityBytes = 0 → 1.5 GiB

[Fact]
public void HeadroomBytes_PerProviderPolicyOverridesDefault()
    // TotalCapacityBytes = 100 GiB, HeadroomPercent = 5, HeadroomCapBytes = 2 GiB → 2 GiB
    // HeadroomPercent = 5, HeadroomCapBytes = null → min(5 GiB, 20 GiB) = 5 GiB

[Fact]
public void AvailableForGrant_15GiBDrive_Is13Point5GiB()
    // TotalCapacityBytes = 15 GiB, External = 0, granted = 0 → 13.5 GiB
```

Sửa hai test cũ theo công thức mới (spec A.6 thay D.1 của spec 10-31), không đổi ý nghĩa:
- `AvailableForGrant_500Total_10External_Is490_ThenZeroAfterGranting490` → đổi tên thành `..._Is470_ThenZeroAfterGranting470`, kỳ vọng `470 * GB` rồi `0` sau khi cấp `470 * GB`.
- `AvailableForGrant_DoesNotCountSystemUsage` → kỳ vọng `230 * GB` (500 − 50 − 200 − 20).
- `GrantTenant_MoreThanRealAvailable_Rejected`: giữ 491 GiB bị từ chối, thêm khẳng định 471 GiB bị từ chối và 470 GiB thành công.

- [ ] **Step 2: Chạy test, xác nhận hỏng**

Run: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~ProviderCapacityTests"`
Expected: FAIL — `HeadroomBytes` chưa tồn tại (lỗi biên dịch).

- [ ] **Step 3: Cài đặt**

- Thêm hai property vào `StorageProvider`.
- `HeadroomBytes`: `percent = provider.HeadroomPercent ?? DefaultHeadroomPercent`, `capBytes = provider.HeadroomCapBytes ?? DefaultHeadroomCapBytes`, trả `Math.Min(cap * percent / 100, capBytes)`.
- `AvailableForGrant` trừ thêm `HeadroomBytes(provider)` trong biểu thức `Math.Max(0, …)` đang có. Cập nhật XML doc của hàm theo công thức mới.
- `RealFreeBytes` **không** trừ khoảng chừa (spec A.6: chỉ chặn ở bước cấp).

- [ ] **Step 4: Chạy lại test**

Run: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~Quota|FullyQualifiedName~StorageMigration|FullyQualifiedName~SystemAdmin"`
Expected: PASS. Test nào khác hỏng chỉ vì fixture cấp sát dung lượng thật (ví dụ cấp 20 GiB trên provider 20 GiB) thì **tăng `TotalCapacityBytes` của fixture**, không sửa assertion.

- [ ] **Step 5: Tạo migration**

Đọc mật khẩu theo `scripts/dev/README.md` (dòng gán `$env:CLOUD_DMS_MIGRATION_CONNECTION`), rồi:

Run: `dotnet ef migrations add AddProviderHeadroomPolicy --project src/CleanArchCqrs.Infrastructure --startup-project src/CleanArchCqrs.API`
Expected: migration chỉ thêm hai cột nullable `HeadroomPercent` (int) và `HeadroomCapBytes` (bigint) vào `StorageProviders`. Không áp migration vào DB.

- [ ] **Step 6: Commit**

```bash
git add src/CleanArchCqrs.Domain/Entities/StorageProvider.cs src/CleanArchCqrs.Infrastructure/Persistence/Configurations/StorageProviderConfiguration.cs src/CleanArchCqrs.Application/Features/Quota/Allocation/ProviderCapacity.cs src/CleanArchCqrs.Infrastructure/Migrations tests/CleanArchCqrs.Tests
git commit -m "feat(quota): khoang chua tren provider khi cap quota cho tenant"
```

---

### Task 2: Cảnh báo "khoảng chừa bị lấn"

**Files:**
- Modify: `src/CleanArchCqrs.Domain/Enums/LockNoticeReason.cs`
- Modify: `src/CleanArchCqrs.Application/Features/SystemAdmin/Services/StorageProviderAlertMonitor.cs`
- Modify: `src/CleanArchCqrs.Application/Features/Quota/Locking/QuotaLockMessageBuilder.cs`
- Test: `tests/CleanArchCqrs.Tests/SystemAdmin/StorageProviderAlertMonitorTests.cs`

**Interfaces:**
- Consumes: `ProviderCapacity.HeadroomBytes` (Task 1).
- Produces:
  - `LockNoticeReason.ProviderHeadroomLow = 4`.
  - `QuotaLockMessageBuilder.ProviderHeadroomLow(string providerName, long realFreeBytes, long promisedUnusedBytes, long headroomBytes) : (string Title, string Content)`.

- [ ] **Step 1: Viết test hỏng**

Dùng cách dựng fixture như các test hiện có trong `StorageProviderAlertMonitorTests` (provider + allocation cấp Tenant + notifier giả ghi lại lời gọi):

```csharp
[Fact]
public async Task Reevaluate_RealFreeMinusPromisedBelowHeadroom_NotifiesHeadroomLowOnce()
    // Provider 100 GiB (chừa 10 GiB), Tenant granted 90 GiB used 0, External 5 GiB
    // → realFree 95, promisedUnused 90, dư 5 < 10 → một notice ProviderHeadroomLow, notifier gọi 1 lần.
    // Gọi ReevaluateAsync lần hai → notifier không gọi thêm.
    // Không có notice ProviderShort.

[Fact]
public async Task Reevaluate_HeadroomRecovered_RemovesNoticeAndNotifiesRecovered()
    // Sau test trên, giảm External về 0 → notice bị xoá, notifier gọi ProviderRecovered.

[Fact]
public async Task Reevaluate_OverPromised_OnlyProviderShort()
    // External 15 GiB → realFree 85 < promisedUnused 90 → chỉ ProviderShort, không ProviderHeadroomLow.
```

- [ ] **Step 2: Chạy test, xác nhận hỏng**

Run: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~StorageProviderAlertMonitorTests"`
Expected: FAIL — `ProviderHeadroomLow` chưa tồn tại.

- [ ] **Step 3: Cài đặt**

- Trong `ReevaluateAsync`, sau khối Short check, thêm khối HeadroomLow theo đúng mẫu tạo/xoá notice và gửi thông báo của khối Short:
  - `isHeadroomLow = !isShort && realFree - promisedUnused < ProviderCapacity.HeadroomBytes(provider)`.
- Nội dung tiếng Việt:
  - Tiêu đề: `Khoảng chừa của kho {providerName} đang bị lấn`.
  - Nội dung: còn trống thật `{realFree}`, đã cấp chưa dùng `{promisedUnused}`, khoảng chừa `{headroom}`; nguyên nhân thường do tài khoản bị dùng ngoài hệ thống. Định dạng byte bằng `ByteFormatter.FormatBytes`.

- [ ] **Step 4: Chạy lại test**

Run: lệnh ở Step 2.
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/CleanArchCqrs.Domain/Enums/LockNoticeReason.cs src/CleanArchCqrs.Application/Features/SystemAdmin/Services/StorageProviderAlertMonitor.cs src/CleanArchCqrs.Application/Features/Quota/Locking/QuotaLockMessageBuilder.cs tests/CleanArchCqrs.Tests/SystemAdmin/StorageProviderAlertMonitorTests.cs
git commit -m "feat(provider): canh bao khi khoang chua bi lan"
```

---

### Task 3: SystemAdmin chỉnh khoảng chừa của từng provider

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/UpdateStorageProviderHeadroom/UpdateStorageProviderHeadroomCommand.cs` (record + handler + validator trong cùng thư mục, theo mẫu các command SystemAdmin khác)
- Modify: `src/CleanArchCqrs.Application/Features/SystemAdmin/DTOs/StorageProviderDto.cs`
- Modify: `src/CleanArchCqrs.Application/Features/SystemAdmin/Queries/GetStorageProviders/GetStorageProvidersQuery.cs`
- Modify: `src/CleanArchCqrs.API/Controllers/Admin/StorageProvidersController.cs`
- Test: `tests/CleanArchCqrs.Tests/SystemAdmin/UpdateStorageProviderHeadroomTests.cs`

**Interfaces:**
- Consumes: `ProviderCapacity.HeadroomBytes`, `IStorageProviderAlertMonitor.ReevaluateAsync(Guid, CancellationToken)`.
- Produces:
  - `record UpdateStorageProviderHeadroomCommand(Guid ProviderId, int? HeadroomPercent, long? HeadroomCapBytes) : IRequest<StorageProviderHeadroomDto?>` (null = không tìm thấy provider).
  - `record StorageProviderHeadroomDto(Guid ProviderId, int? HeadroomPercent, long? HeadroomCapBytes, long HeadroomBytes, long AvailableToGrantBytes)`.
  - `StorageProviderDto` thêm `int? HeadroomPercent`, `long? HeadroomCapBytes`, `long HeadroomBytes`.
  - `PUT /api/admin/storage-providers/{id:guid}/headroom`, body `{ headroomPercent: number|null, headroomCapBytes: number|null }`; 200 trả `StorageProviderHeadroomDto`, 404 khi không có provider, 400 khi không hợp lệ. Kế thừa `[Authorize(Policy = "system.manage")]` của controller.

- [ ] **Step 1: Viết test hỏng**

```csharp
[Fact] public async Task Update_SetsPolicy_ReturnsEffectiveHeadroomAndAvailable()
    // Provider 100 GiB, granted 0 → set (5, null) → HeadroomBytes = 5 GiB, AvailableToGrantBytes = 95 GiB; DB lưu 5/null.
[Fact] public async Task Update_NullsRestoreSystemDefault()
    // set (null, null) → HeadroomBytes = 10 GiB.
[Fact] public async Task Update_BelowAlreadyGranted_DoesNotReduceGrants_AvailableIsZero()
    // Provider 100 GiB, granted 95 GiB, set (10, null) → không allocation nào đổi; AvailableToGrantBytes = 0; alert monitor được gọi đúng 1 lần với ProviderId.
[Theory]
[InlineData(-1, null)] [InlineData(101, null)] [InlineData(null, -1L)]
public void Validator_RejectsInvalidPolicy(int? percent, long? cap)
    // Lỗi tiếng Việt: "Tỉ lệ khoảng chừa phải từ 0 đến 100." / "Trần khoảng chừa không được là số âm."
[Fact] public async Task Update_UnknownProvider_ReturnsNull()
```

- [ ] **Step 2: Chạy test, xác nhận hỏng**

Run: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~UpdateStorageProviderHeadroomTests"`
Expected: FAIL — command chưa tồn tại.

- [ ] **Step 3: Cài đặt**

- Handler: tìm provider (null → trả null), gán hai trường, `SaveChangesAsync`, gọi `ReevaluateAsync(providerId)` best-effort (bắt lỗi, ghi log như `ReduceTenantStorageQuotaCommandHandler`), tính `grantedToTenants` như `GetStorageProviderAvailableQuotaQuery`, trả DTO.
- `GetStorageProvidersQuery` map thêm ba trường mới.
- Controller: action `UpdateHeadroom(Guid id, [FromBody] UpdateStorageProviderHeadroomRequest request)`, null → `NotFound(new { message = $"Không tìm thấy Cloud Provider với ID {id}" })` như các action cạnh nó.
- Tài liệu: thêm vào `docs/01_ROLE_SYSTEM_ADMIN.md` một mục ngắn "Khoảng chừa của kho lưu trữ": công thức, mặc định 10% / 20 GB, cách chỉnh, và quy tắc vận hành **tài khoản Drive kết nối vào hệ thống chỉ dành riêng cho hệ thống** (spec A.7).

- [ ] **Step 4: Chạy lại test và guardrail**

Run: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~UpdateStorageProviderHeadroomTests"`
Run: `dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --filter "FullyQualifiedName~EndpointAuthorizationCoverageTests|FullyQualifiedName~LayerDependencyTests"`
Expected: PASS cả hai.

- [ ] **Step 5: Commit**

```bash
git add src/CleanArchCqrs.Application/Features/SystemAdmin src/CleanArchCqrs.API/Controllers/Admin/StorageProvidersController.cs tests/CleanArchCqrs.Tests/SystemAdmin/UpdateStorageProviderHeadroomTests.cs docs/01_ROLE_SYSTEM_ADMIN.md
git commit -m "feat(provider): systemadmin chinh khoang chua tung provider"
```

---

### Task 4: Giảm quota chỉ cắt phần còn trống, chặn dưới mức sàn

**Files:**
- Modify: `src/CleanArchCqrs.Application/Features/Quota/Allocation/QuotaAllocationService.cs` (`ReduceAsync`)
- Modify: `src/CleanArchCqrs.Application/Features/Quota/Allocation/IQuotaAllocationService.cs`
- Modify: `src/CleanArchCqrs.Application/Features/Quota/QuotaMessages.cs`
- Modify: `src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/AllocateUserStorageQuota/AllocateUserStorageQuotaCommandHandler.cs`
- Test: `tests/CleanArchCqrs.Tests/Quota/Allocation/QuotaAllocationServiceTests.cs`
- Test: `tests/CleanArchCqrs.Tests/DepartmentAdmin/` (file test hiện có của `AllocateUserStorageQuotaCommandHandler`, hoặc tạo `AllocateUserQuotaFloorTests.cs`)
- Test: `tests/CloudDms.IntegrationTests/Quota/ReduceQuotaConcurrencyIntegrationTests.cs`

**Interfaces:**
- Produces:
  - `IQuotaAllocationService.GetReducibleBytesAsync(QuotaOwnerKind kind, Guid ownerId, CancellationToken ct) : Task<long>` = Σ phần còn trống của các phần của chủ đó.
  - `QuotaMessages.ReduceBelowFloor(QuotaOwnerKind kind, long floorBytes) : string` = `$"Không thể giảm hạn mức xuống mức này vì dung lượng đang dùng hoặc đã chia xuống cấp dưới là {FormatBytes(floorBytes)}. Mức thấp nhất có thể đặt là {FormatBytes(floorBytes)}."`, nối thêm theo `kind`:
    - `Department` → `" Hãy giảm hạn mức của nhân viên hoặc Kho chung trước."`
    - `Tenant` → `" Hãy giảm hạn mức của các phòng ban trước."`
    - `User`, `DepartmentShared` → không nối thêm.
  - `ReduceAsync` ném `BusinessRuleException(QuotaMessages.ReduceBelowFloor(kind, oldTotal − reducible))` khi `bytes > reducible`.

- [ ] **Step 1: Đổi 4 test cũ theo quy tắc mới (spec A.8–A.9 thay 2.1 spec 10-31)**

Giữ fixture và tên ý nghĩa, đổi kỳ vọng từ "được phép" sang "bị chặn, không phần nào đổi":
- `SetTotal_BelowUsed_IsAllowed` → `SetTotal_BelowUsed_IsRejectedWithFloorMessage`.
- `SetTotal_DepartmentBelowAllocatedToUsers_IsAllowed_NoCascade` → `SetTotal_DepartmentBelowAllocatedToUsers_IsRejected`.
- `Reduce_UserBelowUsed_GrantedBelowUsed_ParentAllocatedDecreases` → `Reduce_UserBelowUsed_IsRejected_NothingChanges`.
- `Reduce_TenantBelowAllocatedToDepartments_IsAllowed` → `Reduce_TenantBelowAllocatedToDepartments_IsRejected`.

Mỗi test khẳng định: `BusinessRuleException` có message bằng `QuotaMessages.ReduceBelowFloor(<kind của chủ quota>, <mức sàn của fixture>)`; mọi `GrantedBytes`/`AllocatedToChildrenBytes` và con số tổng giữ nguyên. Test phòng ban khẳng định thêm message kết thúc bằng `"Hãy giảm hạn mức của nhân viên hoặc Kho chung trước."`, test Tenant kết thúc bằng `"Hãy giảm hạn mức của các phòng ban trước."`.

- [ ] **Step 2: Viết test mới**

```csharp
[Fact]
public async Task SetTotal_UserOnTwoDrives_CutsOnlyFreeSpace()
    // User: Google granted 1 GiB used 1 GiB, OneDrive granted 1 GiB used 0.3 GiB (dùng 307 MiB cho số nguyên).
    // SetTotalAsync(User, 1 GiB + 307 MiB) → thành công.
    // Google: Granted 1 GiB không đổi. OneDrive: Granted == 307 MiB. Không phần nào Granted < Used.
    // Phần Department cha trên OneDrive: AllocatedToChildrenBytes giảm đúng 1 GiB − 307 MiB.

[Fact]
public async Task SetTotal_UserBelowFloorByOneByte_Rejected()
    // Cùng fixture, SetTotalAsync(User, 1 GiB + 307 MiB − 1) → BusinessRuleException, message ReduceBelowFloor(QuotaOwnerKind.User, 1 GiB + 307 MiB).

[Fact]
public async Task SetTotal_ExactlyToUsed_SucceedsAndLeafGrantedEqualsUsed()   // Review Focus 2

[Fact]
public async Task Reduce_ParentFree_UsesMaxOfUsedAndAllocatedToChildren()
    // Phần Department: Granted 10 GiB, AllocatedToChildren 4 GiB, Used 3 GiB (đã gồm của con) → reducible 6 GiB, không phải 3 GiB.

[Fact]
public async Task GetReducibleBytes_SumsFreeAcrossParts()
```

Test handler:

```csharp
[Fact]
public async Task AllocateUser_BelowFloor_ReturnsFailureWithFloorMessage()
    // result.IsSuccess == false; result.Errors.Single() == QuotaMessages.ReduceBelowFloor(QuotaOwnerKind.User, floor)
    // (không phải "Đã xảy ra lỗi trong quá trình điều phối hạn mức lưu trữ...")
```

- [ ] **Step 3: Chạy test, xác nhận hỏng**

Run: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~QuotaAllocationServiceTests|FullyQualifiedName~AllocateUser"`
Expected: FAIL ở các test vừa đổi và test mới.

- [ ] **Step 4: Cài đặt**

- `ReduceAsync`: `AllocationCandidate.AvailableBytes = Math.Max(0, a.GrantedBytes - Math.Max(a.UsedBytes, a.AllocatedToChildrenBytes))`. Trước khi gọi `PlanReduce`, nếu `bytes > Σ AvailableBytes` thì ném `ReduceBelowFloor(oldTotal - Σ AvailableBytes)`. Phần còn lại (trừ `GrantedBytes`, trừ `AllocatedToChildrenBytes` của cha, `SyncAggregateAsync`) giữ nguyên. Sửa comment dòng "giảm được xuống dưới mức đã dùng hoặc đã chia" cho đúng quy tắc mới.
- `GetReducibleBytesAsync`: cùng công thức, chỉ đọc.
- `AllocateUserStorageQuotaCommandHandler`: thêm `catch (BusinessRuleException ex)` **trước** `catch (Exception ex)`, rollback + `ChangeTracker.Clear()` như nhánh kia, trả `Result<UserStorageQuotaDto>.Failure(ex.Message)`. Hai handler phòng ban và Kho chung đã trả message gốc — không sửa. `ReduceTenantStorageQuotaCommand` ném lên middleware, middleware đã trả message gốc của `BusinessRuleException` — không sửa.

- [ ] **Step 5: Chạy lại test**

Run: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~Quota|FullyQualifiedName~DepartmentAdmin|FullyQualifiedName~TenantAdmin|FullyQualifiedName~Offboard"`
Expected: PASS. Test nào khác hỏng vì giả định giảm được dưới mức đã dùng thì báo lại trong review — không tự đổi kỳ vọng ngoài 4 test ở Step 1.

- [ ] **Step 6: Integration test đồng thời (Review Focus 1)**

Theo fixture trong `tests/CloudDms.IntegrationTests/Support/` và mẫu `QuotaGrantExpiryWorkerIntegrationTests`:

```csharp
[Fact]
public async Task ConcurrentReduceAndUpload_NeverLeavesGrantedBelowUsed()
    // Phần lá User: Granted 1 GiB, Used 0. Chạy song song:
    //   (a) transaction Serializable: SetTotalAsync(User, 512 MiB) + SaveChanges + Commit
    //   (b) UploadQuota.ReserveAllocationAsync(leafId, 768 MiB)
    // Sau cả hai (bắt mọi exception từng bên): đọc lại → Granted >= Used, và đúng một bên thất bại.
```

Run: `dotnet test tests/CloudDms.IntegrationTests/CloudDms.IntegrationTests.csproj --filter "FullyQualifiedName~ReduceQuotaConcurrencyIntegrationTests"` (cần MySQL dev đang chạy)
Expected: PASS. Nếu MySQL không chạy được, ghi rõ trong báo cáo task là chưa kiểm chứng.

- [ ] **Step 7: Commit**

```bash
git add src/CleanArchCqrs.Application/Features/Quota src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/AllocateUserStorageQuota tests/CleanArchCqrs.Tests tests/CloudDms.IntegrationTests/Quota/ReduceQuotaConcurrencyIntegrationTests.cs
git commit -m "fix(quota): giam quota chi cat phan con trong, chan duoi muc san"
```

---

### Task 5: Quota tạm hết hạn — thu hồi phần cắt được, gia hạn phần còn lại

**Files:**
- Modify: `src/CleanArchCqrs.Infrastructure/Workers/QuotaGrantExpiryWorker.cs`
- Modify: `src/CleanArchCqrs.Application/Features/Quota/QuotaRequestConstants.cs`
- Test: `tests/CleanArchCqrs.Tests/Quota/Allocation/QuotaAllocationFlowTests.cs`
- Test: `tests/CloudDms.IntegrationTests/Quota/QuotaGrantExpiryWorkerIntegrationTests.cs`

**Interfaces:**
- Consumes: `IQuotaAllocationService.GetReducibleBytesAsync` (Task 4), `IQuotaApproverRouting.ResolvePrimaryApproverIdAsync(User requester, CancellationToken)`, `ISystemNotifier.NotifyAsync(...)`.
- Produces:
  - `QuotaRequestConstants.ExpiredGrantExtension = TimeSpan.FromDays(7)`.
  - `QuotaGrantExpiryWorker.SplitExpiry(long grantedBytes, long currentTotal, long reducibleBytes) : (long Reduce, long Extend)` (public static), thay chỗ dùng `ComputeClampedReduction` trong worker. Giữ `ComputeClampedReduction` vì test hiện có dùng nó.

- [ ] **Step 1: Viết test hỏng**

```csharp
[Theory]
[InlineData(10, 100, 4, 4, 6)]    // chỉ cắt được 4 → gia hạn 6
[InlineData(10, 100, 50, 10, 0)]  // cắt đủ
[InlineData(10, 5, 5, 5, 0)]      // admin đã giảm tay xuống dưới grant → kẹp như cũ, không gia hạn
[InlineData(10, 100, 0, 0, 10)]   // không cắt được gì → gia hạn toàn bộ
public void SplitExpiry_ReducesWhatIsFreeAndExtendsRest(long granted, long total, long reducible, long expReduce, long expExtend)
```

Integration (MySQL), theo fixture hiện có của `QuotaGrantExpiryWorkerIntegrationTests`:

```csharp
[Fact]
public async Task ExpiredGrant_PartlyUsed_ReducesFreePart_CreatesExtensionGrant_NotifiesApprover()
    // User quota 3 GiB gồm grant tạm 2 GiB, đã dùng 2 GiB → reducible 1 GiB.
    // Sau ProcessExpiredGrantsAsync: tổng quota user = 2 GiB; grant cũ Expired;
    // có đúng một QuotaGrant Active mới: GrantedBytes 1 GiB, cùng QuotaRequestId/AccountId/TargetKind/TargetEntityId,
    // ExpiresAt ≈ now + 7 ngày; DepartmentAdmin (approver) có 1 Notification.
    // Chạy ProcessExpiredGrantsAsync lần hai ngay → không tạo thêm grant, không thông báo thêm.
```

- [ ] **Step 2: Chạy test, xác nhận hỏng**

Run: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~SplitExpiry"`
Expected: FAIL — `SplitExpiry` chưa tồn tại.

- [ ] **Step 3: Cài đặt**

- `SplitExpiry`: `clamped = Math.Min(grantedBytes, currentTotal)`; `reduce = Math.Min(clamped, reducibleBytes)`; `extend = clamped - reduce`.
- Trong transaction của `ProcessOneGrantAsync`: lấy `reducible` bằng `GetReducibleBytesAsync`, chỉ gọi `ReduceAsync(reduce)` khi `reduce > 0`; khi `extend > 0` thêm một `QuotaGrant` mới như mô tả ở test, và ghi `QuotaHistory` với `Note = $"Thu hồi quota tạm thời hết hạn: {reduce} byte; gia hạn {extend} byte thêm 7 ngày vì đang được sử dụng."`.
- Thêm `long ExtendedBytes` vào `ExpiredGrantInfo`. Sau commit, khi `ExtendedBytes > 0`: resolve approver bằng `IQuotaApproverRouting.ResolvePrimaryApproverIdAsync(requester)`, gửi qua `ISystemNotifier` với `NotificationType.QuotaRequest`:
  - Tiêu đề: `Gia hạn hạn mức tạm thời của {requester.FullName}`.
  - Nội dung: hạn mức tạm thời `{granted}` đã hết hạn nhưng chỉ thu hồi được `{reduce}` vì phần còn lại đang được sử dụng; hệ thống đã gia hạn `{extend}` thêm 7 ngày; hãy yêu cầu người dùng giải phóng dung lượng hoặc giữ nguyên hạn mức.
- Thông báo hết hạn cho requester giữ nguyên như hiện tại.

- [ ] **Step 4: Chạy lại test**

Run: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~QuotaAllocationFlowTests|FullyQualifiedName~QuotaGrantExpiry"`
Run: `dotnet test tests/CloudDms.IntegrationTests/CloudDms.IntegrationTests.csproj --filter "FullyQualifiedName~QuotaGrantExpiryWorkerIntegrationTests"` (cần MySQL dev)
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/CleanArchCqrs.Infrastructure/Workers/QuotaGrantExpiryWorker.cs src/CleanArchCqrs.Application/Features/Quota/QuotaRequestConstants.cs tests/CleanArchCqrs.Tests tests/CloudDms.IntegrationTests/Quota/QuotaGrantExpiryWorkerIntegrationTests.cs
git commit -m "fix(quota): quota tam het han chi thu hoi phan trong, gia han phan dang dung"
```

---

### Task 6: API "Yêu cầu giải phóng dung lượng"

**Files:**
- Create: `src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/RequestFreeUpSpace/RequestFreeUpSpaceCommand.cs` (record + handler)
- Modify: `src/CleanArchCqrs.API/Controllers/Department/DepartmentQuotasController.cs`
- Test: `tests/CleanArchCqrs.Tests/DepartmentAdmin/RequestFreeUpSpaceTests.cs`

**Interfaces:**
- Consumes: `ISystemNotifier.NotifyAsync(...)`, `ICurrentUserService`.
- Produces:
  - `record RequestFreeUpSpaceCommand(Guid DepartmentId, Guid UserId) : IRequest<Result>`.
  - `POST /api/department/{departmentId:guid}/quota/users/{userId:guid}/request-free-space`, `[Authorize(Policy = "storage.manage")]`, trả `HandleResult(result)`.

- [ ] **Step 1: Viết test hỏng**

```csharp
[Fact] public async Task Request_SendsOneNotificationToUser_ListingTop10LargestChargedFiles()
    // User có 12 FileEntry tính quota (QuotaAllocationId thuộc phần User của họ, QuotaReleasedAt == null),
    // 1 trong số đó IsDeleted (thùng rác), 1 file khác đã QuotaReleasedAt != null.
    // → notifier nhận đúng 1 lời gọi, recipients == [user], NotificationType.General,
    //   title == "Yêu cầu giải phóng dung lượng",
    //   content liệt kê đúng 10 file lớn nhất theo SizeBytes giảm dần, file trong thùng rác có hậu tố " (trong thùng rác)",
    //   không có file đã QuotaReleasedAt, có câu "Tệp trong thùng rác vẫn được tính".
[Fact] public async Task Request_DepartmentAdminOfOtherDepartment_Fails()
    // Result.Failure("Bạn không có quyền quản lý hạn mức của phòng ban khác."), notifier không được gọi.
[Fact] public async Task Request_UserNotInDepartment_Fails()
    // Result.Failure("Người dùng không thuộc phòng ban được chỉ định.")
```

- [ ] **Step 2: Chạy test, xác nhận hỏng**

Run: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~RequestFreeUpSpaceTests"`
Expected: FAIL — command chưa tồn tại.

- [ ] **Step 3: Cài đặt**

- Kiểm tra phạm vi người gọi bằng **đúng các nhánh và câu thông báo** của `AllocateUserStorageQuotaCommandHandler` (DepartmentAdmin cùng phòng, TenantAdmin cùng tenant, SystemAdmin).
- Lấy file: `FileEntries` có `QuotaAllocationId` thuộc các `QuotaAllocation` (`OwnerKind == User`, `OwnerId == userId`) và `QuotaReleasedAt == null`, sắp `SizeBytes` giảm dần, lấy 10.
- Nội dung thông báo: người gửi (`FullName` của người gọi), đang dùng / hạn mức (`UserStorageQuota`), danh sách file dạng `• {Name} ({FormatBytes(SizeBytes)})`, và câu `Tệp trong thùng rác vẫn được tính, hãy dọn thùng rác sau khi xoá.` Gửi một lần cho user qua `ISystemNotifier` (in-app + email best-effort).
- Controller: thêm action cạnh `AllocateUserQuota`.

- [ ] **Step 4: Chạy lại test và guardrail**

Run: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~RequestFreeUpSpaceTests"`
Run: `dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --filter "FullyQualifiedName~EndpointAuthorizationCoverageTests"`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/CleanArchCqrs.Application/Features/DepartmentAdmin/Commands/RequestFreeUpSpace src/CleanArchCqrs.API/Controllers/Department/DepartmentQuotasController.cs tests/CleanArchCqrs.Tests/DepartmentAdmin/RequestFreeUpSpaceTests.cs
git commit -m "feat(quota): truong phong yeu cau nhan vien giai phong dung luong"
```

---

### Task 7: Frontend Trưởng phòng — hiện đúng lỗi của server, nút "Yêu cầu giải phóng dung lượng"

Repo: `Cloud-DMS-FE`, branch `fix/file-upload`.

**Files:**
- Modify: `src/api/endpoints.ts` (nhóm `DEPARTMENT`)
- Modify: `src/features/department-admin/api/departmentApi.ts`
- Modify: `src/features/department-admin/components/EditQuotaModal.tsx`
- Modify: `src/features/department-admin/DepartmentAdminPortal.tsx` (`handleSaveMemberQuota`)
- Modify: `src/features/department-admin/views/DepartmentQuotaView.tsx` (catch của `handleSave`)
- Test: `src/features/department-admin/components/EditQuotaModal.test.tsx`

**Interfaces:**
- Consumes: endpoint Task 6.
- Produces:
  - `API_ENDPOINTS.DEPARTMENT.REQUEST_FREE_SPACE(deptId: string, userId: string)` = `` `/department/${deptId}/quota/users/${userId}/request-free-space` ``.
  - `departmentApi.requestFreeUpSpace(departmentId: string, userId: string): Promise<void>`.
  - `EditQuotaModal` thêm prop `onRequestFreeSpace: (memberId: string) => Promise<void>`.

- [ ] **Step 1: Viết test hỏng**

```tsx
it('hiện đúng câu lỗi server khi onSave ném Error', async () => {
  // onSave reject new Error('Không thể giảm hạn mức xuống mức này ... Mức thấp nhất có thể đặt là 1,3 GB.')
  // submit → thấy đúng câu đó trong modal (không phải "Không thể cập nhật hạn mức. Vui lòng kiểm tra lại.")
});
it('khi hạn mức mới thấp hơn đã dùng thì hiện nút "Yêu cầu giải phóng dung lượng" và gọi onRequestFreeSpace(member.id)', async () => {
  // nhập quota < usedSpaceGB → nút xuất hiện; bấm → onRequestFreeSpace được gọi 1 lần với member.id;
  // sau khi resolve hiện "Đã gửi yêu cầu giải phóng dung lượng tới {member.name}." và nút bị vô hiệu hoá.
});
it('không hiện nút khi hạn mức mới ≥ đã dùng', ...);
```

- [ ] **Step 2: Chạy test, xác nhận hỏng**

Run: `npx vitest run src/features/department-admin/components/EditQuotaModal.test.tsx`
Expected: FAIL.

- [ ] **Step 3: Cài đặt**

- Lấy message lỗi theo thứ tự `err?.message || err?.response?.data?.detail || err?.response?.data?.message || <câu mặc định>`, áp cho cả `EditQuotaModal`, `DepartmentAdminPortal.handleSaveMemberQuota` và `DepartmentQuotaView.handleSave`. Lý do: interceptor 400 trong `src/api/axiosClient.ts` đã đổi `errors[]` thành `new Error(message)`, nên không còn `response`.
- Nút chỉ hiện khi `isLowerThanUsed`, nằm trong khối báo lỗi. Trong lúc gửi thì vô hiệu hoá nút. Gửi xong thì hiện câu xác nhận ở trên. Gửi lỗi thì hiện message lỗi.
- `DepartmentAdminPortal` truyền `onRequestFreeSpace={(id) => departmentApi.requestFreeUpSpace(departmentId, id)}`, lấy `departmentId` ở đúng nơi `DepartmentContext` đang dùng.

- [ ] **Step 4: Chạy lại test và lint**

Run: `npx vitest run src/features/department-admin/components/EditQuotaModal.test.tsx`
Run: `npm.cmd run lint`
Expected: PASS, 0 lỗi TypeScript.

- [ ] **Step 5: Commit** (không commit `dist/`)

```bash
git add src/api/endpoints.ts src/features/department-admin
git commit -m "feat(department): hien loi muc san va nut yeu cau giai phong dung luong"
```

---

### Task 8: Frontend SystemAdmin — xem và chỉnh khoảng chừa

Repo: `Cloud-DMS-FE`.

**Files:**
- Modify: `src/features/system-admin/types/systemAdmin.dto.ts` (type provider có `availableToGrantBytes`)
- Modify: `src/features/system-admin/api/systemAdminQueries.ts` (map provider khoảng dòng 240–265)
- Modify: `src/features/system-admin/api/systemAdminCommands.ts`
- Create: `src/features/system-admin/components/EditHeadroomModal.tsx`
- Modify: `src/features/system-admin/views/StorageProvidersView.tsx`
- Test: `src/features/system-admin/components/EditHeadroomModal.test.tsx`

**Interfaces:**
- Consumes: endpoint Task 3.
- Produces:
  - Type provider thêm `headroomPercent?: number | null`, `headroomCapBytes?: number | null`, `headroomBytes?: number`.
  - `updateStorageProviderHeadroomApi(id: string, payload: { headroomPercent: number | null; headroomCapBytes: number | null }): Promise<{ headroomBytes: number; availableToGrantBytes: number }>`.

- [ ] **Step 1: Viết test hỏng**

```tsx
it('để trống cả hai ô thì gửi null/null và hiện "Dùng mặc định hệ thống (10%, tối đa 20 GB)"', ...);
it('nhập 5% và trần 2 GB thì gửi { headroomPercent: 5, headroomCapBytes: 2 * 1024 ** 3 }', ...);
it('phần trăm > 100 thì chặn ở client với "Tỉ lệ khoảng chừa phải từ 0 đến 100." và không gọi API', ...);
it('API lỗi thì hiện message của Error', ...);
```

- [ ] **Step 2: Chạy test, xác nhận hỏng**

Run: `npx vitest run src/features/system-admin/components/EditHeadroomModal.test.tsx`
Expected: FAIL.

- [ ] **Step 3: Cài đặt**

- Modal theo kiểu `EditProviderModal`. Dùng `QuotaUnitInput` từ `@/components/common` cho ô trần, giống `EditQuotaModal`.
- Bảng provider trong `StorageProvidersView` thêm cột "Khoảng chừa" (`formatBytes(headroomBytes)`, kèm "(mặc định)" khi cả hai trường null) và một nút mở modal. Lưu xong thì tải lại danh sách provider, giống luồng sửa provider hiện có.

- [ ] **Step 4: Chạy lại test và lint**

Run: `npx vitest run src/features/system-admin/components/EditHeadroomModal.test.tsx`
Run: `npm.cmd run lint`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/features/system-admin
git commit -m "feat(system-admin): xem va chinh khoang chua cua provider"
```

---

### Task 9: Kiểm tra toàn bộ và kiểm thử tay

**Files:** không tạo mới.

- [ ] **Step 1: Toàn bộ test backend**

Run: `dotnet test dotnet-clean-architecture-cqrs-starter.sln`
Expected: không có test hỏng mới so với trước đợt 1. Ghi lại các test vốn đã hỏng từ trước (ví dụ những test nêu trong `docs/archive-transfers.md`) để tách bạch.

- [ ] **Step 2: Toàn bộ test frontend**

Run: `npm.cmd test` và `npm.cmd run lint` trong `Cloud-DMS-FE`
Expected: PASS.

- [ ] **Step 3: Kiểm thử tay qua https://localhost:8443** (stack bật bằng `scripts/dev/start.ps1`, đã áp migration `AddProviderHeadroomPolicy` cho DMS DB)

- SystemAdmin: provider 15 GiB hiện khoảng chừa 1.5 GiB, cấp Tenant 13.5 GiB được, 13.6 GiB bị chặn. Đổi chính sách 5% → con số "còn cấp được" đổi theo.
- Trưởng phòng: user đã dùng X, đặt hạn mức < X → thấy câu "Mức thấp nhất có thể đặt là …" và nút gửi yêu cầu; bấm → user thấy thông báo trong ngăn kéo thông báo.
- TenantAdmin: giảm phòng ban dưới tổng đã chia cho user → bị chặn với câu mức sàn.

Ghi rõ bước nào chưa chạy được.
