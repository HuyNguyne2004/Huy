# Edit Profile — Backend Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Người dùng tự sửa được thông tin profile, tự đổi mật khẩu, và bật được 2FA bằng ứng dụng authenticator; login chuyển thành hai bước khi 2FA đang bật.

**Architecture:** Thông tin hiển thị nằm ở DMS DB và sửa qua `PUT /api/me`. Mật khẩu và 2FA nằm ở Auth DB; DMS làm cổng xác thực JWT rồi gọi Auth qua đường đồng bộ mới trên `AuthIdentityClient` (mTLS). Login hai bước dùng `pendingToken` trong cookie HttpOnly, chung cho cả luồng mật khẩu và luồng Google.

**Tech Stack:** .NET 8, EF Core + MySQL, Redis (security), xUnit + in-memory SQLite, Kong DB-less.

**Spec:** `docs/superpowers/specs/2026-11-28-edit-profile-design.md`

**Phạm vi:** Plan này phủ §6.1 đến §6.7 và §7 của spec — toàn bộ backend hai service. **§8 (frontend) không nằm trong plan này**; nó thuộc một plan riêng trong repo `Cloud-DMS-FE`, theo đúng quy ước tách backend/frontend của dự án. Backend phải xong trước vì frontend cần contract thật của `PUT /api/me`, `GET /api/me/security`, phản hồi `202` và route redirect 2FA.

## Global Constraints

- Hai service **không ghi bảng của nhau**. Thông tin hiển thị → DMS DB; mật khẩu và 2FA → Auth DB.
- Không thao tác nào được set `AuthIdentity.PendingOperationId`. `AuthSessionService.CreateCoreAsync` ném `SecurityUnavailableException` khi cờ đó khác `null`, nên cờ mắc lại khiến người dùng không login được nữa.
- **Không sửa** `Security/Scripts/complete-login.lua` và `RedisLoginAttemptStore`. Hai chỗ đó có invariant hardcode (`count > 5`, `count != 5`, throw khi shape trả về lạ).
- **Không sửa** `Gateway/kong.yml.template`. `tests/CloudDms.UnitTests/Gateway/KongTemplateTests.cs` (5 test) phải giữ xanh suốt plan.
- Secret lấy qua `IOptions<T>` và user-secrets. Không hardcode, không ghi vào `appsettings`, không log.
- Redis lỗi thì **fail closed**. Không có đường fallback sang DB hay claim cũ.
- Auth API **không tự migrate**. Migration Auth DB chạy tay, connection string truyền tường minh (`--connection`; factory Auth hardcode port 3306 sai).
- Tài liệu và commit message tiếng Việt không dấu; identifier, path, CLI command giữ nguyên gốc.

## Phạm vi test đã đọc — kết quả kiểm duyệt

Toàn bộ 22 test case trong bán kính ảnh hưởng đã được đọc, không chỉ đếm. Kết quả thu hẹp rủi ro đáng kể so với dự đoán ban đầu:

### `tests/AuthService.UnitTests/LoginPolicyTests.cs` — 10 test

Chỉ **1** test tạo session thành công (`NormalizedLoginCreatesSessionAndKeysDoNotRevealEmail`, assert `_sessions.Created == 1`). Chín test còn lại đều assert `Created == 0` trên các nhánh thất bại, nên không chạm tới cổng 2FA.

Identity seed trong `SeedAsync()` không có bản ghi 2FA, nên test thành công đó **vẫn một bước và vẫn xanh**.

Thay đổi thật: `LoginCommandHandler` nhận thêm dependency, nên helper `Handler()` ở **dòng 48** phải cập nhật. Đó là **1 dòng**, không assertion nào đổi.

### `tests/AuthService.UnitTests/Google/GoogleBusinessRulesTests.cs` — 12 test

Năm test tạo token thành công: `Login_UnlinkedAccountWithMatchingVerifiedEmail_AutoLinks`, `Login_LinkedIssuerSub_Succeeds`, `Link_WhileLoggedIn_EmailMustMatch`, `Invitation_ViaGoogle_ActivatesAndMarksUsed`, `LockedPassword_GoogleStillWorks`. Bảy test còn lại là nhánh từ chối, không chạm cổng.

`LockedPassword_GoogleStillWorks` **vẫn đúng** sau thay đổi: lockout mật khẩu và lockout TOTP là hai bộ đếm riêng, nên Google vẫn chạy khi mật khẩu bị khoá.

`Callback_DoesNotPutTokenInRedirectUrl` (dòng 185) là chỗ tự nhiên để chặn `pendingToken` lọt vào URL redirect — Task 8 mở rộng chính test này.

### Phát hiện làm đổi thiết kế cổng 2FA

Cả hai file đều dùng `Sessions : IAuthSessionService` **giả** (`LoginPolicyTests` dòng 34-41, `GoogleBusinessRulesTests` dòng 322-326). Fake chỉ trả `SessionTokens` và đếm số lần gọi.

Hệ quả: cổng 2FA đặt trong `AuthSessionService.CreateCoreAsync` (lớp infra thật) thì **22 test đó vẫn xanh, nhưng cũng không test gì cổng cả**. Giữ nguyên thiết kế một lớp của spec §6.6 sẽ tạo cảm giác an toàn sai.

Nên cổng cần **hai lớp**, và plan này làm cả hai:

