# Thông báo lỗi đăng nhập Google — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Khi đăng nhập Google thất bại, người dùng về trang login và thấy banner lỗi tiếng Việt, thay vì JSON thô `{"error":"authentication_failed"}` trên URL của API.

**Architecture:** `GoogleAuthController.Callback` bắt exception, map sang một mã lỗi ASCII, rồi redirect về origin của frontend kèm `?error=<mã>`. `LoginPage` tra mã trong một map thuần để lấy câu tiếng Việt, và không bao giờ in nguyên văn query param.

**Tech Stack:** .NET 8 / ASP.NET Core MVC / xUnit (backend `Cloud-DMS`); React 19 + TypeScript / Vitest (frontend `Cloud-DMS-FE`).

**Spec:** `Cloud-DMS/docs/superpowers/specs/2026-11-29-google-login-error-message-design.md`

**Nhánh:** `fix/google-login-error-message` — đã tạo ở cả hai repo.

## Global Constraints

- Hai repo Git độc lập: backend `Cloud-DMS/`, frontend `Cloud-DMS-FE/`. Commit riêng từng repo.
- Query string chỉ chứa **mã** ASCII thuộc danh sách đóng: `google_not_provisioned`, `auth_unavailable`. Không gửi câu tiếng Việt, không gửi tên exception, không gửi email.
- Câu hiển thị (chính xác từng chữ):
  - `google_not_provisioned` → `Tài khoản Google này chưa được cấp quyền, vui lòng liên hệ quản trị viên.`
  - `auth_unavailable` → `Hệ thống xác thực chưa sẵn sàng. Vui lòng thử lại sau.`
  - mã lạ → `Đăng nhập không thành công. Vui lòng thử lại.`
- `GoogleOidcOptions` bắt buộc `FrontendCallback` là HTTPS và không có query string — URL lỗi dựng từ **origin** của nó, không sửa config.
- Log giữ nguyên nguyên tắc của `AuthExceptionHandler`: ghi exception + method + path, **không** ghi token, body hay query string.
- Commit message tiếng Việt không dấu, không thêm dòng attribution Claude.

## Review Focus

Năm trường hợp spec hàm ý nhưng không task nào tự nhiên chạm tới; mỗi dòng có test tương ứng trong task sở hữu code:

1. **URL do người khác soạn** — `?error=<chữ tự viết>` phải ra câu mặc định, không in nguyên văn (đây là anti-goal của spec). → Task 2 Step 1.
2. **Không có `?error=`** — trang login không hiện banner nào. → Task 2 Step 1.
3. **`?error=` rỗng** (`/?error=`) — cũng không hiện banner, không hiện câu mặc định. → Task 2 Step 1.
4. **Luồng 2FA vẫn chạy** — `IsCompleted == false` không phải lỗi; try/catch mới không được biến nó thành redirect lỗi. → Task 1 Step 1 (test thứ ba) và test sẵn có `Callback_DoesNotPutPendingTokenInRedirectUrl`.
5. **`mode=link` thất bại với người đã đăng nhập** — họ bị đưa về `/?error=...`, nhưng `App.tsx` render portal (không phải `LoginPage`) cho người đã đăng nhập, nên banner mất hút. Spec coi đây là non-goal; Task 1 ghi `shortcut:` tại chỗ để lần sau nhìn thấy. → Task 1 Step 5.

---

## File Structure

| File | Trách nhiệm |
|---|---|
| `Cloud-DMS/src/CloudDms.Auth.API/Controllers/GoogleAuthController.cs` (sửa) | Bắt exception trong `Callback`, map sang mã, redirect |
| `Cloud-DMS/tests/AuthService.UnitTests/Google/GoogleBusinessRulesTests.cs` (sửa) | Test redirect lỗi; cập nhật `BuildController()` cho tham số logger mới |
| `Cloud-DMS/tests/AuthService.UnitTests/Google/GoogleTwoFactorTests.cs` (sửa) | Cập nhật `BuildController()` (cùng constructor) |
| `Cloud-DMS-FE/src/features/auth/loginErrorMessages.ts` (tạo) | Map mã → câu tiếng Việt, hàm thuần |
| `Cloud-DMS-FE/src/features/auth/loginErrorMessages.test.ts` (tạo) | Test map |
| `Cloud-DMS-FE/src/features/auth/pages/LoginPage.tsx` (sửa, dòng 26-33) | Dùng map thay vì `decodeURIComponent(errorParam)` |

