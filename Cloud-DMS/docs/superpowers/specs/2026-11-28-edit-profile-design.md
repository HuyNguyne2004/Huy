# Chức năng Edit Profile

- **Ngày:** 2026-11-28
- **Phạm vi:** Backend `Cloud-DMS` (cả DMS API và Auth API) và Frontend `Cloud-DMS-FE`
- **Nhánh backend:** `feature/edit-profile`
- **Liên quan:** `2026-11-08-sso-auth-port-design.md` — kiến trúc Kong + Auth service, vẫn hiệu lực và không thay đổi.

## 1. Mục tiêu và lý do

`ProfileView.tsx` đã có form đầy đủ nhưng không lưu được gì: `handleUpdateUserProfile` ở `UserPortal.tsx:512` chỉ gọi `setCurrentUser(...)`, nên reload trang là mất sạch. Avatar dùng `URL.createObjectURL` nên URL blob chết theo tab. Nút 2FA chỉ hiện toast rồi không làm gì.

Việc này làm trang profile hoạt động thật: lưu được thông tin hiển thị, đổi được mật khẩu, và bật được 2FA bằng ứng dụng authenticator.

## 2. Phạm vi

### Trong phạm vi

| Nhóm | Nội dung |
|---|---|
| Thông tin hiển thị | `FirstName`, `LastName`, `PhoneNumber` (đã có trong DB) + `JobTitle`, `Location`, `Timezone` (thêm mới) |
| Mật khẩu | Người dùng tự đổi mật khẩu của mình, có xác minh mật khẩu hiện tại |
| 2FA | TOTP qua ứng dụng authenticator: bật, xác nhận, tắt |
| Login | Chuyển thành hai bước khi tài khoản đã bật 2FA |
| Khôi phục 2FA | SystemAdmin tắt 2FA hộ người dùng mất thiết bị |

### Ngoài phạm vi

- **Avatar.** Không lưu ảnh đại diện. Nút upload hiện tại phải chuyển thành trạng thái disabled kèm nhãn rõ ràng, không được giả vờ hoạt động.
- **Đổi email.** Email là định danh đăng nhập, nằm ở cả hai database, nên đổi email là thao tác cross-service riêng biệt.
- **Recovery code.** Người dùng mất thiết bị thì đi đường admin, không có mã dự phòng tự phục hồi.
- **Người khác sửa profile của mình.** Chỉ self-service. `PUT /api/admin/users/{id}` giữ nguyên không đụng tới.

### Anti-goals

Những điều khiến việc này thất bại dù code chạy được:

- Endpoint quản lý mật khẩu hoặc 2FA bị lọt thành anonymous ở gateway.
- Người dùng bật 2FA rồi mất thiết bị và không còn đường nào vào lại tài khoản.
- Form profile cho sửa `IsActive`, `Email`, `TenantId`, `DepartmentId` hoặc role — đó là leo thang quyền.
- Brute-force được mã TOTP 6 số vì endpoint xác thực bước hai không bị giới hạn tần suất, hoặc vì bộ đếm reset được bằng cách làm lại bước một.
- Login bằng Google bỏ qua được 2FA, khiến 2FA vô nghĩa với mọi tài khoản có liên kết Google.

## 3. Trạng thái hiện tại

### DMS API

| Thành phần | Trạng thái |
|---|---|
| `GET /api/me` → `MeDto` | Có. Trả `UserId`, `Email`, `FirstName`, `LastName`, `Role`, `Roles`, `TenantId`, `DepartmentId`, `Permissions`. **Không có `PhoneNumber`** |
| Endpoint ghi profile cho chính mình | **Chưa có** |
| `User.UpdateProfile(firstName, lastName, phoneNumber)` | Có sẵn trong entity, chưa nơi nào gọi |
| `PUT /api/admin/users/{id}` | Có, policy `system.manage`. Handler **không** bump `AuthorizationVersion` |
| `AuthIdentityClient` | Có. Gọi Auth `internal/identities/*` qua mTLS, đã truyền plaintext `newPassword` cho `reset-password` |

### Auth API

| Thành phần | Trạng thái |
|---|---|
| `AuthIdentity` | Có `PasswordHash`, `SessionGeneration`, `Version`. **Không có field 2FA nào** |
| Authentication scheme | **Chỉ có** `ServiceCertificateAuthentication` (mTLS) cho `internal/*`. Không có scheme JWT cho người dùng |
| Đổi mật khẩu self-service | **Chưa có.** Chỉ có `internal/identities/reset-password` (mTLS, admin reset) |
| 2FA | **Không tồn tại ở bất kỳ tầng nào** |