| Lớp | Nơi đặt | Vai trò | Task |
|---|---|---|---|
| Cổng nghiệp vụ | Handler (`LoginCommandHandler`, `CompleteGoogleLoginCommandHandler`) | Hỏi trạng thái 2FA **trước** khi gọi `CreateAsync`, rồi phát `pendingToken` và trả `202` hoặc redirect. Đây là đường chạy đúng | 7, 8 |
| Backstop cấu trúc | `AuthSessionService.CreateCoreAsync` | Ném exception nếu identity có 2FA đã xác nhận mà caller không truyền cờ đã thoả. Chặn đường nào quên lớp trên | 7 |

Backstop cần test riêng ở tầng infrastructure với SQLite in-memory, vì fake ở hai file trên không chạm tới nó.

### `tests/CloudDms.SecurityTests/Helpers/TestSessionInjector.cs` — không ảnh hưởng

Forge JWT bằng HMAC-SHA256 với secret hardcode, issuer `CleanArchCqrs`. Kiến trúc hiện tại dùng RS256 verify bằng PEM public key. Đây là tàn tích kiến trúc một-API cũ, không đi qua `AuthSessionService`, nên login hai bước không làm nó hỏng thêm — nhưng nó gần như chắc chắn đã hỏng từ trước. Dọn nó ngoài phạm vi plan này.

## Review Focus

Năm nhánh spec hàm ý nhưng không task nào test tự nhiên; mỗi dòng đã được gắn test vào task sở hữu code:

1. **Bộ đếm TOTP bị reset bằng cách làm lại bước một** — kẻ biết mật khẩu phát `pendingToken` mới nhiều lần phải vẫn cạn lượt thử. Test ở Task 6.
2. **`pendingToken` lọt vào URL redirect của Google** — phải nằm trong cookie, không trong query string. Test ở Task 8.
3. **Đường tạo session mới quên cổng 2FA** — backstop phải ném, không phát token. Test ở Task 7.
4. **Tài khoản không có `PasswordHash` gọi đổi mật khẩu** — phải trả mã lỗi riêng, không crash, không set hash. Test ở Task 3.
5. **Dùng lại mã TOTP vừa dùng trong cùng cửa sổ 30 giây** — phải bị từ chối dù mã còn hợp lệ về thời gian. Test ở Task 4.

---

## File Structure

| File | Trách nhiệm | Task |
|---|---|---|
| `src/CleanArchCqrs.Domain/Entities/User.cs` | Thêm 4 property hiển thị, mở rộng `UpdateProfile` | 1 |
| `src/CleanArchCqrs.Application/Users/Commands/UpdateMe/` | Command, handler, validator cho `PUT /api/me` | 1 |
| `src/CleanArchCqrs.Application/Users/Queries/GetMe/MeDto.cs` | Thêm `PhoneNumber` + 3 field | 1 |
| `src/CleanArchCqrs.API/Controllers/MeController.cs` | `PUT /api/me`, các endpoint mật khẩu và 2FA, endpoint trạng thái | 1, 3, 5 |
| `src/CleanArchCqrs.Infrastructure/Auth/AuthIdentityClient.cs` | Thêm đường gọi đồng bộ trả response body | 2 |
| `src/CloudDms.Auth.Domain/Entities/AuthTwoFactor.cs` | Entity 2FA | 4 |
| `src/CloudDms.Auth.Application/Features/TwoFactor/` | Enroll, confirm, disable, verify | 4 |
| `src/CloudDms.Auth.Application/Features/Password/` | Change password | 3 |
| `src/CloudDms.Auth.API/Controllers/InternalIdentitiesController.cs` | Endpoint internal mới cho mật khẩu và 2FA | 3, 4 |
| `src/CloudDms.Auth.Infrastructure/Security/RedisTotpAttemptStore.cs` + `Scripts/complete-totp.lua` | Bộ đếm TOTP riêng | 6 |
| `src/CloudDms.Auth.API/Security/PendingCookieWriter.cs` | Cookie `pendingToken`, mirror `RefreshCookieWriter` | 7 |
| `src/CloudDms.Auth.Application/Features/Login/LoginCommandHandler.cs` | Nhánh trả `202` khi 2FA bật | 7 |
| `src/CloudDms.Auth.Application/Features/Login/VerifyTwoFactorCommandHandler.cs` | Bước hai | 7 |
| `src/CloudDms.Auth.Infrastructure/Services/AuthSessionService.cs` | Backstop cổng 2FA trong `CreateCoreAsync` | 7 |
| `src/CloudDms.Auth.Application/Features/Google/CompleteGoogleLoginCommandHandler.cs` | Cổng 2FA trước mọi `CreateAsync` | 8 |

Tasks 1 độc lập hoàn toàn và ship được riêng. Tasks 2-9 là một chuỗi phụ thuộc.

---

## Task 1: Thông tin hiển thị và `PUT /api/me`

**Files:**
- Modify: `src/CleanArchCqrs.Domain/Entities/User.cs:16-18,52-58`
- Create: `src/CleanArchCqrs.Application/Users/Commands/UpdateMe/UpdateMeCommand.cs`
- Create: `src/CleanArchCqrs.Application/Users/Commands/UpdateMe/UpdateMeCommandHandler.cs`
- Create: `src/CleanArchCqrs.Application/Users/Commands/UpdateMe/UpdateMeCommandValidator.cs`
- Modify: `src/CleanArchCqrs.Application/Users/Queries/GetMe/MeDto.cs`
- Modify: `src/CleanArchCqrs.Application/Users/Queries/GetMe/GetMeQueryHandler.cs`
- Modify: `src/CleanArchCqrs.API/Controllers/MeController.cs`
- Create: migration DMS DB
- Test: `tests/CleanArchCqrs.Tests/Users/UpdateMeCommandHandlerTests.cs`

