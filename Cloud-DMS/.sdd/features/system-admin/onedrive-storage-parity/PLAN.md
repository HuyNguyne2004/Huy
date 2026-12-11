# Kết nối nhiều tài khoản Microsoft OneDrive (Đợt 1) Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Admin bấm "Đăng nhập Microsoft" để thêm một hoặc nhiều tài khoản OneDrive cá nhân làm kho lưu trữ như Google Drive, token không tự chết, secret không đi qua trình duyệt.

**Architecture:** Client ID/Secret ở cấu hình server (`OneDriveOAuth:*`). Mỗi tài khoản là một dòng `StorageProviders` định danh bằng `AccountEmail`, config mã hoá chỉ giữ `refresh_token`. Credential phân loại lỗi thành 4 exception (Application) và báo token mới qua `IStorageProviderTokenStore`; `StorageCapacitySyncWorker` đếm lỗi và khoá kho khi cần.

**Tech Stack:** .NET 8, EF Core/MySQL, MediatR, Microsoft Graph SDK (Kiota), xUnit + Moq + FluentAssertions; React 19 + TypeScript + Vitest.

**Spec:** `.sdd/features/system-admin/onedrive-storage-parity/SPEC.md` (v0.2.0). Plan này chỉ làm **Đợt 1**: R1, R4–R9, R11–R16. R2, R3 (tree operations, di chuyển thư mục) là Đợt 2, **không** làm ở đây.

## Điều chỉnh so với spec (phát hiện khi đọc code để lập plan)

| Spec ghi | Thực tế trong code | Quyết định trong plan |
|---|---|---|
| Route `/api/storage-providers/onedrive/oauth-config` | Controller là `api/admin/storage-providers`, policy `system.manage` | Dùng `GET api/admin/storage-providers/onedrive/oauth-config` |
| R7: adapter không tự chờ khi 429 | Graph SDK (Kiota) có `RetryHandler` mặc định; **chưa kiểm chứng** nó xử lý `Retry-After` thế nào | Task 4 viết test chứng minh trước; chỉ thêm retry cho HttpClient thô (token endpoint, `RangeClient`) |
| R6: "dừng nhận upload mới" | Mọi chỗ chọn kho (`QuotaPlacementService`, `UploadFileCommandHandler:300`, ...) chỉ kiểm tra `IsActive`, **không** nhìn `Status` | Khoá kho = `IsActive=false` **và** `Status="ReconnectRequired"`. Không sửa các chỗ chọn kho. Rủi ro: xem Review Focus 5 |
| R16: "2 lần ở 2 chu kỳ worker" | Chưa có chỗ lưu bộ đếm | Bộ đếm **trong RAM** của worker (singleton); restart thì đếm lại, chỉ làm chậm khoá. Không cần migration |
| R8: chặn đường dẫn >400 ký tự cho tạo thư mục **và upload** | Tên file vật lý là `Guid.zip` (36 ký tự), độ sâu thư mục nhỏ | Áp dụng cho `CreateFolderAsync` và upload, nhưng tra đường dẫn cha **một lần mỗi instance** (cache theo `parentId`) để không thêm một request cho mỗi upload |

## Global Constraints

- Branch: `feature/connect-onedrive` ở cả `Cloud-DMS` và `Cloud-DMS-FE`. Không push khi chưa được yêu cầu.
- Tài liệu, báo cáo tiếng Việt; **commit message tiếng Việt không dấu**, giải thích vì sao, **một commit cho mỗi task**, không thêm dòng Co-Authored-By hay dòng nhắc tới Claude.
- Secret chỉ qua user-secrets / `deploy/.local/`, không ghi `appsettings`, không log. `Message` của exception không chứa thân phản hồi thô của Microsoft.
- Tầng Application không tham chiếu Infrastructure (`LayerDependencyTests`). Exception và interface dùng chung đặt ở Application.
- Endpoint mới nằm trong `StorageProvidersController` (đã `[Authorize(Policy="system.manage")]`), nên **không** động tới `AnonymousAllowlist`/`ExpectedAllowlistCount`.
- Không cần EF migration ở Đợt 1 (dùng cột `LastSyncAt`, `Status`, `IsActive`, `AccountEmail`, `RootFolderId` có sẵn).
- Mã lỗi OAuth phân loại **chỉ** theo chuỗi `error` và mã HTTP, không theo số AADSTS hay nội dung thông báo.
- Authorize endpoint dùng `https://login.microsoftonline.com/consumers/oauth2/v2.0/...`; scope `offline_access Files.ReadWrite User.Read`.
- Chạy test backend: dừng API dev bằng `.\scripts\dev\stop.ps1` trước (API đang chạy khoá file DLL làm `dotnet test` lỗi). Frontend dùng `npm.cmd`; `npm.cmd run lint` (= `tsc --noEmit`) phải sạch. Không commit `Cloud-DMS-FE/dist/`.

## Review Focus

Các tình huống spec ngầm đòi hỏi nhưng ít task nào kiểm tra, mỗi dòng đã gắn test ở task chủ:

1. **Email khác chữ hoa/thường** (`A@Outlook.com` và `a@outlook.com`) phải là cùng một kho, không tạo hai dòng. → Task 5.
2. **Graph `/me` trả `mail = null`** (tài khoản cá nhân thường như vậy) phải dùng `userPrincipalName`; cả hai null thì từ chối kết nối. → Task 4, Task 5.
3. **Cùng một `code` bị gửi hai lần** (hai `postMessage`), lần hai sẽ nhận `invalid_grant`; lần lỗi này không được làm hỏng kho vừa tạo. → Task 5, Task 9.
4. **Lưu token mới vào DB thất bại** (DB lỗi) không được làm hỏng request đang chạy, nhưng phải ghi log mức lỗi. → Task 2.
5. **Kho bị khoá bằng `IsActive=false`** không được bị bật lại bởi sửa tên (`UpdateStorageProvider` chỉ đổi tên) hay bởi worker; và hệ thống phải xử lý được kho không hoạt động còn chứa file (đọc code `QuotaRehomeService`, `QuotaAllocationService:525` trước khi chốt). → Task 6.

---

### Task 0: Chốt tài liệu

**Files:**
- Modify: `.sdd/features/system-admin/onedrive-storage-parity/SPEC.md` (route ở R5, mô tả R7, R8, R6 theo bảng "Điều chỉnh")
- Create: (đã có) `PLAN.md`

- [ ] **Step 1:** Sửa SPEC.md theo đúng bảng "Điều chỉnh so với spec" ở trên (chỉ các dòng R5, R6, R7, R8).
- [ ] **Step 2:** Commit `SPEC.md` + `PLAN.md` ở repo `Cloud-DMS`: `git commit -m "Them SPEC va PLAN Dot 1 ket noi nhieu tai khoan OneDrive"` (thân commit nêu 3 quyết định D1–D3).

---

### Task 1: Exception phân loại lỗi OneDrive và bộ phân loại

**Files:**
- Create: `src/CleanArchCqrs.Application/Common/Exceptions/OneDriveAuthExceptions.cs`
- Create: `src/CleanArchCqrs.Infrastructure/Services/Storage/OneDriveAuthErrorClassifier.cs`
- Modify: `src/CleanArchCqrs.Domain/Entities/StorageProvider.cs` (thêm hằng trạng thái)
- Test: `tests/CleanArchCqrs.Tests/Services/Storage/OneDriveAuthErrorClassifierTests.cs`

**Interfaces:**
- Produces:
  - `abstract class OneDriveAuthException : Exception` với `static OneDriveAuthException? Find(Exception ex)` (đi theo chuỗi `InnerException`, cả `AggregateException`).
  - `sealed class OneDriveReauthRequiredException(string reason)` (`string Reason`); `OneDriveAppConfigException(string reason)`; `OneDriveTransientAuthException(TimeSpan? retryAfter)` (`TimeSpan? RetryAfter`); `OneDriveUnknownAuthException(int? httpStatus)` (`int? HttpStatus`).
  - `enum OneDriveAuthIssue { ReconnectRequired, AppConfigInvalid }` (cùng file).
  - `static class StorageProviderStatus { const string Connected = "Connected"; const string ReconnectRequired = "ReconnectRequired"; }` trong `StorageProvider.cs`.
  - `public static class OneDriveAuthErrorClassifier { public static OneDriveAuthException Classify(HttpStatusCode status, string? body, TimeSpan? retryAfter); }`

- [ ] **Step 1: Viết test (bảng tham số, chưa có code)**: `Classify_Maps_ErrorCode_To_Exception_Type` (Theory) với các dòng: `(400, {"error":"invalid_grant"}) → Reauth`, `(400, interaction_required) → Reauth`, `(401, invalid_client) → AppConfig`, `(400, unauthorized_client) → AppConfig`, `(429, null, 30s) → Transient` với `RetryAfter == 30s`, `(503, "") → Transient`, `(400, "<html>") → Unknown`, `(400, {"error":"weird"}) → Unknown`. Thêm `Message_Never_Contains_Response_Body`: thân chứa chuỗi `"SECRET-XYZ"` thì `ex.Message` không chứa nó. Thêm `Find_Unwraps_InnerException_And_AggregateException`.
- [ ] **Step 2:** `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~OneDriveAuthErrorClassifierTests"`. Kỳ vọng: không build được / FAIL vì chưa có kiểu.
- [ ] **Step 3: Cài đặt** các kiểu ở Interfaces. Phân tích thân bằng `JsonDocument`, chỉ đọc trường `error`; JSON hỏng hoặc thiếu trường thì `Unknown` (không ném). Thứ tự ưu tiên: 429/5xx → Transient trước, rồi mới xét `error`.
- [ ] **Step 4:** Chạy lại lệnh Step 2. Kỳ vọng: PASS.
- [ ] **Step 5: Commit** (`Phan loai loi OneDrive thanh 4 loai exception rieng`).

---

### Task 2: Credential: một tenant, phân loại lỗi, báo token mới, thử lại khi 429

**Files:**
- Modify: `src/CleanArchCqrs.Infrastructure/Services/Storage/OneDriveRefreshTokenCredential.cs`
- Create: `src/CleanArchCqrs.Infrastructure/Services/Storage/RetryAfterHandler.cs`
- Test: `tests/CleanArchCqrs.Tests/Services/Storage/OneDriveRefreshTokenCredentialTests.cs`

**Interfaces:**
- Consumes: Task 1 (`OneDriveAuthErrorClassifier.Classify`, các exception).
- Produces:
  - Constructor mới: `OneDriveRefreshTokenCredential(string clientId, string clientSecret, string refreshToken, string? tenantId = null, string? redirectUri = null, HttpClient? httpClient = null, ILogger? logger = null, Func<string, CancellationToken, Task>? onRefreshTokenRotated = null)`.
  - `public sealed class RetryAfterHandler : DelegatingHandler` thử lại tối đa 3 lần với 429/503 theo `Retry-After` (giây hoặc ngày giờ), tối đa chờ 30 giây mỗi lần.