### Gateway

Route `auth-public` (`paths: ["/api/auth"]`) trong `Gateway/kong.yml.template` **không bật plugin `jwt`**. Mọi thứ dưới `/api/auth` là anonymous. Plugin `jwt` chỉ có trên route `dms-api` (`/api/`) và các route upload part.

### Guardrail

`EndpointAuthorizationCoverageTests` chỉ quét assembly `CleanArchCqrs.API` (qua `typeof(CleanArchCqrs.API.Controllers.FilesController).Assembly`), **không quét** `CloudDms.Auth.API`. Endpoint mới có `[Authorize]` ở DMS sẽ pass mà không cần sửa `AnonymousAllowlist` hay `ExpectedAllowlistCount`.

### Chỗ tài liệu đã lỗi thời

`CLAUDE.md` ghi `CleanArchCqrs.API/Controllers/AuthController.cs` là proxy public cho 7 endpoint auth. Comment trong `EndpointAuthorizationCoverageTests` nói file đó giờ là byte ngẫu nhiên, không gì tham chiếu tới, và Kong đưa `/api/auth` thẳng về Auth service. Thiết kế này theo code, không theo `CLAUDE.md`.

## 4. Ràng buộc

- Hai service **không ghi bảng của nhau**. Thông tin hiển thị thuộc DMS DB; mật khẩu và 2FA thuộc Auth DB.
- Auth API **không tự migrate** khi khởi động, khác với DMS API. Migration Auth DB phải chạy tay.
- Redis lỗi thì **fail closed**, không có đường fallback.
- `Database:InitializeOnStartup` không được bật để lách migration.

Ba ràng buộc sau phát hiện khi trace code, và chúng định hình phần lớn thiết kế bên dưới:

- **`AuthIdentityClient.MutateAsync` không dùng lại được cho 2FA.** Nó trả `Task` không có payload, không đọc response body, bắt buộc `operationId`, và mọi lỗi đều thành `SecurityUnavailableException`. Đó là đường outbox fire-and-verify cho provisioning. Endpoint `2fa/enroll` phải trả secret ngay, `confirm` và `DELETE` phải trả đúng/sai ngay, nên cần **đường gọi đồng bộ mới** trên client: đọc được response body, map lỗi riêng, không qua outbox.
- **`PendingOperationId` là bẫy khoá tài khoản.** `LoginCommandHandler` ném `SecurityUnavailableException` (503) khi `AuthIdentity.PendingOperationId` khác `null`. Các thao tác profile **không được** set cờ này: cờ mắc lại nghĩa là người dùng không login được nữa, hậu quả nặng hơn hẳn việc thao tác thất bại.
- **`AuthSecurityGuard` không phải rate limiter.** Nó là một dòng lease/mutex (`LeaseId`, `LeaseOwner`, `LeaseExpiresAt`) điều phối mutation với recovery. Rate limiter thật là `RedisLoginAttemptStore` + `Security/Scripts/complete-login.lua`, khoá theo HMAC email, cứng 5 lần sai mỗi cửa sổ 30 phút, và dòng 29 của script **xoá key khi mật khẩu đúng**. Không được coi nó là lớp bảo vệ cho bước xác thực TOTP.

## 5. Các cách đã cân nhắc

Điểm phân nhánh duy nhất là **chỗ đặt các endpoint cần biết người gọi là ai**: đổi mật khẩu, bật/tắt 2FA. Phần `PUT /api/me` cho thông tin hiển thị chỉ có một cách hợp lý nên không có lựa chọn.

| Cách | Nội dung | Đánh đổi |
|---|---|---|
| **A — DMS làm cổng, Auth giữ dữ liệu** (đã chọn) | Endpoint người dùng gọi nằm ở `MeController` của DMS. DMS xác thực JWT bằng `KongTokenAuthenticationHandler`, lấy `UserId`, rồi gọi Auth qua `AuthIdentityClient` tới endpoint `internal/identities/*` mới | Endpoint ngữ nghĩa thuộc Auth lại nằm ở DMS; mỗi thao tác thêm một hop mạng |
| B — Auth tự verify access token | Thêm scheme JWT thứ hai vào Auth service, thêm Kong route `/api/auth/me` bật plugin `jwt` với `regex_priority` cao hơn `auth-public` | Nếu route mới không thắng `auth-public` thì endpoint quản lý mật khẩu thành anonymous. Guardrail không quét Auth API nên không test nào chặn được lỗi này |
| C — Lai | Đổi mật khẩu đặt trên `auth-public` tự chứng minh bằng mật khẩu hiện tại; 2FA đi qua DMS như A | Hai thao tác cùng nhóm dùng hai cơ chế khác nhau, tốn thời gian hiểu khi bảo trì |

