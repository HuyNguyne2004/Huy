# Thông báo lỗi khi đăng nhập Google thất bại

Ngày: 2026-11-29 · Quy mô: thay đổi nhỏ · Nhánh dự kiến: `fix/google-login-error-message`

## Ý định và lý do

Người dùng bấm "Đăng nhập bằng Google" với một tài khoản Google chưa có trong hệ
thống. Hiện họ bị bỏ lại ở URL của API với JSON thô `{"error":"authentication_failed"}`
trên trang trắng — không biết mình vừa làm sai gì, cũng không có đường quay lại.

Mong muốn: lỗi này hiện **giống như lỗi sai mật khẩu** — một banner đỏ ngay trên
form login, với câu "Tài khoản Google này chưa được cấp quyền, vui lòng liên hệ
quản trị viên."

## Nguyên nhân thật

`GoogleAuthController.Callback` chỉ `Redirect` về frontend ở nhánh thành công.
Mọi exception bay lên `AuthExceptionHandler`, nơi ghi JSON vào response. Vì đây là
điều hướng top-level của browser, trang React không hề được load — nên **không thể
sửa chỉ ở frontend**.

## Mục tiêu

- Lỗi Google kết thúc ở trang login với banner lỗi sẵn có, không phải trang JSON.
- Phân biệt "tài khoản chưa được cấp quyền" với "hệ thống chưa sẵn sàng", để người
  dùng biết nên liên hệ admin hay chỉ cần thử lại.

## Không làm (non-goals)

- Không tự tạo tài khoản cho email Google lạ.
- Không đổi `AuthExceptionHandler`: các endpoint auth gọi bằng XHR vẫn trả JSON như cũ.
- Không tách thông báo theo từng nguyên nhân 401 (email chưa verify, state hết hạn,
  domain bị chặn, email đã link tài khoản khác) — tất cả dùng chung một câu.
- Không sửa luồng `mode=link` và `mode=invitation` quá mức cần thiết; chúng đi cùng
  đường redirect này.

## Anti-goal

Trang login in ra chữ do URL cung cấp. Hiện `LoginPage` lấy nguyên văn `?error=`
rồi hiển thị, nên ai cũng soạn được link hiện chữ tuỳ ý trên trang login — một
đường phishing. Sửa xong mà vẫn còn chỗ này thì coi như thất bại.

## Ràng buộc

- Backend chỉ gửi **mã lỗi** (ASCII, danh sách đóng), không gửi câu tiếng Việt.
- Câu chữ hiển thị nằm ở frontend, cùng nơi với các câu lỗi login khác.
- `GoogleOidcOptions` xác thực `FrontendCallback` phải là HTTPS và **không có query
  string** — URL redirect lỗi được dựng từ origin của nó, không ghi vào config.
- Chấp nhận đánh đổi: câu "chưa được cấp quyền" cho phép người ngoài dò xem email
  nào tồn tại trong hệ thống. Người dùng đã cân nhắc và chọn sự rõ ràng.

## Các cách đã xem xét

| Cách | Nội dung | Đánh đổi |
|---|---|---|
| **A — đã chọn** | Backend redirect về `/login?error=<mã>`; FE map mã → câu tiếng Việt | ~6 dòng mỗi bên; bịt luôn anti-goal ở trên |
| B | Backend redirect kèm nguyên câu tiếng Việt trong query | Không phải sửa FE, nhưng câu chữ UI nằm trong C# và lỗ in-nguyên-văn vẫn mở |
| C | Chỉ sửa frontend | Không khả thi: browser dừng ở URL API, React không được load |

## Thiết kế

**Backend** — `src/CloudDms.Auth.API/Controllers/GoogleAuthController.cs`, chỉ trong
action `Callback`: bọc `sender.Send(...)` bằng try/catch, map exception sang mã rồi
`Redirect` về `{origin của FrontendCallback}/?error=<mã>`.

| Exception | Mã | Câu hiển thị ở FE |
|---|---|---|
| `InvalidLoginException` | `google_not_provisioned` | Tài khoản Google này chưa được cấp quyền, vui lòng liên hệ quản trị viên. |
| `SecurityUnavailableException` và các exception còn lại | `auth_unavailable` | Hệ thống xác thực chưa sẵn sàng. Vui lòng thử lại sau. |
| `LoginLockedException` | `auth_unavailable` | (dùng chung câu trên) |

Vẫn giữ log như `AuthExceptionHandler` đang làm (ghi exception, không ghi token/query),
vì bắt lỗi tại controller nghĩa là handler kia không còn thấy exception của luồng này.

**Frontend** — `Cloud-DMS-FE/src/features/auth/pages/LoginPage.tsx`, đoạn đọc
`?error=` ở dòng 26-33: thay `setErrorMessage(decodeURIComponent(errorParam))` bằng
tra cứu trong một map mã → câu. Mã lạ thì dùng câu mặc định "Đăng nhập không thành
công. Vui lòng thử lại." Không in nguyên văn param trong bất kỳ trường hợp nào.
Phần còn lại của trang (banner, nút, logic form) không đổi.

## Phần để cho người làm tự quyết

- Chỗ đặt map mã → câu (trong `LoginPage.tsx` hay tách ra file cạnh đó).
- Cách dựng origin từ `FrontendCallback` trong C#.
- Một unit test cho chỗ map ở FE là đủ; luồng redirect backend kiểm bằng tay trên
  stack dev (đăng nhập Google bằng một email lạ, xác nhận dừng ở trang login với banner).

## Ghi chú kiểm chứng (2026-11-29)

`App.tsx` không có router: `LoginPage` được render ở **mọi path** khi chưa đăng nhập,
trừ các path callback OAuth và `/accept-invitation`. Vì vậy redirect về `/?error=<mã>`
(root) thay vì `/login?error=<mã>` — cùng kết quả, mà không để lại một path giả trên
URL sau khi người dùng đăng nhập thành công.