**Interfaces:**
- Consumes: `ICurrentUserService.UserId`, `IApplicationDbContext.Users`
- Produces: `UpdateMeCommand(string FirstName, string LastName, string? PhoneNumber, string? JobTitle, string? Location, string? Timezone) : IRequest<Result>`; `MeDto` thêm `string? PhoneNumber, string? JobTitle, string? Location, string? Timezone`

- [ ] **Step 1: Viết test thất bại**

```csharp
[Fact] public async Task UpdateMe_PersistsSixFields_AndIgnoresIdentityColumns()
// Seed user với TenantId, DepartmentId, IsActive=true, Email co san.
// Gui UpdateMeCommand voi 6 field moi.
// Assert: 6 field da luu; Email, IsActive, TenantId, DepartmentId KHONG doi.

[Fact] public async Task UpdateMe_DoesNotBumpAuthorizationVersion()
// Assert: AuthorizationVersion truoc va sau bang nhau.

[Fact] public async Task UpdateMe_TakesUserIdFromCurrentUserService_NotFromRequest()
// Seed hai user. ICurrentUserService tra user A. Assert chi user A doi.

[Theory] [InlineData("Asia/Not_A_Zone")] [InlineData("")]
public async Task UpdateMe_RejectsInvalidTimezone(string tz)

[Fact] public async Task UpdateMe_BlankPhoneNumber_StoredAsNull()
```

- [ ] **Step 2: Chạy test để xác nhận fail**

Run: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~UpdateMeCommandHandlerTests"`
Expected: FAIL — `UpdateMeCommand` chưa tồn tại

- [ ] **Step 3: Thêm 4 property vào `User` và mở rộng `UpdateProfile`**

Thêm `JobTitle`, `Location`, `Timezone` đều `string?`. Mở rộng `UpdateProfile(string firstName, string lastName, string? phoneNumber, string? jobTitle, string? location, string? timezone)` và vẫn set `UpdatedAt`.

- [ ] **Step 4: Viết `UpdateMeCommand`, handler, validator**

Handler lấy `UserId` từ `ICurrentUserService`, load user, gọi `UpdateProfile`, `SaveChangesAsync`. Không bump `AuthorizationVersion`.

Validator: `FirstName`/`LastName` bắt buộc, trim, `MaximumLength(100)`. `JobTitle`/`Location` `MaximumLength(100)`. `Timezone` phải tra được bằng `TimeZoneInfo.FindSystemTimeZoneById`. Cho phép `null` ở 3 field tùy chọn.

- [ ] **Step 5: Mở rộng `MeDto` và `GetMeQueryHandler`**

Thêm `PhoneNumber` và 3 field mới vào record và vào phép chiếu trong handler.

- [ ] **Step 6: Thêm `PUT /api/me` vào `MeController`**

Action có `[Authorize]` (controller đã có). Nhận `UpdateMeCommand` từ body, dispatch qua `Sender`. Request contract **không chứa** `Email`, `IsActive`, `TenantId`, `DepartmentId`, role.

- [ ] **Step 7: Tạo migration DMS DB**

Run: `dotnet ef migrations add AddUserProfileDisplayFields --project src/CleanArchCqrs.Infrastructure --startup-project src/CleanArchCqrs.API`
Ba cột nullable: `JobTitle varchar(100)`, `Location varchar(100)`, `Timezone varchar(64)`.

- [ ] **Step 8: Chạy test và guardrail**

Run: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~UpdateMeCommandHandlerTests"`
Expected: PASS

Run: `dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --filter "FullyQualifiedName~Architecture"`
Expected: PASS — endpoint mới có `[Authorize]` nên `AnonymousAllowlist` và `ExpectedAllowlistCount` không đổi

- [ ] **Step 9: Commit**

```bash
git add src/CleanArchCqrs.Domain/Entities/User.cs src/CleanArchCqrs.Application/Users src/CleanArchCqrs.API/Controllers/MeController.cs src/CleanArchCqrs.Infrastructure/Migrations tests/CleanArchCqrs.Tests/Users
git commit -m "feat: them PUT /api/me va 4 cot thong tin hien thi"
```

---

## Task 2: Đường gọi đồng bộ trên `AuthIdentityClient`

**Files:**
- Modify: `src/CleanArchCqrs.Infrastructure/Auth/AuthIdentityClient.cs:79-106`
- Test: `tests/CleanArchCqrs.Tests/Auth/AuthIdentitySyncClientTests.cs`

**Interfaces:**
- Produces: `Task<TResponse> CallAsync<TResponse>(string path, object body, CancellationToken ct)` trên `AuthIdentityClient` — đọc và deserialize response body, **không** nhận `operationId`, **không** gọi `IsAppliedAsync`.

- [ ] **Step 1: Viết test thất bại**

```csharp
[Fact] public async Task CallAsync_ReturnsDeserializedResponseBody()
// HttpMessageHandler gia tra 200 + JSON. Assert object tra ve dung field.

[Fact] public async Task CallAsync_DoesNotCallIsApplied_OnTransientFailure()
// Handler gia nem HttpRequestException. Assert nem ra ngoai, khong goi
// internal/identities/operations/*. Khac MutateAsync o diem nay.

[Theory] [InlineData(400)] [InlineData(409)] [InlineData(500)]
public async Task CallAsync_MapsErrorStatusToTypedException(int status)
```

- [ ] **Step 2: Chạy test để xác nhận fail**

Run: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~AuthIdentitySyncClientTests"`
Expected: FAIL — `CallAsync` chưa tồn tại