Chọn **A** vì nó dùng lại hai thứ đã chạy được là `KongTokenAuthenticationHandler` và `AuthIdentityClient`, không chạm vào gateway — chỗ dễ sai nhất mà không có test bảo vệ. Việc DMS xử lý plaintext mật khẩu không phải phát sinh mới: `AuthIdentityClient` đã truyền `newPassword` cho `reset-password` từ trước.

## 6. Thiết kế

### 6.1 Thông tin hiển thị — `PUT /api/me`

Thêm 3 cột vào bảng `Users` của DMS DB, đều nullable:

| Cột | Kiểu | Ghi chú |
|---|---|---|
| `JobTitle` | `varchar(100)` | |
| `Location` | `varchar(100)` | |
| `Timezone` | `varchar(64)` | IANA timezone id |

`User.UpdateProfile()` mở rộng để nhận thêm 3 tham số này.

Endpoint `PUT /api/me` nhận đúng 6 field sửa được. Request body **không chứa** `Email`, `IsActive`, `TenantId`, `DepartmentId` hay role — không phải chỉ bỏ qua, mà không có trong contract. Handler lấy `UserId` từ `ICurrentUserService`, không bao giờ từ body.

Validation bằng FluentValidation: `FirstName` và `LastName` bắt buộc, trim, tối đa 100 ký tự. `PhoneNumber` tùy chọn, rỗng thì lưu `null`. `Timezone` phải tra được bằng `TimeZoneInfo.FindSystemTimeZoneById`.

Không bump `AuthorizationVersion`. Handler admin hiện tại cũng không bump khi sửa tên và phone, nên thao tác này không làm mất hiệu lực snapshot quyền trong Redis.

`MeDto` mở rộng thêm `PhoneNumber` và 3 field mới, để frontend đọc lại được sau khi lưu.

### 6.2 Đổi mật khẩu

`POST /api/me/password` ở DMS, body gồm `currentPassword` và `newPassword`. DMS chuyển tiếp qua **đường đồng bộ mới** của `AuthIdentityClient` tới endpoint `internal/identities/change-password` của Auth, không qua outbox và không set `PendingOperationId`.

Auth kiểm `currentPassword` với `PasswordHash` hiện tại, ghi hash mới, rồi **bump `SessionGeneration`**.

Bump `SessionGeneration` huỷ **toàn bộ** session của người dùng, kể cả session đang gọi. Frontend phải điều hướng về trang login sau khi đổi mật khẩu thành công, kèm thông báo rõ lý do.

Điều kiện không đổi được mật khẩu là **`PasswordHash == null`**, không phải "tài khoản Google" — một tài khoản có thể vừa có mật khẩu vừa có liên kết Google, và tài khoản đó đổi mật khẩu được bình thường. Endpoint trả lỗi có mã riêng cho trường hợp `null`, và frontend ẩn form dựa trên đúng cờ này.

Thao tác này cần bộ đếm số lần sai riêng để không thành kênh thử mật khẩu. Không dùng `AuthSecurityGuard` cho việc đó (xem §4).

### 6.3 2FA TOTP

Bảng mới trong Auth DB:

| Cột | Kiểu | Ghi chú |
|---|---|---|
| `UserId` | `char(36)` | Khoá chính, tham chiếu `AuthIdentity` |
| `SecretEncrypted` | `varbinary` | Secret TOTP, mã hoá at-rest |
| `IsConfirmed` | `bool` | `false` khi vừa enroll, `true` sau khi xác nhận |
| `LastUsedStep` | `bigint` | Chống dùng lại cùng một mã |
| `CreatedAt`, `ConfirmedAt` | `datetime` | |

Secret **không được lưu dạng thô**. Khoá mã hoá lấy qua `IOptions<T>` và user-secrets, không hardcode, không ghi vào `appsettings`.

Tham số TOTP theo chuẩn để tương thích Google Authenticator và Authy: 6 chữ số, chu kỳ 30 giây, SHA1. Khi xác thực, chấp nhận lệch một bước trước và sau để bù sai giờ thiết bị. `LastUsedStep` chặn việc dùng lại mã vừa dùng trong cùng cửa sổ.