- [ ] **Step 1: Viết test** dùng `HttpMessageHandler` giả (Moq.Protected như `StorageAdapterFolderIdempotencyTests`):
  - `GetToken_Uses_Consumers_Endpoint_Exactly_Once` (kiểm đúng một request tới `/consumers/oauth2/v2.0/token`, scope `https://graph.microsoft.com/Files.ReadWrite`, **không** thử `common`).
  - `Rotated_RefreshToken_Is_Reported_Once` (phản hồi có `refresh_token` mới → callback gọi đúng một lần với token mới; lần làm mới tiếp theo gửi token mới).
  - `Callback_Failure_Does_Not_Fail_Token_Acquisition` (callback ném → vẫn trả access token; logger nhận một log mức Error). *(Review Focus 4)*
  - `Throws_Reauth_On_invalid_grant`, `Throws_AppConfig_On_invalid_client`, `Throws_Transient_On_503`, `Throws_Transient_On_HttpRequestException` (Theory theo Task 1).
  - `RetryAfterHandler_Retries_429_Honoring_RetryAfter_Then_Succeeds` (giả lập đồng hồ/`delay` qua tham số ctor để test không ngủ thật).
- [ ] **Step 2:** Chạy `--filter "FullyQualifiedName~OneDriveRefreshTokenCredentialTests"`. Kỳ vọng: FAIL.
- [ ] **Step 3: Cài đặt:** bỏ vòng `candidates`; `tenant` cố định `consumers`, một scope. Thay `throw new InvalidOperationException(...)` bằng `OneDriveAuthErrorClassifier.Classify(...)`; bắt `HttpRequestException`/timeout rồi ném `OneDriveTransientAuthException`. Gọi `onRefreshTokenRotated` trong khối `try/catch` **sau** khi đã lưu `_cachedToken`. Nội dung thô vẫn chỉ ghi log. `RetryAfterHandler` bọc `HttpClient` mặc định khi `httpClient == null`.
- [ ] **Step 4:** Chạy lại. Kỳ vọng: PASS.
- [ ] **Step 5: Commit** (`Credential OneDrive: dung endpoint consumers, phan loai loi va bao token moi`).

---

### Task 3: Cấu hình OAuth phía server và kho lưu token xoay vòng

**Files:**
- Create: `src/CleanArchCqrs.Application/Common/Models/OneDriveOAuthSettings.cs`
- Create: `src/CleanArchCqrs.Application/Common/Interfaces/IStorageProviderTokenStore.cs`
- Create: `src/CleanArchCqrs.Infrastructure/Services/Storage/StorageProviderTokenStore.cs`
- Modify: `src/CleanArchCqrs.Infrastructure/Services/Storage/OneDriveStorageService.cs` (constructor), `StorageServiceFactory.cs`, `src/CleanArchCqrs.Infrastructure/DependencyInjection/DependencyInjection.cs:224`
- Test: `tests/CleanArchCqrs.Tests/Services/Storage/StorageProviderTokenStoreTests.cs`, mở rộng `StorageAdapterFolderIdempotencyTests` nếu constructor đổi chữ ký

**Interfaces:**
- Consumes: Task 2 (constructor credential).
- Produces:
  - `public sealed record OneDriveOAuthSettings(string? ClientId, string? ClientSecret, DateOnly? SecretExpiresOn)` với `bool IsConfigured` và `static OneDriveOAuthSettings From(IConfiguration c)` đọc `OneDriveOAuth:ClientId`, `OneDriveOAuth:ClientSecret`, `OneDriveOAuth:SecretExpiresOn`.
  - `interface IStorageProviderTokenStore { Task SaveRefreshTokenAsync(Guid providerId, string refreshToken, CancellationToken ct); }`
  - `OneDriveStorageService(string configJson, OneDriveOAuthSettings app, ILogger? logger = null, Func<string, CancellationToken, Task>? onRefreshTokenRotated = null)`. Constructor cũ `(string configJson, ILogger? logger = null)` **giữ nguyên** cho nhánh app-only và test hiện có.
  - `StorageServiceFactory.CreateService(provider)` với `Type == OneDrive` truyền `app` và callback `(rt, ct) => tokenStore.SaveRefreshTokenAsync(provider.Id, rt, ct)`; `CreateServiceFromRawConfig` truyền `onRefreshTokenRotated: null`.

- [ ] **Step 1: Viết test:** `SaveRefreshToken_Rewrites_Encrypted_Config_Keeping_Other_Fields` (config ban đầu `{"refresh_token":"T1","tenant_id":"consumers"}` → sau lưu `T2`, giải mã ra `refresh_token == "T2"` và `tenant_id` giữ nguyên); `SaveRefreshToken_Unknown_Provider_Is_NoOp`; `Settings_From_Config_IsConfigured_False_When_Secret_Missing`; `Delegated_Config_Without_ClientSecret_Constructs_When_App_Settings_Provided`. Dùng `TestDbContextFactory.Create()` (InMemory): **không** dùng `ExecuteUpdateAsync` vì InMemory không hỗ trợ; nạp entity rồi `SaveChangesAsync`.
- [ ] **Step 2:** Chạy `--filter "FullyQualifiedName~StorageProviderTokenStoreTests"`. Kỳ vọng: FAIL.
- [ ] **Step 3: Cài đặt.** `StorageProviderTokenStore` nhận `IServiceScopeFactory` + `IAesEncryptionService`, mở scope mới để dùng `IApplicationDbContext` riêng (worker đang giữ context khác nên không đụng entity đang theo dõi). Trong `OneDriveStorageService`, nhánh delegated lấy `client_id`/`client_secret` từ `app` khi JSON không có; nhánh app-only giữ nguyên.
- [ ] **Step 4:** Chạy lại, cộng `dotnet test --filter "FullyQualifiedName~StorageAdapterFolderIdempotencyTests"`. Kỳ vọng: PASS, test cũ không vỡ.
- [ ] **Step 5: Commit** (`Luu refresh token OneDrive xoay vong vao DB va doc secret tu cau hinh server`).