- [ ] **Step 3: Thêm `CallAsync<TResponse>` vào `AuthIdentityClient`**

Giữ nguyên `MutateAsync` không sửa. `CallAsync` dùng cùng `_http` và `Json` options, cùng timeout 10 giây, nhưng đọc response content và deserialize. Lỗi 4xx map sang exception mang mã lỗi từ body để DMS trả lại cho client; 5xx và lỗi transient map sang `SecurityUnavailableException`.

- [ ] **Step 4: Chạy test**

Run: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~AuthIdentitySyncClientTests"`
Expected: PASS

- [ ] **Step 5: Commit**

```bash
git add src/CleanArchCqrs.Infrastructure/Auth/AuthIdentityClient.cs tests/CleanArchCqrs.Tests/Auth
git commit -m "feat: them duong goi dong bo tra response body cho AuthIdentityClient"
```

---

## Task 3: Đổi mật khẩu

**Files:**
- Create: `src/CloudDms.Auth.Application/Features/Password/ChangePasswordCommand.cs` + `ChangePasswordCommandHandler.cs`
- Modify: `src/CloudDms.Auth.API/Controllers/InternalIdentitiesController.cs`
- Modify: `src/CleanArchCqrs.API/Controllers/MeController.cs`
- Test: `tests/AuthService.UnitTests/Password/ChangePasswordTests.cs`

**Interfaces:**
- Consumes: `AuthIdentityClient.CallAsync` (Task 2), `IPasswordHasher`
- Produces: `POST internal/identities/change-password` body `{ userId, currentPassword, newPassword }`; `POST /api/me/password` body `{ currentPassword, newPassword }`

- [ ] **Step 1: Viết test thất bại**

```csharp
[Fact] public async Task ChangePassword_CorrectCurrent_UpdatesHashAndBumpsSessionGeneration()
// Assert: PasswordHash doi, Verify(newPassword) true,
// SessionGeneration = truoc + 1.

[Fact] public async Task ChangePassword_WrongCurrent_LeavesHashAndGenerationUnchanged()

[Fact] public async Task ChangePassword_NullPasswordHash_ReturnsDedicatedErrorCode()
// Seed identity PasswordHash = null (tai khoan SSO).
// Assert: ma loi rieng, PasswordHash van null, SessionGeneration khong doi.

[Fact] public async Task ChangePassword_DoesNotSetPendingOperationId()
// Assert: PendingOperationId van null sau khi doi thanh cong.
```

- [ ] **Step 2: Chạy test để xác nhận fail**

Run: `dotnet test tests/AuthService.UnitTests/AuthService.UnitTests.csproj --filter "FullyQualifiedName~ChangePasswordTests"`
Expected: FAIL — handler chưa tồn tại

- [ ] **Step 3: Viết `ChangePasswordCommandHandler`**

Load identity dưới row lock như `CreateCoreAsync` làm (`FOR UPDATE`). Nếu `PasswordHash is null` trả mã lỗi riêng. Verify `currentPassword`; sai thì trả lỗi generic. Đúng thì set hash mới và `SessionGeneration += 1`. Không set `PendingOperationId`.

- [ ] **Step 4: Thêm endpoint internal và endpoint DMS**

Auth: thêm action vào `InternalIdentitiesController` (đã có `[Authorize(Policy = ProvisioningPolicy)]` ở class).
DMS: `POST /api/me/password` lấy `UserId` từ `ICurrentUserService`, gọi `CallAsync`. **Không** nhận `userId` từ body.

- [ ] **Step 5: Chạy test**

Run: `dotnet test tests/AuthService.UnitTests/AuthService.UnitTests.csproj --filter "FullyQualifiedName~ChangePasswordTests"`
Expected: PASS

- [ ] **Step 6: Commit**

```bash
git add src/CloudDms.Auth.Application/Features/Password src/CloudDms.Auth.API/Controllers/InternalIdentitiesController.cs src/CleanArchCqrs.API/Controllers/MeController.cs tests/AuthService.UnitTests/Password
git commit -m "feat: doi mat khau self-service, bump SessionGeneration"
```

---

## Task 4: Bảng 2FA và logic TOTP ở Auth

**Files:**
- Create: `src/CloudDms.Auth.Domain/Entities/AuthTwoFactor.cs`
- Create: `src/CloudDms.Auth.Application/Features/TwoFactor/` — `EnrollCommand`, `ConfirmCommand`, `DisableCommand`, handlers, `ITotpVerifier`
- Create: `src/CloudDms.Auth.Infrastructure/Security/TotpVerifier.cs`, `TwoFactorSecretProtector.cs`
- Modify: `src/CloudDms.Auth.Infrastructure/Persistence/AuthDbContext.cs`
- Modify: `src/CloudDms.Auth.API/Controllers/InternalIdentitiesController.cs`
- Create: migration Auth DB
- Test: `tests/AuthService.UnitTests/TwoFactor/TotpTests.cs`, `TwoFactorLifecycleTests.cs`

**Interfaces:**
- Produces: `AuthTwoFactor { Guid UserId, byte[] SecretEncrypted, bool IsConfirmed, long LastUsedStep, DateTime CreatedAt, DateTime? ConfirmedAt }`; `ITotpVerifier.Verify(byte[] secret, string code, long lastUsedStep, out long usedStep)`; `POST internal/identities/2fa/{enroll,confirm}`, `DELETE internal/identities/2fa`

- [ ] **Step 1: Viết test thất bại**