Ba endpoint ở DMS, đều chuyển tiếp xuống Auth qua `AuthIdentityClient`:

| Endpoint | Hành vi |
|---|---|
| `POST /api/me/2fa/enroll` | Auth sinh secret mới, lưu `IsConfirmed=false`, trả về secret dạng base32 và URI `otpauth://` để frontend render QR |
| `POST /api/me/2fa/confirm` | Body có `totpCode`. Auth xác thực mã theo secret đang chờ; đúng thì đặt `IsConfirmed=true` |
| `DELETE /api/me/2fa` | Body có `totpCode`. Auth xác thực rồi xoá bản ghi |

Chỉ bản ghi `IsConfirmed=true` mới chặn login. Enroll xong mà chưa confirm thì login vẫn một bước như cũ — tránh tình trạng người dùng tự khoá mình ra ngoài vì quét QR lỗi.

Tắt 2FA yêu cầu `totpCode` thay vì mật khẩu, vì tài khoản không có `PasswordHash` thì không có gì để nhập.

Ba endpoint này dùng **đường đồng bộ mới** của `AuthIdentityClient`, không qua outbox, không set `PendingOperationId`.

Người dùng tự bật hoặc tự tắt 2FA thì **không** bump `SessionGeneration` — họ vừa chứng minh danh tính bằng mã hợp lệ, không có lý do để đăng xuất họ khỏi các thiết bị khác.

### 6.4 Frontend đọc trạng thái mật khẩu và 2FA ở đâu

Hai thông tin `twoFactorEnabled` và "tài khoản có `PasswordHash` hay không" đều nằm ở Auth DB, còn `GetMeQueryHandler` chỉ đọc bảng `Users` của DMS.

Thêm **endpoint riêng** cho trang profile, không mở rộng `GET /api/me`. Lý do: `GET /api/me` nằm trên đường bootstrap của toàn bộ ứng dụng; thêm một hop sang Auth vào đó nghĩa là Auth lỗi thì không vào được app, trong khi hiện tại chỉ trang profile cần hai thông tin này.

Trang profile chấp nhận thêm một lần fetch khi mở.

### 6.5 Login hai bước

`POST /api/auth/login` giữ nguyên contract khi tài khoản chưa bật 2FA.

Khi `AuthIdentity` có bản ghi 2FA `IsConfirmed=true`, login **không** trả access token hay set refresh cookie. Nó trả `202`, và đặt `pendingToken` vào một **cookie HttpOnly TTL ngắn** (5 phút).

`pendingToken` là giá trị ngẫu nhiên lưu trong security Redis, map tới `UserId`. Dùng Redis thay vì JWT để huỷ được ngay khi đã dùng và để tận dụng mô hình fail-closed đã có.

Đặt `pendingToken` vào cookie HttpOnly chứ **không** trả trong body hay query string. Nó là bằng chứng danh tính dở dang; nằm trong URL thì vào history trình duyệt, header referrer và log, còn nằm trong JS thì lộ theo mọi lỗ XSS. Cookie cũng là cách duy nhất dùng được cho luồng Google ở §6.6, nên một cơ chế phục vụ cả hai luồng.

`POST /api/auth/login/2fa` đọc `pendingToken` từ cookie và `totpCode` từ body. Đúng thì trả access token, set refresh cookie hệt login một bước, xoá `pendingToken` khỏi Redis và xoá cookie pending. Endpoint nằm dưới prefix `/api/auth` nên chạy trên route `auth-public` sẵn có, không cần thêm route Kong. Vì nó cookie-driven, endpoint phải có `CsrfFilter` như `login` và `refresh`.

Cookie pending dùng lại nguyên pattern của `RefreshCookieWriter`: một writer song song với cùng bộ options (`HttpOnly`, `Secure`, `SameSite=Lax`, `Path="/api/auth"`, `IsEssential`), chỉ khác `Expires` ngắn hơn. Không cần cơ chế mới. Hai điều kiện then chốt đều đã thoả sẵn nhờ bộ options đó:

- `Path="/api/auth"` khiến trình duyệt tự gửi cookie tới `POST /api/auth/login/2fa`, nên trang frontend không cần đọc gì — và không đọc được, vì cookie là `HttpOnly`.
- `SameSite=Lax` cho phép đặt cookie trong redirect top-level từ Google về, và vẫn gửi cookie trong POST same-site từ trang nhập mã.

#### Giới hạn tần suất cho bước hai