---

### Task 4: Adapter: quota không đoán, email tài khoản, giới hạn đường dẫn, kiểm chứng Graph có bọc exception không

**Files:**
- Modify: `src/CleanArchCqrs.Infrastructure/Services/Storage/OneDriveStorageService.cs` (`GetProviderQuotaAsync`, `CreateFolderAsync`, `UploadFileCoreAsync`, `RangeClient`)
- Test: `tests/CleanArchCqrs.Tests/Services/Storage/OneDriveStorageServiceTests.cs`

**Interfaces:**
- Consumes: Task 1, 2.
- Produces: `GetProviderQuotaAsync` trả `StorageQuotaDto(total, used, remaining, AccountEmail)` với `AccountEmail = Me.Mail ?? Me.UserPrincipalName` (chỉ nhánh delegated). `public sealed class OneDrivePathTooLongException(int length) : Exception` (Application, `Common/Exceptions`).

- [ ] **Step 1: Viết test** (dùng constructor có `GraphServiceClient` + `HttpClient` giả như các test hiện có):
  - `Quota_Throws_When_Graph_Returns_No_Total` (thay cho fallback 1 TB). *(R9)*
  - `Quota_Uses_UserPrincipalName_When_Mail_Is_Null`, `Quota_AccountEmail_Null_When_Both_Missing`. *(Review Focus 2)*
  - `CreateFolder_Rejects_When_Parent_Path_Plus_Name_Exceeds_400` và `UploadFile_Checks_Parent_Path_Once_Per_Parent` (hai upload cùng cha → một lần GET cha). *(R8)*
  - `Graph_Surfaces_Custom_TokenCredential_Exception` : tạo `GraphServiceClient` với credential ném `OneDriveReauthRequiredException`, gọi `Me.Drive.GetAsync`, khẳng định `OneDriveAuthException.Find(caught)` khác null. **Đây là bước kiểm chứng điều spec ghi `[?]`**; nếu fail vì SDK bọc kiểu lạ không đi theo `InnerException`, mở rộng `Find`.
  - `Graph_Retries_429_With_RetryAfter_On_Its_Own` : fake handler trả 429 kèm `Retry-After: 1` rồi 200; ghi nhận số request. Kết quả quyết định có cần thêm retry cho đường Graph hay không (nếu SDK đã tự thử lại thì chỉ ghi vào SPEC rằng R7 phần Graph đã thoả).
- [ ] **Step 2:** Chạy `--filter "FullyQualifiedName~OneDriveStorageServiceTests"`. Kỳ vọng: các test về quota/path FAIL; hai test kiểm chứng có thể PASS ngay (ghi nhận kết quả vào commit).
- [ ] **Step 3: Cài đặt** theo Interfaces. Đường dẫn cha lấy từ `driveItem.ParentReference.Path`; cache trong `Dictionary<string,int>` của instance. Gắn `RetryAfterHandler` (Task 2) vào `RangeClient`.
- [ ] **Step 4:** Chạy lại. Kỳ vọng: PASS.
- [ ] **Step 5: Commit** (`Adapter OneDrive: lay email tai khoan, bo gia dinh dung luong, chan duong dan qua 400 ky tu`).

---

### Task 4.5: Thử lại khi Graph trả 429/503 cho các lệnh gọi Graph trực tiếp

**Thêm sau khi review Task 4 phát hiện: Graph/Kiota SDK không tự thử lại 429 cho lệnh gọi Graph trực tiếp** (`GetProviderQuotaAsync`, `CreateFolderAsync`, `FindFolderIdByNameAsync`, tra đường dẫn cha ở Task 4) — chỉ `RangeClient` (tải theo range) có `RetryAfterHandler` từ Task 2. SPEC R7 không giới hạn "adapter SHALL chờ... thử lại" riêng cho RangeClient; Task 4's brief gốc có giới hạn phạm vi này, Task 4.5 đóng khoảng hở đó.

**Files:**
- Modify: `src/CleanArchCqrs.Infrastructure/Services/Storage/OneDriveStorageService.cs` (nơi dựng `GraphServiceClient` ở cả hai nhánh delegated và app-only)
- Test: `tests/CleanArchCqrs.Tests/Services/Storage/OneDriveStorageServiceTests.cs` (mở rộng)

**Interfaces:**
- Consumes: Task 2 (`RetryAfterHandler : DelegatingHandler`, đã có sẵn, không viết lại).