```csharp
[Fact] public void Verify_CurrentWindowCode_Accepted()
[Theory] [InlineData(-1)] [InlineData(1)]
public void Verify_AdjacentWindowCode_Accepted(int stepOffset)
[Theory] [InlineData(-2)] [InlineData(2)]
public void Verify_WindowBeyondOneStep_Rejected(int stepOffset)

[Fact] public void Verify_ReplayOfLastUsedStep_Rejected()
// Ma dung ve thoi gian nhung usedStep <= lastUsedStep -> reject.
// Review Focus #5.

[Fact] public void Verify_SixDigitsThirtySecondSha1_MatchesKnownVector()
// Dung test vector RFC 6238 de chot tham so.

[Fact] public async Task Enroll_CreatesUnconfirmedRecord_AndDoesNotBlockLogin()
[Fact] public async Task Confirm_ValidCode_SetsIsConfirmedTrue()
[Fact] public async Task Confirm_InvalidCode_LeavesRecordUnconfirmed()
[Fact] public async Task Disable_ValidCode_RemovesRecord()
[Fact] public async Task SecretIsNeverStoredInPlaintext()
// Assert: SecretEncrypted != secret tho.
[Fact] public async Task SelfEnrollAndSelfDisable_DoNotBumpSessionGeneration()
```

- [ ] **Step 2: Chạy test để xác nhận fail**

Run: `dotnet test tests/AuthService.UnitTests/AuthService.UnitTests.csproj --filter "FullyQualifiedName~TwoFactor|FullyQualifiedName~TotpTests"`
Expected: FAIL — entity và verifier chưa tồn tại

- [ ] **Step 3: Viết entity, `DbSet`, và migration Auth DB**

Run: `dotnet ef migrations add AddAuthTwoFactor --project src/CloudDms.Auth.Infrastructure --startup-project src/CloudDms.Auth.API -- --connection "<conn>"`

- [ ] **Step 4: Viết `TotpVerifier` và `TwoFactorSecretProtector`**

TOTP: 6 chữ số, chu kỳ 30 giây, SHA1, cửa sổ chấp nhận ±1 bước. Trả `usedStep` để handler ghi `LastUsedStep`; từ chối khi `usedStep <= lastUsedStep`.

Protector lấy khoá qua `IOptions<T>` từ user-secrets. Thuật toán cụ thể do người implement chọn (spec §10).

- [ ] **Step 5: Viết ba handler và ba endpoint internal**

`Enroll` sinh secret mới, lưu `IsConfirmed=false`, trả secret base32 và URI `otpauth://`. `Confirm` verify rồi set `IsConfirmed=true` và `LastUsedStep`. `Disable` verify rồi xoá bản ghi. Cả ba không set `PendingOperationId`, không bump `SessionGeneration`.

- [ ] **Step 6: Chạy test**

Run: `dotnet test tests/AuthService.UnitTests/AuthService.UnitTests.csproj --filter "FullyQualifiedName~TwoFactor|FullyQualifiedName~TotpTests"`
Expected: PASS

- [ ] **Step 7: Commit**

```bash
git add src/CloudDms.Auth.Domain/Entities/AuthTwoFactor.cs src/CloudDms.Auth.Application/Features/TwoFactor src/CloudDms.Auth.Infrastructure tests/AuthService.UnitTests/TwoFactor
git commit -m "feat: bang 2FA va logic TOTP o Auth service"
```

---

## Task 5: Endpoint 2FA và endpoint trạng thái ở DMS

**Files:**
- Modify: `src/CleanArchCqrs.API/Controllers/MeController.cs`
- Create: `src/CleanArchCqrs.Application/Users/Queries/GetMeSecurityStatus/`
- Test: `tests/CleanArchCqrs.Tests/Users/MeSecurityEndpointsTests.cs`

**Interfaces:**
- Consumes: `AuthIdentityClient.CallAsync` (Task 2), endpoint internal 2FA (Task 4)
- Produces: `POST /api/me/2fa/enroll`, `POST /api/me/2fa/confirm`, `DELETE /api/me/2fa`, `GET /api/me/security` → `{ bool HasPassword, bool TwoFactorEnabled }`

- [ ] **Step 1: Viết test thất bại**

```csharp
[Fact] public async Task TwoFactorEndpoints_TakeUserIdFromCurrentUserService_NotBody()
// Gui body co userId cua nguoi khac. Assert Auth duoc goi voi UserId
// cua ICurrentUserService.

[Fact] public async Task GetMeSecurity_ReturnsHasPasswordAndTwoFactorEnabled()

[Fact] public async Task GetMe_DoesNotCallAuthService()
// Review: GET /api/me phai khong co hop sang Auth (spec §6.4).
// Assert: AuthIdentityClient gia khong nhan call nao.
```

- [ ] **Step 2: Chạy test để xác nhận fail**

Run: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~MeSecurityEndpointsTests"`
Expected: FAIL

- [ ] **Step 3: Thêm ba endpoint 2FA và query trạng thái**

Mọi action lấy `UserId` từ `ICurrentUserService`. `GET /api/me/security` gọi Auth qua `CallAsync`. **Không** thêm gì vào `GetMeQueryHandler`.

- [ ] **Step 4: Chạy test và guardrail**

Run: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~MeSecurityEndpointsTests"`
Expected: PASS

Run: `dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --filter "FullyQualifiedName~Architecture"`
Expected: PASS

- [ ] **Step 5: Commit**

```bash
git add src/CleanArchCqrs.API/Controllers/MeController.cs src/CleanArchCqrs.Application/Users/Queries/GetMeSecurityStatus tests/CleanArchCqrs.Tests/Users
git commit -m "feat: endpoint 2FA va trang thai bao mat o DMS"
```