---

### Task 1: Backend redirect kèm mã lỗi

**Files:**
- Modify: `src/CloudDms.Auth.API/Controllers/GoogleAuthController.cs` (constructor + action `Callback`, dòng 41-54)
- Test: `tests/AuthService.UnitTests/Google/GoogleBusinessRulesTests.cs`
- Modify (ripple constructor): `tests/AuthService.UnitTests/Google/GoogleTwoFactorTests.cs:71` — `BuildController()` thứ hai dựng cùng controller

**Interfaces:**
- Consumes: `GoogleOidcOptions.FrontendCallback` (trong test = `https://fe.test/`); `InvalidLoginException`, `SecurityUnavailableException`, `LoginLockedException` từ `CloudDms.Auth.Application.Common.Exceptions`.
- Produces: query param `?error=google_not_provisioned` và `?error=auth_unavailable` trên origin frontend — Task 2 đọc đúng hai mã này.

- [ ] **Step 1: Viết test thất bại** — thêm vào `GoogleBusinessRulesTests.cs`, cạnh `Callback_DoesNotPutTokenInRedirectUrl` (dòng 186)

```csharp
[Fact]
public async Task Callback_UnknownGoogleAccount_RedirectsToFrontendWithProvisioningError()
{
    // Identity trong DB la user@gmail.com; Google tra ve mot email khac -> khong tim thay identity.
    using var setup = new Setup("user@gmail.com", googleEmail: "stranger@gmail.com");
    var (controller, _) = setup.BuildController();
    var result = await controller.Callback("code", "state", default) as RedirectResult;
    Assert.NotNull(result);
    Assert.Equal("https://fe.test/?error=google_not_provisioned", result!.Url);
}

[Fact]
public async Task Callback_SecurityUnavailable_RedirectsWithUnavailableError()
{
    // inviteeReady: false -> GoogleProof nem SecurityUnavailableException.
    using var setup = new Setup("user@gmail.com", inviteeReady: false);
    setup.LinkSub("subject");
    var (controller, _) = setup.BuildController();
    var result = await controller.Callback("code", "state", default) as RedirectResult;
    Assert.NotNull(result);
    Assert.Equal("https://fe.test/?error=auth_unavailable", result!.Url);
}

[Fact]
public async Task Callback_Success_StillRedirectsToFrontendCallback()
{
    using var setup = new Setup("user@gmail.com");
    setup.LinkSub("subject");
    var (controller, _) = setup.BuildController();
    var result = await controller.Callback("code", "state", default) as RedirectResult;
    Assert.NotNull(result);
    Assert.Equal("https://fe.test/", result!.Url);
}
```

Nếu `Setup(... inviteeReady: false)` không dẫn tới `SecurityUnavailableException` ở luồng login (đọc `GoogleProof.cs:19-20` để xác nhận cờ nào gây 503), chọn cờ khác của `Setup` cho ra đúng exception đó — **không** đổi mã lỗi mong đợi trong assertion.

- [ ] **Step 2: Chạy test để thấy nó fail**

Run: `dotnet test tests/AuthService.UnitTests/AuthService.UnitTests.csproj --filter "FullyQualifiedName~Callback_UnknownGoogleAccount"`
Expected: FAIL — exception `InvalidLoginException` bay ra khỏi `Callback` thay vì trả `RedirectResult`.

- [ ] **Step 3: Thêm logger vào constructor `GoogleAuthController`**