- [ ] **Step 1: Viết test** `GraphClient_Retries_429_Then_Succeeds_On_Direct_Calls`: dựng `GraphServiceClient` qua **đúng constructor production dùng** (không phải một pipeline rút gọn khác) với `RetryAfterHandler` chèn vào transport cuối cùng trả 429 kèm `Retry-After: 1` rồi 200 cho một lệnh Graph trực tiếp (ví dụ `Me.Drive.GetAsync`); khẳng định số request ≥ 2 và kết quả cuối cùng thành công. Thêm `GraphClient_Gives_Up_After_Max_Retries_Throws_Classified_Exception`: 429 liên tục → sau khi hết số lần thử, lỗi ném ra phải đi qua `OneDriveAuthErrorClassifier`/là `OneDriveTransientAuthException` (không phải exception thô của Kiota).
- [ ] **Step 2:** Chạy `--filter "FullyQualifiedName~OneDriveStorageServiceTests"`. Kỳ vọng: 2 test mới FAIL.
- [ ] **Step 3: Cài đặt.** Khi dựng `GraphServiceClient(credential, scopes)` ở cả nhánh delegated và app-only, truyền một `HttpClient` tuỳ biến (qua overload `GraphServiceClient(credential, scopes, httpClient)` nếu Kiota hỗ trợ, hoặc `GraphClientFactory.Create(credential, ... , httpMessageHandler)` theo API thực tế của phiên bản SDK đang dùng — đọc code hiện tại trước) mà `RetryAfterHandler` là handler ngoài cùng, `InnerHandler` là `SocketsHttpHandler` (hoặc handler mặc định Kiota tạo) như đã làm với `RangeClient` ở Task 4. Giữ nguyên mọi hành vi khác của `GraphServiceClient` (scope, credential).
- [ ] **Step 4:** Chạy lại toàn bộ `--filter "FullyQualifiedName~OneDriveStorageServiceTests|FullyQualifiedName~StorageAdapterFolderIdempotencyTests"`. Kỳ vọng: PASS, không hồi quy.
- [ ] **Step 5: Commit** (`OneDrive: gan RetryAfterHandler vao GraphServiceClient cho cac lenh goi Graph truc tiep`).

---

### Task 5: Lệnh đổi mã (nhiều tài khoản, kết nối lại) và endpoint cấu hình

**Files:**
- Modify: `src/CleanArchCqrs.Application/Features/SystemAdmin/Commands/ExchangeOneDriveCode/ExchangeOneDriveCodeCommand.cs`
- Modify: `src/CleanArchCqrs.API/Controllers/Admin/StorageProvidersController.cs`
- Test: `tests/CleanArchCqrs.Tests/SystemAdmin/ExchangeOneDriveCodeCommandHandlerTests.cs`

**Interfaces:**
- Consumes: Task 3 (`OneDriveOAuthSettings`), Task 4 (email trong `StorageQuotaDto`), Task 1 (`StorageProviderStatus`).
- Produces:
  - `record ExchangeOneDriveCodeCommand(string Code, string RedirectUri, string CodeVerifier, string? ProviderName = null, Guid? ReconnectProviderId = null)` (bỏ `ClientId`, `ClientSecret`).
  - `record ExchangeOneDriveCodeResult(bool Success, string Message, long TotalCapacityBytes = 0, long UsedCapacityBytes = 0, long AvailableCapacityBytes = 0, long LatencyMs = 0, string? AccountEmail = null, Guid? ProviderId = null)`.
  - `GET api/admin/storage-providers/onedrive/oauth-config` trả `{ configured: bool, clientId: string|null, secretExpiresOn: string|null }`, không bao giờ trả secret.

- [ ] **Step 1: Viết test** (fake `HttpMessageHandler` cho token endpoint, `IStorageServiceFactory` giả trả adapter có `AccountEmail`):
  - `New_Account_Creates_Provider_With_Email_Name_And_Root_Folder` (tên `Microsoft OneDrive (a@outlook.com)`, `RootFolderId` được đặt, `Status == Connected`, config mã hoá **chỉ** có `refresh_token`, không có `client_secret`). *(R11, R12)*
  - `Same_Email_Different_Case_Updates_Existing_Provider` (không tạo dòng mới). *(Review Focus 1)*
  - `Missing_Email_Rejects_Without_Creating_Provider`. *(R11)*
  - `Not_Configured_Returns_Failure_Without_Calling_Microsoft`. *(R5)*
  - `Token_Request_Sends_CodeVerifier_And_Uses_Consumers_Endpoint`. *(R4, R13)*
  - `Reconnect_With_Matching_Email_Replaces_Token_Keeps_Id_RootFolder_And_Reactivates` (`IsActive=true`, `Status=Connected`, không gọi `CreateFolderAsync`). *(R15)*
  - `Reconnect_With_Different_Email_Is_Rejected_And_Changes_Nothing` (thông báo chứa cả hai email). *(R15)*
  - `Failed_Exchange_Does_Not_Modify_Existing_Provider` (Microsoft trả `invalid_grant` ở lần gọi thứ hai). *(Review Focus 3)*
  - Controller: `OAuthConfig_Never_Returns_ClientSecret` (serialize kết quả, tìm chuỗi secret).
- [ ] **Step 2:** Chạy `--filter "FullyQualifiedName~ExchangeOneDriveCode"`. Kỳ vọng: FAIL.
- [ ] **Step 3: Cài đặt** theo mẫu `ExchangeGoogleDriveCodeCommand.cs:127-169` (upsert theo `AccountEmail`, `CloudDMS_Root`, `Status`). So khớp email bằng `ToLowerInvariant()`. Lưu `AccountEmail` đã chuẩn hoá thường. Khi `ReconnectProviderId` có giá trị: nạp provider đó, so email, **không** tạo mới trong mọi trường hợp. Test kết nối gọi `factory.CreateServiceFromRawConfig(OneDrive, json)`.
- [ ] **Step 4:** Chạy lại cùng `dotnet test --filter "FullyQualifiedName~LayerDependencyTests|FullyQualifiedName~EndpointAuthorizationCoverageTests"`. Kỳ vọng: PASS.
- [ ] **Step 5: Commit** (`Doi ma OneDrive theo email: nhieu tai khoan, ket noi lai, secret doc tu server`).