---

## Task 6: Bộ đếm số lần thử TOTP

**Files:**
- Create: `src/CloudDms.Auth.Infrastructure/Security/RedisTotpAttemptStore.cs`
- Create: `src/CloudDms.Auth.Infrastructure/Security/Scripts/complete-totp.lua`
- Create: `src/CloudDms.Auth.Application/Common/Interfaces/ITotpAttemptStore.cs`
- Test: `tests/AuthService.UnitTests/TwoFactor/TotpAttemptStoreTests.cs`

**Interfaces:**
- Produces: `ITotpAttemptStore.GetAsync(Guid userId, CancellationToken)` → `TotpAttemptState(bool Allowed, int Count, DateTimeOffset? LockedUntil)`; `CompleteAsync(Guid userId, bool valid, CancellationToken)`

- [ ] **Step 1: Viết test thất bại**

```csharp
[Fact] public async Task Counter_KeyedByUserId_NotByEmail()

[Fact] public async Task ReissuingPendingToken_DoesNotResetCounter()
// Dem 3 lan sai, mo phong phat pendingToken moi, dem tiep.
// Assert: Count = 3 truoc va van tang tiep tu 3. Review Focus #1.

[Fact] public async Task SuccessfulPasswordStep_DoesNotResetTotpCounter()
// Khac complete-login.lua, script nay khong bi buoc mot xoa key.

[Fact] public async Task ExhaustedAttempts_LocksIdentityForWindow()

[Fact] public async Task AlreadyLocked_DoesNotExtendWindow()
// Cung bat bien voi AlreadyLockedAccountSkipsCompleteAndDoesNotExtendWindow
// cua duong mat khau: doc khi dang khoa khong ghi lai TTL.

[Fact] public async Task RedisFailure_FailsClosed()
// Assert: nem SecurityUnavailableException, khong tra Allowed=true.
```

- [ ] **Step 2: Chạy test để xác nhận fail**

Run: `dotnet test tests/AuthService.UnitTests/AuthService.UnitTests.csproj --filter "FullyQualifiedName~TotpAttemptStoreTests"`
Expected: FAIL

- [ ] **Step 3: Viết `complete-totp.lua` và `RedisTotpAttemptStore`**

Script **mới**, không sửa `complete-login.lua`. Khoá theo `UserId`. Thành công **không** xoá key — chỉ reset khi hết cửa sổ khoá. Đọc khi đang khoá không ghi lại TTL.

Con số giới hạn và độ dài cửa sổ do người implement chọn (spec §10); test chỉ chốt hành vi.

- [ ] **Step 4: Chạy test**

Run: `dotnet test tests/AuthService.UnitTests/AuthService.UnitTests.csproj --filter "FullyQualifiedName~TotpAttemptStoreTests"`
Expected: PASS

- [ ] **Step 5: Xác nhận không chạm đường mật khẩu**

Run: `dotnet test tests/AuthService.UnitTests/AuthService.UnitTests.csproj --filter "FullyQualifiedName~LoginPolicyTests"`
Expected: PASS — cả 10 test vẫn xanh

- [ ] **Step 6: Commit**

```bash
git add src/CloudDms.Auth.Infrastructure/Security src/CloudDms.Auth.Application/Common/Interfaces/ITotpAttemptStore.cs tests/AuthService.UnitTests/TwoFactor
git commit -m "feat: bo dem thu TOTP rieng, khong reset boi buoc mot"
```

---

## Task 7: Login hai bước — luồng mật khẩu và backstop

**Files:**
- Create: `src/CloudDms.Auth.API/Security/PendingCookieWriter.cs`
- Create: `src/CloudDms.Auth.Infrastructure/Security/RedisPendingTokenStore.cs`
- Create: `src/CloudDms.Auth.Application/Features/Login/VerifyTwoFactorCommandHandler.cs`
- Modify: `src/CloudDms.Auth.Application/Features/Login/LoginCommandHandler.cs`
- Modify: `src/CloudDms.Auth.Infrastructure/Services/AuthSessionService.cs:20-34`
- Modify: `src/CloudDms.Auth.API/Controllers/AuthController.cs`
- Modify: `tests/AuthService.UnitTests/LoginPolicyTests.cs:48`
- Test: `tests/AuthService.UnitTests/TwoFactor/TwoStepLoginTests.cs`, `tests/AuthService.UnitTests/TwoFactor/SessionGateBackstopTests.cs`

**Interfaces:**
- Consumes: `ITotpAttemptStore` (Task 6), `ITotpVerifier` (Task 4)
- Produces: `LoginCommandHandler` trả `LoginResult` phân biệt `Completed(SessionTokens)` và `TwoFactorRequired(string pendingToken)`; `VerifyTwoFactorCommand(string PendingToken, string TotpCode)`; `CreateCoreAsync` nhận thêm cờ `bool twoFactorSatisfied = false`

- [ ] **Step 1: Viết test thất bại**