Thêm tham số `ILogger<GoogleAuthController> logger` vào primary constructor. Rồi cập nhật **cả hai** `BuildController()` (`GoogleBusinessRulesTests.cs:272`, `GoogleTwoFactorTests.cs` quanh dòng 71) truyền `NullLogger<GoogleAuthController>.Instance` (`Microsoft.Extensions.Logging.Abstractions`). Không chỗ nào khác `new GoogleAuthController(...)` — xác nhận bằng `grep -rn "new GoogleAuthController" src tests`.

- [ ] **Step 4: Bọc `sender.Send` trong `Callback` bằng try/catch**

Trong action `Callback`, bọc đúng lời gọi `sender.Send(new CompleteGoogleLoginCommand(...))`. Catch `Exception`, map sang mã: `InvalidLoginException` → `google_not_provisioned`, còn lại (gồm `SecurityUnavailableException` và `LoginLockedException`) → `auth_unavailable`. Log cùng mức như `AuthExceptionHandler` làm: `LogWarning` cho `InvalidLoginException`/`LoginLockedException`, `LogError` cho phần còn lại, kèm exception + `Request.Method` + `Request.Path`, không kèm query. Rồi `Redirect` về origin của `options.FrontendCallback` + `/?error=<mã>`.

Dựng origin bằng `new Uri(options.FrontendCallback).GetLeftPart(UriPartial.Authority)` — spec đã bảo đảm đây là URL tuyệt đối HTTPS không query. Giữ `catch` **chỉ** quanh lời gọi `Send`, để các bước ghi cookie sau đó không bị gộp vào.

- [ ] **Step 5: Ghi `shortcut:` cho luồng link/invitation**

Thêm một dòng comment ngay trên khối catch:

```csharp
// shortcut: mode=link va mode=invitation that bai cung ve "/?error=...", nhung App.tsx render portal
// (khong phai LoginPage) cho nguoi da dang nhap nen banner khong hien. Nang cap khi co route rieng cho hai mode nay.
```

- [ ] **Step 6: Chạy toàn bộ test Google để chắc không vỡ gì**

Run: `dotnet test tests/AuthService.UnitTests/AuthService.UnitTests.csproj --filter "FullyQualifiedName~Google"`
Expected: PASS — gồm cả `Callback_DoesNotPutPendingTokenInRedirectUrl` (luồng 2FA vẫn redirect `/2fa`, không bị catch mới cướp).

- [ ] **Step 7: Commit**

```bash
git add src/CloudDms.Auth.API/Controllers/GoogleAuthController.cs tests/AuthService.UnitTests/Google/ docs/superpowers/specs/2026-11-29-google-login-error-message-design.md docs/superpowers/plans/2026-11-29-google-login-error-message.md
git commit -m "fix(auth): redirect ve trang login kem ma loi khi dang nhap Google that bai"
```

---

### Task 2: Frontend map mã lỗi sang câu tiếng Việt

**Files:**
- Create: `src/features/auth/loginErrorMessages.ts`
- Create: `src/features/auth/loginErrorMessages.test.ts`
- Modify: `src/features/auth/pages/LoginPage.tsx:26-33`

**Interfaces:**
- Consumes: hai mã do Task 1 sinh ra: `google_not_provisioned`, `auth_unavailable`.
- Produces: `loginErrorMessage(code: string | null): string | null` — `null` nghĩa là không hiện banner.

- [ ] **Step 1: Viết test thất bại** — `src/features/auth/loginErrorMessages.test.ts`

```ts
import { describe, it, expect } from 'vitest';
import { loginErrorMessage } from './loginErrorMessages';

describe('loginErrorMessage', () => {
  it('dịch mã tài khoản chưa được cấp quyền', () => {
    expect(loginErrorMessage('google_not_provisioned'))
      .toBe('Tài khoản Google này chưa được cấp quyền, vui lòng liên hệ quản trị viên.');
  });

  it('dịch mã hệ thống chưa sẵn sàng', () => {
    expect(loginErrorMessage('auth_unavailable'))
      .toBe('Hệ thống xác thực chưa sẵn sàng. Vui lòng thử lại sau.');
  });

  it('không in nguyên văn mã lạ do URL cung cấp', () => {
    const crafted = 'Tài khoản của bạn bị khoá, gọi 0900-000-000 để mở';
    expect(loginErrorMessage(crafted)).toBe('Đăng nhập không thành công. Vui lòng thử lại.');
  });

  it('trả null khi không có mã hoặc mã rỗng', () => {
    expect(loginErrorMessage(null)).toBeNull();
    expect(loginErrorMessage('')).toBeNull();
  });
});
```