---

### Task 6: Worker: khoá kho khi token chết, cảnh báo, không khoá khi lỗi tạm thời

**Files:**
- Modify: `src/CleanArchCqrs.Infrastructure/Workers/StorageCapacitySyncWorker.cs`
- Modify: `src/CleanArchCqrs.Application/Features/SystemAdmin/Services/IStorageProviderAlertMonitor.cs`, `StorageProviderAlertMonitor.cs`
- Test: `tests/CleanArchCqrs.Tests/SystemAdmin/StorageCapacitySyncWorkerOneDriveTests.cs` (mẫu: `StorageCapacitySyncWorkerTests.cs`)

**Interfaces:**
- Consumes: Task 1 (exception, `OneDriveAuthIssue`, `StorageProviderStatus`).
- Produces: `Task NotifyOneDriveAuthIssueAsync(Guid? providerId, OneDriveAuthIssue issue, CancellationToken ct = default)` thêm vào `IStorageProviderAlertMonitor`; gửi qua `ISystemNotifier` với `NotificationType.StorageProviderAlert` tới admin (dùng `GetActiveSystemAdminsAsync` có sẵn).

- [ ] **Step 1: Viết test** (`ProcessAsync` là public):
  - `Reauth_Once_Does_Not_Lock_Provider`; `Reauth_Twice_Locks_Provider` (`IsActive=false`, `Status=ReconnectRequired`, đúng một thông báo). *(R6, R16 loại A)*
  - `Success_Between_Failures_Resets_Counter`.
  - `AppConfig_Error_Notifies_Once_Per_24h_And_Never_Locks_Providers`. *(R16 loại B)*
  - `Transient_And_Unknown_Never_Lock_And_Keep_LastSyncAt`. *(R16 loại C, D)*
  - `Locked_Provider_Is_Skipped_On_Next_Run`; `LastSyncAt_Only_Updates_On_Success`.
  - `UpdateStorageProvider_Name_Only_Does_Not_Reactivate_Locked_Provider` (đặt trong test của `UpdateStorageProviderCommand`). *(Review Focus 5)*
- [ ] **Step 2:** Chạy `--filter "FullyQualifiedName~StorageCapacitySyncWorkerOneDriveTests"`. Kỳ vọng: FAIL.
- [ ] **Step 3: Cài đặt.** Trong `catch (Exception ex)` của worker: `var auth = OneDriveAuthException.Find(ex)` rồi chọn theo loại. Bộ đếm `ConcurrentDictionary<Guid,int>` và mốc thông báo `ConcurrentDictionary<string,DateTime>` là field của worker. Trước khi chốt `IsActive=false` **đọc** `QuotaRehomeService` và `QuotaAllocationService:525` để xác nhận kho không hoạt động còn file không gây hành vi ngoài ý muốn; nếu có, ghi vào commit và dừng hỏi người dùng thay vì tự đổi hướng.
- [ ] **Step 4:** Chạy lại. Kỳ vọng: PASS.
- [ ] **Step 5: Commit** (`Worker dong bo: khoa kho OneDrive khi refresh token chet, khong khoa khi loi tam thoi`).

---

### Task 7: Lỗi nghiệp vụ rõ ràng ở API

**Files:**
- Modify: `src/CleanArchCqrs.API/Middleware/GlobalExceptionHandlerMiddleware.cs`
- Test: mở rộng `tests/CleanArchCqrs.Tests/Middleware/GlobalExceptionHandlerMiddlewareTests.cs` (đã có; theo đúng cách dựng hiện tại)

**Interfaces:**
- Consumes: Task 1, Task 4 (`OneDrivePathTooLongException`).

- [ ] **Step 1: Viết test:** `Reauth_Maps_To_409_With_Code_STORAGE_RECONNECT_REQUIRED`, `AppConfig_Maps_To_503_With_Code_STORAGE_APP_CONFIG_INVALID`, `Transient_Maps_To_503_With_RetryAfter_Header`, `PathTooLong_Maps_To_400`, `Body_Does_Not_Contain_Exception_Message_Of_Inner_Http_Error`, `Other_Exceptions_Still_Map_To_500` (hồi quy). Dạng body theo đúng cách middleware đang trả lỗi (đọc file trước, không phát minh khuôn mới).
- [ ] **Step 2:** Chạy `--filter "FullyQualifiedName~GlobalExceptionHandlerMiddlewareTests"`. Kỳ vọng: các test OneDrive mới FAIL, test cũ vẫn PASS.
- [ ] **Step 3: Cài đặt** nhánh ánh xạ dùng `OneDriveAuthException.Find(ex)`.
- [ ] **Step 4:** Chạy lại + toàn bộ `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj`. Kỳ vọng: PASS.
- [ ] **Step 5: Commit** (`API tra loi nghiep vu ro rang khi kho OneDrive can ket noi lai thay vi 500`).

---

### Task 8: Frontend: PKCE, state và API

**Files:**
- Create: `Cloud-DMS-FE/src/features/system-admin/utils/oauthPkce.ts`
- Modify: `.../api/systemAdminCommands.ts` (`exchangeOneDriveCodeApi`, thêm `getOneDriveOAuthConfigApi`), `.../components/OneDriveOAuthCallback.tsx`
- Test: `.../utils/oauthPkce.test.ts`, `.../components/OneDriveOAuthCallback.test.tsx`