```csharp
// TwoStepLoginTests
[Fact] public async Task Login_IdentityWithoutTwoFactor_StaysOneStep()
[Fact] public async Task Login_ConfirmedTwoFactor_ReturnsPendingToken_AndCreatesNoSession()
// Assert: _sessions.Created == 0.
[Fact] public async Task Login_UnconfirmedTwoFactor_StaysOneStep()
[Fact] public async Task VerifyTwoFactor_ValidCode_CreatesSessionAndConsumesPendingToken()
// Assert: pendingToken bi xoa, goi lai lan hai that bai.
[Fact] public async Task VerifyTwoFactor_WrongCode_IncrementsTotpCounter_NoSession()
[Fact] public async Task VerifyTwoFactor_ExpiredPendingToken_Rejected()
[Fact] public async Task VerifyTwoFactor_ExhaustedAttempts_InvalidatesPendingToken()

// SessionGateBackstopTests — tang infrastructure, SQLite in-memory,
// AuthSessionService THAT, khong dung fake IAuthSessionService.
[Fact] public async Task CreateCoreAsync_ConfirmedTwoFactor_WithoutFlag_Throws()
// Review Focus #3: duong tao session nao quen cong phai nem, khong phat token.
[Fact] public async Task CreateCoreAsync_ConfirmedTwoFactor_WithFlag_Succeeds()
[Fact] public async Task CreateCoreAsync_NoTwoFactorRecord_SucceedsWithoutFlag()
```

- [ ] **Step 2: Chạy test để xác nhận fail**

Run: `dotnet test tests/AuthService.UnitTests/AuthService.UnitTests.csproj --filter "FullyQualifiedName~TwoStepLoginTests|FullyQualifiedName~SessionGateBackstopTests"`
Expected: FAIL

- [ ] **Step 3: Viết `PendingCookieWriter` và `RedisPendingTokenStore`**

`PendingCookieWriter` mirror `RefreshCookieWriter`: cùng `HttpOnly`, `Secure`, `SameSite=Lax`, `Path="/api/auth"`, `IsEssential`; khác tên cookie và `Expires` 5 phút. Store giữ `pendingToken` → `UserId` trong security Redis, TTL 5 phút, xoá khi dùng.

- [ ] **Step 4: Thêm backstop vào `CreateCoreAsync`**

Thêm tham số `bool twoFactorSatisfied = false`. Sau khi load identity dưới row lock hiện có, nếu identity có bản ghi 2FA `IsConfirmed=true` mà `twoFactorSatisfied` là `false` thì ném `SecurityUnavailableException`. Đọc dưới cùng row lock nên nhất quán.

- [ ] **Step 5: Thêm nhánh 2FA vào `LoginCommandHandler` và viết `VerifyTwoFactorCommandHandler`**

`LoginCommandHandler`: sau khi mật khẩu đúng, hỏi trạng thái 2FA; có `IsConfirmed=true` thì phát `pendingToken` và trả `TwoFactorRequired`, **không** gọi `CreateAsync`.

`VerifyTwoFactorCommandHandler`: kiểm `ITotpAttemptStore` trước, verify mã, rồi gọi `CreateAsync` với `twoFactorSatisfied: true`, xoá `pendingToken`. Hết lượt thử thì xoá `pendingToken`.

- [ ] **Step 6: Thêm `POST /api/auth/login/2fa` và trả `202` ở `login`**

Action mới đọc `pendingToken` từ cookie, `totpCode` từ body, có `ServiceFilter(typeof(CsrfFilter))` như `login` và `refresh`. `login` trả `202` và set cookie pending khi `TwoFactorRequired`.

- [ ] **Step 7: Cập nhật helper `Handler()` của `LoginPolicyTests`**

Dòng 48: thêm hai dependency mới vào ctor. **Không đổi assertion nào** trong 10 test.

- [ ] **Step 8: Chạy test**

Run: `dotnet test tests/AuthService.UnitTests/AuthService.UnitTests.csproj --filter "FullyQualifiedName~TwoStepLoginTests|FullyQualifiedName~SessionGateBackstopTests|FullyQualifiedName~LoginPolicyTests"`
Expected: PASS — gồm cả 10 test cũ

Run: `dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj --filter "FullyQualifiedName~KongTemplateTests"`
Expected: PASS — xác nhận không cần sửa Kong

- [ ] **Step 9: Commit**

```bash
git add src/CloudDms.Auth.API/Security/PendingCookieWriter.cs src/CloudDms.Auth.Infrastructure/Security/RedisPendingTokenStore.cs src/CloudDms.Auth.Application/Features/Login src/CloudDms.Auth.Infrastructure/Services/AuthSessionService.cs src/CloudDms.Auth.API/Controllers/AuthController.cs tests/AuthService.UnitTests
git commit -m "feat: login hai buoc cho luong mat khau va backstop cong 2FA"
```

---

## Task 8: Cổng 2FA cho luồng Google

**Files:**
- Modify: `src/CloudDms.Auth.Application/Features/Google/CompleteGoogleLoginCommandHandler.cs:51-143`
- Modify: `src/CloudDms.Auth.API/Controllers/GoogleAuthController.cs`
- Modify: `tests/AuthService.UnitTests/Google/GoogleBusinessRulesTests.cs:185-213,322-326`
- Test: `tests/AuthService.UnitTests/Google/GoogleTwoFactorTests.cs`

**Interfaces:**
- Consumes: `RedisPendingTokenStore`, `PendingCookieWriter` (Task 7)
- Produces: `CompleteGoogleLoginCommandHandler` trả cùng `LoginResult` của Task 7

- [ ] **Step 1: Viết test thất bại**