Mã 6 số chỉ có một triệu khả năng, nên bước hai không có giới hạn tần suất thì vô nghĩa. Nhưng **không dùng được** bộ đếm login hiện có: nó khoá theo HMAC email và `complete-login.lua` xoá key khi mật khẩu đúng, nên kẻ đã biết mật khẩu chỉ cần làm lại bước một để lấy bộ đếm sạch và `pendingToken` mới, rồi thử tiếp không giới hạn.

Thiết kế: **bộ đếm riêng, khoá theo `UserId`**, tồn tại độc lập với `pendingToken` và **không** bị bước một reset. Hết số lần thử cho phép thì khoá identity theo cửa sổ thời gian, theo cùng hình dạng lockout của mật khẩu. Phát lại `pendingToken` không làm bộ đếm này về không.

Thêm script và store mới bên cạnh, **không sửa `complete-login.lua` hay `RedisLoginAttemptStore`**. Hai chỗ đó có invariant hardcode (`count > 5`, `count != 5`, và throw `SecurityUnavailableException` khi shape trả về lạ), nên sửa vào đường mật khẩu đang chạy được rủi ro hơn nhiều so với dựng một bộ đếm song song.

### 6.6 Login bằng Google cũng phải qua 2FA

`CompleteGoogleLoginCommandHandler` hiện gọi `sessions.CreateAsync` ở **bốn** chỗ (dòng 62, 79, 94, 143) và trả token ngay, nên 2FA bị bỏ qua hoàn toàn.

Không thêm `if` vào từng call site. Bốn call site ứng với bốn chế độ khác nhau, và một chế độ thêm vào sau này mà quên kiểm thì lỗ mở lại mà không ai thấy.

Chokepoint cần dùng **đã tồn tại**: cả hai overload `IAuthSessionService.CreateAsync` đều dồn vào `AuthSessionService.CreateCoreAsync` (dòng 18-19). Mọi đường tạo session đi qua đó — login mật khẩu, bốn call site Google, accept invitation. Bên trong nó đã có đúng hình dạng cần cho một cổng bảo mật: row lock `SELECT ... FOR UPDATE` trên identity, check `PendingOperationId`, check `IsActive`/`Ready`, và check `expectedIdentity` khớp `Version` cùng `SessionGeneration`.

Cổng 2FA đặt **trong `CreateCoreAsync`**, ngay sau khi identity được load dưới row lock. Bốn call site Google khi đó được bao phủ **theo cấu trúc**, không theo quy ước, và trạng thái 2FA đọc ra nhất quán vì row đang bị lock.

Bước hai vẫn phải tạo được session thật, nên `CreateCoreAsync` cần một tham số tường minh báo "2FA đã thoả". Mặc định là **chưa thoả**, nên mọi caller hiện có bị chặn và chỉ handler của `login/2fa` truyền cờ. Đây đúng triết lý đã có ở `IAuthSessionService`: overload hai tham số để default implementation **throw** `SecurityUnavailableException`, kèm comment nêu rõ legacy implementer không được âm thầm bỏ qua bằng chứng mật khẩu.

Vì luồng Google là redirect trình duyệt chứ không phải gọi API, nó không dùng được phản hồi `202`. Thay vào đó, khi identity có 2FA đã xác nhận, `callback` tạo `pendingToken` trong Redis, đặt cookie HttpOnly như §6.5, rồi **redirect sang một trang nhập mã của frontend** thay vì vào thẳng ứng dụng.

Trang đó gọi đúng `POST /api/auth/login/2fa` của luồng mật khẩu — không có endpoint riêng cho Google, vì cookie đã mang danh tính.

Trường hợp Google tự liên kết tài khoản khi email đã được xác minh và khớp tài khoản sẵn có cũng phải qua cổng này, vì đó là một đường tạo session.

### 6.7 SystemAdmin tắt 2FA hộ

Endpoint ở DMS với policy `system.manage`, chuyển tiếp xuống Auth để xoá bản ghi 2FA của `userId` chỉ định. Ghi `AuditLog` cho mỗi lần dùng.

Thao tác này **bump `SessionGeneration`**, khác với người dùng tự tắt ở §6.3. Đây là đường dùng khi thiết bị đã mất, nên phải giả định thiết bị đó đang ở tay người khác: nếu có session còn sống từ thiết bị đó, tắt 2FA mà không huỷ session nghĩa là mở cửa cho đúng kẻ mà đường khôi phục này đang phòng.

Đây là đường khôi phục duy nhất, nên việc xác minh danh tính người yêu cầu diễn ra ngoài hệ thống.