**Interfaces:**
- Produces:
  - `createPkcePair(): Promise<{ verifier: string; challenge: string }>` (verifier 43–128 ký tự `[A-Za-z0-9-._~]`, challenge = base64url(SHA-256(verifier)), không có `=`).
  - `randomState(): string` (≥ 32 ký tự ngẫu nhiên).
  - `getOneDriveOAuthConfigApi(): Promise<{ configured: boolean; clientId: string | null; secretExpiresOn: string | null }>`.
  - `exchangeOneDriveCodeApi(payload: { code: string; redirectUri: string; codeVerifier: string; providerName?: string; reconnectProviderId?: string })` trả `{ success, message, totalCapacityBytes, usedCapacityBytes, availableCapacityBytes, latencyMs, accountEmail?, providerId? }`.
  - Callback page gửi `window.opener.postMessage({ type: 'ONEDRIVE_AUTH_CODE', code, state }, window.location.origin)` (thay `'*'`).

- [ ] **Step 1: Viết test:** `createPkcePair` cho vector đã biết (verifier `dBjftJeZ4CVP-mB92K27uhbUJU1p1r_wW1gFWFOEjXk` → challenge `E9Melhoa2OwvFrEMTJguCHaoeK1t8URWbuGJSstw-cM` theo RFC 7636 phụ lục B; cho phép tiêm verifier để test); `randomState_Is_Unique_And_Long_Enough`; callback: `Posts_Code_And_State_To_Opener_Origin_Only`, `Error_Query_Posts_ONEDRIVE_AUTH_ERROR`.
- [ ] **Step 2:** `npx vitest run src/features/system-admin/utils/oauthPkce.test.ts src/features/system-admin/components/OneDriveOAuthCallback.test.tsx`. Kỳ vọng: FAIL.
- [ ] **Step 3: Cài đặt** bằng `crypto.subtle.digest`. Không thêm thư viện.
- [ ] **Step 4:** Chạy lại + `npm.cmd run lint`. Kỳ vọng: PASS, tsc sạch.
- [ ] **Step 5: Commit** ở repo FE (`Them PKCE va state cho luong dang nhap Microsoft`).

---

### Task 9: Frontend: nút "Đăng nhập Microsoft" thay biểu mẫu OneDrive

**Files:**
- Create: `.../components/OneDriveConnectSection.tsx`
- Modify: `.../components/ConnectProviderModal.tsx` (xoá state/handler/giao diện OneDrive cũ: `msClientId`, `msClientSecret`, `msTenantId`, `msRefreshToken`, `msUserEmail`, `oneDriveInputMode`, `oneDriveJson`, `handleMicrosoftLogin`, effect `ONEDRIVE_AUTH_CODE`, nhánh OneDrive trong `getEffectiveConfigJson`/`handleTestConnection`)
- Test: `.../components/OneDriveConnectSection.test.tsx`

**Interfaces:**
- Consumes: Task 8.
- Produces: `OneDriveConnectSection: React.FC<{ providerName?: string; onSuccess: (message: string) => void; reconnect?: { providerId: string; accountEmail: string | null } }>`.

- [ ] **Step 1: Viết test** (mock `../api/systemAdminCommands`, `window.open` và `postMessage` như `ConnectProviderModal.s3.test.tsx`):
  - `Shows_Not_Configured_Message_And_No_Button_When_Server_Not_Configured`; `Renders_No_Secret_Or_Json_Inputs` (không có ô nhập secret, tenant, refresh token, JSON). *(R5)*
  - `Login_Click_Opens_Consumers_Authorize_Url_With_State_And_Code_Challenge` (URL chứa `/consumers/`, `code_challenge_method=S256`, `state`, không chứa `client_secret`).
  - `Ignores_Message_When_State_Mismatch_And_Does_Not_Call_Exchange`. *(R4)*
  - `Same_Code_Posted_Twice_Calls_Exchange_Once`. *(Review Focus 3)*
  - `Reconnect_Mode_Sends_reconnectProviderId_And_Shows_Expected_Email`.
  - `Success_Calls_onSuccess_With_Email_In_Message`.
- [ ] **Step 2:** `npx vitest run src/features/system-admin/components/OneDriveConnectSection.test.tsx`. Kỳ vọng: FAIL.
- [ ] **Step 3: Cài đặt** theo mẫu luồng Google trong `ConnectProviderModal.tsx:79-143` (state, `lastCodeRef`, `postMessage`), `state` + `verifier` giữ trong `useRef` của component (không đưa ra `localStorage`). Sau đó dọn `ConnectProviderModal` và chạy `npx vitest run src/features/system-admin/components/ConnectProviderModal.s3.test.tsx` để bảo đảm S3 không vỡ.
- [ ] **Step 4:** Chạy lại cả hai file test + `npm.cmd run lint`. Kỳ vọng: PASS.
- [ ] **Step 5: Commit** (FE: `OneDrive: chi con nut dang nhap Microsoft, bo o nhap secret va JSON`).

---

### Task 10: Frontend: trạng thái, cảnh báo sớm, nút "Kết nối lại"

**Files:**
- Create: `.../utils/oneDriveHealth.ts`, `.../components/ReconnectOneDriveModal.tsx`
- Modify: `.../views/StorageProvidersView.tsx` (quanh dòng 211 và 310), `.../types/systemAdmin.dto.ts` nếu thiếu trường
- Test: `.../utils/oneDriveHealth.test.ts`, `.../views/StorageProvidersView.onedrive.test.tsx`