```csharp
// GoogleTwoFactorTests
[Theory]
[InlineData(GoogleLoginMode.Login)]
[InlineData(GoogleLoginMode.Link)]
[InlineData(GoogleLoginMode.Invitation)]
public async Task Google_ConfirmedTwoFactor_ReturnsPendingToken_NoSession(GoogleLoginMode mode)
// Bao phu ca ba che do, vi handler tao session o bon cho khac nhau.

[Fact] public async Task Google_AutoLinkPath_AlsoGoesThroughTwoFactorGate()
// Duong tu lien ket khi email da xac minh cung phai qua cong.

[Fact] public async Task Google_NoTwoFactorRecord_StillOneStep()

// Mo rong test san co
[Fact] public async Task Callback_DoesNotPutPendingTokenInRedirectUrl()
// Review Focus #2: mo rong Callback_DoesNotPutTokenInRedirectUrl dong 185.
// Assert: URL redirect khong chua pendingToken; no nam trong Set-Cookie.
```

- [ ] **Step 2: Chạy test để xác nhận fail**

Run: `dotnet test tests/AuthService.UnitTests/AuthService.UnitTests.csproj --filter "FullyQualifiedName~GoogleTwoFactorTests"`
Expected: FAIL

- [ ] **Step 3: Đặt cổng trước mọi `CreateAsync` trong handler Google**

Bốn call site ở dòng 62, 79, 94, 143 phải đi qua một đường chung trong handler: hỏi trạng thái 2FA, có `IsConfirmed=true` thì phát `pendingToken` và trả `TwoFactorRequired` thay vì gọi `CreateAsync`. Backstop ở Task 7 là lớp hai, không thay thế bước này.

- [ ] **Step 4: Redirect sang trang nhập mã trong `GoogleAuthController`**

Khi `TwoFactorRequired`, set cookie pending bằng `PendingCookieWriter` rồi redirect sang route nhập mã của frontend. `pendingToken` **không** xuất hiện trong URL.

- [ ] **Step 5: Cập nhật fake `Sessions` của `GoogleBusinessRulesTests`**

Dòng 322-326: thêm overload có cờ `twoFactorSatisfied`. Năm test thành công giữ nguyên assertion vì identity seed không có bản ghi 2FA.

- [ ] **Step 6: Chạy test**

Run: `dotnet test tests/AuthService.UnitTests/AuthService.UnitTests.csproj --filter "FullyQualifiedName~Google"`
Expected: PASS — gồm cả 12 test cũ

- [ ] **Step 7: Commit**

```bash
git add src/CloudDms.Auth.Application/Features/Google src/CloudDms.Auth.API/Controllers/GoogleAuthController.cs tests/AuthService.UnitTests/Google
git commit -m "feat: login Google cung phai qua 2FA"
```

---

## Task 9: SystemAdmin tắt 2FA hộ

**Files:**
- Modify: `src/CleanArchCqrs.API/Controllers/Admin/UsersController.cs`
- Modify: `src/CloudDms.Auth.API/Controllers/InternalIdentitiesController.cs`
- Create: `src/CloudDms.Auth.Application/Features/TwoFactor/AdminDisableTwoFactorCommandHandler.cs`
- Test: `tests/AuthService.UnitTests/TwoFactor/AdminDisableTwoFactorTests.cs`, `tests/CleanArchCqrs.Tests/SystemAdmin/AdminDisableTwoFactorEndpointTests.cs`

**Interfaces:**
- Consumes: `AuthIdentityClient.CallAsync` (Task 2)
- Produces: `DELETE /api/admin/users/{id}/2fa` policy `system.manage`

- [ ] **Step 1: Viết test thất bại**

```csharp
[Fact] public async Task AdminDisable_RemovesRecord_AndBumpsSessionGeneration()
// Khac self-disable: day la duong dung khi thiet bi da mat, nen phai
// huy session con song tu thiet bi do.

[Fact] public async Task AdminDisable_NoTwoFactorRecord_IsNoOp()

[Fact] public async Task AdminDisableEndpoint_RequiresSystemManagePolicy()

[Fact] public async Task AdminDisable_WritesAuditLog()
```

- [ ] **Step 2: Chạy test để xác nhận fail**

Run: `dotnet test tests/AuthService.UnitTests/AuthService.UnitTests.csproj --filter "FullyQualifiedName~AdminDisableTwoFactorTests"`
Expected: FAIL

- [ ] **Step 3: Viết handler, endpoint internal, endpoint DMS**

Handler xoá bản ghi 2FA và `SessionGeneration += 1`. Endpoint DMS có `[Authorize(Policy = "system.manage")]` và ghi `AuditLog`.

- [ ] **Step 4: Chạy toàn bộ test backend**

Run: `dotnet test tests/AuthService.UnitTests/AuthService.UnitTests.csproj`
Run: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj`
Run: `dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj`
Expected: PASS

- [ ] **Step 5: Commit**

```bash
git add src/CleanArchCqrs.API/Controllers/Admin/UsersController.cs src/CloudDms.Auth.API/Controllers/InternalIdentitiesController.cs src/CloudDms.Auth.Application/Features/TwoFactor tests
git commit -m "feat: SystemAdmin tat 2FA ho, bump SessionGeneration"
```

---

## Chạy migration trước khi test tay

Hai migration trên hai database khác nhau. Auth API không tự migrate, bỏ bước này gây 503 lúc login.

```powershell
# DMS DB
$env:CLOUD_DMS_MIGRATION_CONNECTION = "<conn 3307>"
dotnet ef database update --project src/CleanArchCqrs.Infrastructure --startup-project src/CleanArchCqrs.API

# Auth DB — factory hardcode port 3306 sai, phai truyen --connection
dotnet ef database update --project src/CloudDms.Auth.Infrastructure --startup-project src/CloudDms.Auth.API -- --connection "<conn 3308>"
```

Mật khẩu đọc sẵn từ `deploy\.local\dev\.env`; lệnh đầy đủ trong `scripts/dev/README.md`.