## 7. Thay đổi database

Hai migration độc lập, trên hai database khác nhau:

| Database | Nội dung |
|---|---|
| DMS MySQL (3307) | Thêm 3 cột nullable vào `Users` |
| Auth MySQL (3308) | Tạo bảng 2FA |

Cả hai `DesignTime*DbContextFactory` đều bắt buộc truyền connection string tường minh: `CLOUD_DMS_MIGRATION_CONNECTION` cho DMS, `--connection` cho Auth. Lệnh đầy đủ trong `scripts/dev/README.md`.

Auth API không tự migrate khi khởi động, nên bỏ bước migration Auth DB sẽ gây 503 lúc login.

## 8. Thay đổi frontend

| Chỗ | Việc |
|---|---|
| `UserPortal.tsx:512` | `handleUpdateUserProfile` gọi `PUT /api/me` thật, thay cho `setCurrentUser` cục bộ |
| `ProfileView.tsx` | Form thông tin lưu thật; ô `Email` chuyển readonly; nút avatar disabled kèm nhãn nêu rõ chưa hỗ trợ |
| `ProfileView.tsx` | Thêm form đổi mật khẩu ba ô; ẩn hẳn với tài khoản Google SSO |
| `ProfileView.tsx` | Thay toast 2FA giả bằng luồng thật: QR, ô nhập mã xác nhận, nút tắt |
| `ProfileView.tsx` | Gọi endpoint trạng thái ở §6.4 khi mở trang, để biết có `PasswordHash` và 2FA đang bật hay không |
| Luồng login mật khẩu | Xử lý phản hồi `202`: hiện ô nhập mã rồi gọi `/api/auth/login/2fa`. Không đọc `pendingToken` — nó nằm trong cookie HttpOnly |
| Trang nhập mã 2FA | Route mới, dùng chung cho cả hai luồng. Google `callback` redirect tới đây; luồng mật khẩu cũng điều hướng tới đây sau `202` |
| Sau khi đổi mật khẩu | Điều hướng về login kèm thông báo nêu rõ lý do bị đăng xuất |
| `user.types.ts` | `UserProfile` bỏ các field không có backend, hoặc đánh dấu rõ là dữ liệu chỉ tồn tại ở client |

## 9. Phạm vi test bị ảnh hưởng

Login thành hai bước chạm vào đường nóng nhất của hệ thống, nên phạm vi test đã được đếm trước:

| File | Dòng | Test case | Ảnh hưởng |
|---|---|---|---|
| `tests/AuthService.UnitTests/Google/GoogleBusinessRulesTests.cs` | 399 | 12 | Cao — luồng Google thêm nhánh pending |
| `tests/AuthService.UnitTests/LoginPolicyTests.cs` | 111 | 10 | Cao — login có nhánh trả `202` |
| `tests/CloudDms.UnitTests/Gateway/KongTemplateTests.cs` | 183 | 5 | Phải **giữ xanh**. Đây là test xác nhận quyết định không sửa Kong là đúng |
| `tests/CloudDms.SecurityTests/RateLimitingTests.cs` | 79 | 2 | Cần thêm test cho bộ đếm TOTP ở §6.5 |

Khoảng 24 test case trong bán kính ảnh hưởng.

`tests/CloudDms.SecurityTests/Helpers/TestSessionInjector.cs` **không** bị ảnh hưởng, nhưng cần biết tại sao: nó forge JWT bằng HMAC-SHA256 với secret hardcode, issuer `CleanArchCqrs`, audience `CleanArchCqrs.Client`. Kiến trúc hiện tại dùng RS256 do Auth service phát và verify bằng PEM public key ở Kong cùng `KongTokenAuthenticationHandler`. Helper này là tàn tích của kiến trúc một-API cũ, không đi qua `AuthSessionService`, nên login hai bước không làm nó hỏng thêm — nhưng nó gần như chắc chắn đã hỏng từ trước và đang cho cảm giác an toàn sai. Dọn nó là việc riêng, ngoài phạm vi tài liệu này.

## 10. Để người implement tự quyết

- Thuật toán và định dạng cụ thể khi mã hoá secret TOTP at-rest.
- Thư viện TOTP cho .NET.
- Thư viện render QR ở frontend, hoặc hiển thị secret base32 để người dùng nhập tay.
- Con số giới hạn cụ thể của `AuthSecurityGuard` cho từng endpoint.
- Bố cục chi tiết của các form mới trong `ProfileView.tsx`.