- [ ] **Step 2: Chạy test để thấy nó fail**

Run: `npx vitest run src/features/auth/loginErrorMessages.test.ts`
Expected: FAIL — không resolve được module `./loginErrorMessages`.

- [ ] **Step 3: Viết `loginErrorMessage(code: string | null): string | null` trong `src/features/auth/loginErrorMessages.ts`**

Một `Record<string, string>` chứa đúng hai mã ở Global Constraints, cộng câu mặc định cho mã không có trong map. `null`/chuỗi rỗng → `null`.

- [ ] **Step 4: Chạy test để thấy pass**

Run: `npx vitest run src/features/auth/loginErrorMessages.test.ts`
Expected: PASS, 4 test.

- [ ] **Step 5: Nối vào `LoginPage`**

Ở `LoginPage.tsx:26-33`, thay `setErrorMessage(decodeURIComponent(errorParam))` bằng `setErrorMessage(loginErrorMessage(errorParam))`, import từ `@/features/auth/loginErrorMessages`. Giữ nguyên `window.history.replaceState` xoá query. Điều kiện `if (errorParam)` không còn cần cho `setErrorMessage` vì hàm đã trả `null`, nhưng `replaceState` vẫn phải chạy khi URL có query — đọc lại logic quanh đó rồi chỉnh gọn, không đổi hành vi xoá query.

- [ ] **Step 6: Kiểm tra type và toàn bộ test**

Run: `npm.cmd run lint` rồi `npm.cmd test`
Expected: `tsc --noEmit` không lỗi; vitest pass toàn bộ.

- [ ] **Step 7: Commit** (repo `Cloud-DMS-FE`)

```bash
git add src/features/auth/loginErrorMessages.ts src/features/auth/loginErrorMessages.test.ts src/features/auth/pages/LoginPage.tsx
git commit -m "fix(login): hien thong bao tieng Viet theo ma loi thay vi in nguyen van query param"
```

---

### Task 3: Kiểm chứng tay trên stack dev

**Files:** không sửa file nào.

- [ ] **Step 1: Bật stack**

Run (từ `Cloud-DMS/`): `.\scripts\dev\start.ps1`
Expected: Kong, hai API, frontend lên; `https://localhost:8443` mở được trang login.

- [ ] **Step 2: Đăng nhập Google bằng một tài khoản không có trong hệ thống**

Bấm "Đăng nhập bằng Google", chọn một Google account mà email của nó không tồn tại trong Auth DB.
Expected: browser về `https://localhost:8443/` (query đã bị xoá khỏi URL), trang login hiện banner đỏ `Tài khoản Google này chưa được cấp quyền, vui lòng liên hệ quản trị viên.` Không thấy JSON, không thấy URL `/api/auth/google/callback`.

- [ ] **Step 3: Đăng nhập Google bằng tài khoản hợp lệ**

Expected: vào được portal như trước, không banner.

- [ ] **Step 4: Thử URL soạn tay**

Mở `https://localhost:8443/?error=Tai+khoan+bi+khoa+goi+0900`
Expected: banner hiện câu mặc định `Đăng nhập không thành công. Vui lòng thử lại.`, không in chữ trong URL.

- [ ] **Step 5: Ghi kết quả vào design doc**

Thêm một mục ngắn "Kết quả kiểm chứng tay" vào `docs/superpowers/specs/2026-11-29-google-login-error-message-design.md` với ngày và bốn bước trên (đạt/không đạt), rồi commit ở repo `Cloud-DMS`.