**Interfaces:**
- Consumes: Task 8, 9.
- Produces: `getOneDriveHealth(p: { type: string | number; isActive?: boolean; status?: string; lastSyncAt?: string }, now?: Date): 'ok' | 'stale' | 'reconnect'` (`reconnect` khi `status === 'ReconnectRequired'`; `stale` khi đang bật và `lastSyncAt` cách `now` hơn 60 ngày; còn lại `ok`; chỉ áp dụng cho OneDrive).

- [ ] **Step 1: Viết test:** `Reconnect_When_Status_ReconnectRequired`, `Stale_At_61_Days_But_Ok_At_59`, `Ok_For_Google_Even_If_Old`, `Banner_Shows_For_Stale_OneDrive_With_Reconnect_Button`, `Reconnect_Button_Opens_Modal_With_Provider_Id_And_Email`, `Secret_Expiring_In_Under_30_Days_Shows_System_Banner` (từ `getOneDriveOAuthConfigApi().secretExpiresOn`), `Locked_Provider_Row_Shows_Reconnect_Required_Label`.
- [ ] **Step 2:** `npx vitest run src/features/system-admin/utils/oneDriveHealth.test.ts src/features/system-admin/views/StorageProvidersView.onedrive.test.tsx`. Kỳ vọng: FAIL.
- [ ] **Step 3: Cài đặt.** `ReconnectOneDriveModal` bọc `OneDriveConnectSection` với prop `reconnect`; sau khi thành công gọi lại `fetchProviders` đang có trong view.
- [ ] **Step 4:** Chạy lại + `npm.cmd test` (toàn bộ) + `npm.cmd run lint`. Kỳ vọng: PASS.
- [ ] **Step 5: Commit** (FE: `Hien canh bao som va nut Ket noi lai cho kho OneDrive`).

---

### Task 11: Hướng dẫn cấu hình và kiểm tra tổng

**Files:**
- Modify: `scripts/dev/README.md` (README hiện **chưa có** mục cấu hình OAuth nào, kể cả `GoogleDriveOAuth`; thêm mục mới "Kết nối OneDrive" gồm `OneDriveOAuth:ClientId`, `OneDriveOAuth:ClientSecret`, `OneDriveOAuth:SecretExpiresOn`, lệnh `dotnet user-secrets set ... --project src/CleanArchCqrs.API`, hướng dẫn tạo app Entra: loại tài khoản có "Personal Microsoft accounts", redirect URI `https://localhost:8443/oauth/onedrive/callback`, quyền `Files.ReadWrite`, `User.Read`, `offline_access`)
- Modify: `SPEC.md` (đánh dấu Đợt 1 đã triển khai chỉ sau khi Step 3 xong)

- [ ] **Step 1:** Chạy toàn bộ: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj`, `dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj`; ở FE `npm.cmd test` và `npm.cmd run lint`. Kỳ vọng: tất cả PASS (số test phải tăng so với trước; ghi con số vào commit).
- [ ] **Step 2: Viết README** theo giọng và định dạng các bước đánh số hiện có; không đưa giá trị thật.
- [ ] **Step 3: Kiểm thử tay với tài khoản thật** (chỉ làm được khi có app Entra, Q6): (a) kết nối `a@…` rồi `b@…` thấy hai kho; (b) đăng nhập lại `a@…` không tạo kho thứ ba; (c) upload một file nhỏ và một file >100 MiB vào kho OneDrive rồi tải về đúng nội dung; (d) thu hồi quyền ở trang tài khoản Microsoft, chờ hai chu kỳ worker (hoặc gọi `ProcessAsync` hai lần) rồi xác nhận kho bị khoá và nút "Kết nối lại" hoạt động; (e) đối chiếu từng mục `[?]` của SPEC §7, ghi kết quả thật. Mục nào chưa chạy được thì ghi "chưa kiểm chứng", không ghi "đã xác nhận".
- [ ] **Step 4: Commit** (`Huong dan cau hinh OneDriveOAuth va ghi nhan ket qua kiem tra Dot 1`).

---

## Self-review: độ phủ spec

| Yêu cầu | Task | | Yêu cầu | Task |
|---|---|---|---|---|
| R1 lưu token xoay vòng | 2, 3 | | R11 email, upsert, thư mục gốc | 4, 5 |
| R4 state, PKCE | 8, 9 (server nhận verifier: 5) | | R12 config chỉ `refresh_token` | 3, 5 |
| R5 secret phía server | 3, 5, 9 | | R13 endpoint `consumers` | 2, 5, 9 |
| R6 khoá kho | 6 | | R14 cảnh báo sớm | 10 |
| R7 thử lại 429 | 2, 4 | | R15 kết nối lại | 5, 9, 10 |
| R8 đường dẫn 400 | 4, 7 | | R16 phân loại lỗi | 1, 2, 6, 7 |
| R9 quota không đoán | 4 | | R10 test cho từng mục | mỗi task |

**Không nằm trong plan này (cố ý):** R2, R3 (Đợt 2); nhánh app-only (G10); widget upload riêng (Q5).

**Điểm phụ thuộc cần người quyết:** Task 6 Step 3 (hệ quả của `IsActive=false` với kho còn file) và Task 4 Step 1 (kết quả hai test kiểm chứng Graph có thể làm đổi phạm vi R7).
