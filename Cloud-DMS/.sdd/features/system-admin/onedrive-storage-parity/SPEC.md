# SPEC: Kết nối Microsoft OneDrive làm Storage Provider ngang Google Drive

- **Feature Slug:** `onedrive-storage-parity`
- **Module:** `SystemAdmin` + `Storage`
- **Version:** `0.2.0` (đã ghi quyết định Q1–Q3 của người dùng)
- **Status:** `Đợt 1 đã triển khai` (R1, R4–R9, R11–R16 implement + test tự động xanh, xem §7; chưa test bằng tài khoản thật vì chưa có app Entra — Đợt 2 (R2, R3) chưa bắt đầu)
- **Spec Depth:** `DETAILED`
- **Risk Posture:** `HIGH` (OAuth bên thứ ba, lưu secret/token, di chuyển dữ liệu vật lý)
- **Liên quan:** `.sdd/features/system-admin/exchange-onedrive-code/SPEC.md` (chỉ phủ bước đổi mã OAuth; spec này phủ phần còn lại)

Nhãn nguồn dùng trong tài liệu: **[Code]** đọc từ mã nguồn nhánh `feature/connect-onedrive` (base `origin/main` `fcbe5e4d`); **[MS]** có tài liệu Microsoft, link ở §9; **[?]** chưa kiểm chứng, phải test bằng tài khoản thật trước khi dựa vào.

---

## 0. Quyết định đã chốt (người dùng, 2026-12-09)

| # | Quyết định | Hệ quả thiết kế |
|---|---|---|
| D1 | Chỉ dùng tài khoản Microsoft **cá nhân** | Đăng nhập qua endpoint `consumers` thay cho `common`; app registration chọn "Personal Microsoft accounts only" (hoặc gồm cá nhân). Bỏ nhánh thử nhiều tenant trong `OneDriveRefreshTokenCredential`; bỏ yêu cầu giấy phép SharePoint |
| D2 | Đăng nhập bằng **user thật** (delegated). Bấm nút "Đăng nhập Microsoft" sẽ **thêm một tài khoản OneDrive** làm kho lưu trữ, và có thể thêm **nhiều** tài khoản như Google Drive | Mỗi tài khoản = một dòng `StorageProviders`, định danh bằng `AccountEmail` (giống Google). Nhánh app-only (G10) loại khỏi phạm vi |
| D3 | **Không nhập client secret trên trình duyệt** | Client ID/Secret nằm cấu hình phía server (`OneDriveOAuth:ClientId`/`ClientSecret`, qua user-secrets), FE chỉ hỏi server "đã cấu hình chưa" và lấy Client ID, giống `google/oauth-config` |

**Các lựa chọn của AI trong phạm vi D1–D3 (người dùng chưa nói, có thể sửa):**
- **C1:** Config mã hoá của từng provider chỉ giữ `refresh_token` (không chép `client_secret` vào từng dòng như Google đang làm). Secret đọc từ cấu hình server lúc làm mới token. Lý do: xoay secret chỉ cần đổi một chỗ, không phải kết nối lại từng tài khoản; bớt số bản sao của secret trong DB.
- **C2:** Đăng nhập lại cùng một email thì cập nhật token của provider đã có (upsert theo `AccountEmail`), không tạo dòng mới. Giống Google.
- **C3:** Tên hiển thị mặc định `Microsoft OneDrive (<email>)`; admin vẫn đổi được tên. Giống Google.
- **C4:** Sau khi kết nối tạo thư mục gốc `CloudDMS_Root` và lưu `RootFolderId`, giống Google.
- **C5:** Hiện chưa có provider OneDrive nào trong DB dev (chỉ có Google Drive và S3), nên đổi khoá upsert từ "theo tên" sang "theo email" không cần migration dữ liệu.

---

## 1. Mục tiêu và phạm vi

Một Provider OneDrive phải dùng được ở mọi chỗ mà Provider Google Drive đang dùng được: upload (nhỏ, lớn, multipart/resume), tải về và đọc theo range (member ZIP), xoá, đổi tên, tạo thư mục, quota, **di chuyển thư mục và khôi phục vị trí lưu**, và vận hành ổn định lâu dài (token không tự chết).

**Không phải mục tiêu:** hỗ trợ presigned direct read kiểu S3 (chỉ S3 có, xem CLAUDE.md); tạo app Entra thay admin; đồng bộ OneDrive với máy khách.

**Anti-goal:** "kết nối được lúc demo" nhưng token hết hạn sau vài tuần mà không ai biết, hoặc admin kết nối OneDrive rồi di chuyển thư mục bị bỏ qua âm thầm.

---

## 2. Điều kiện cần để kết nối

### 2.1 Phía Microsoft (admin thực hiện, ngoài hệ thống)

| # | Việc cần có | Ghi chú |
|---|---|---|
| M1 | Một hoặc nhiều tài khoản Microsoft **cá nhân** (outlook/hotmail/live) để sở hữu drive. Mỗi tài khoản là một kho riêng (`Me.Drive` của chính nó) | **[Code]** delegated; D1, D2 |
| M2 | ~~Giấy phép SharePoint cho work/school~~ | Bỏ khỏi phạm vi nhờ D1 |
| M3 | **Một** app registration trong Microsoft Entra dùng chung cho mọi tài khoản. **Supported account types** phải gồm "Personal Microsoft accounts" (chọn "Personal Microsoft accounts only" hoặc "any organizational directory and personal Microsoft accounts") | **[MS]** Chọn sai loại thì tài khoản cá nhân không đăng nhập được. Người làm đồ án tự tạo, AI không tạo thay được |
| M4 | **Redirect URI** (platform Web) khớp từng ký tự với `https://<origin FE>/oauth/onedrive/callback`. Dev: `https://localhost:8443/oauth/onedrive/callback` | **[Code]** FE dựng URI này từ `window.location.origin` |
| M5 | **Delegated permissions**: `Files.ReadWrite`, `User.Read`, `offline_access` | **[Code]** Thiếu `offline_access` thì không có refresh token và kết nối bị từ chối |
| M6 | **Client secret** (Certificates & secrets), đặt vào cấu hình server (S6), không nhập trên trình duyệt | **[MS]** Tối đa 24 tháng, Microsoft khuyến nghị dưới 12 tháng. Hết hạn thì **mọi** tài khoản OneDrive đều hỏng cùng lúc (vì dùng chung một secret) → cần cảnh báo trước hạn (R6) và xoay bằng cách đổi cấu hình, không phải kết nối lại (C1) |
| M7 | Người đăng nhập bấm đồng ý (consent). FE đang gửi `prompt=consent` | **[Code]** |

### 2.2 Phía hệ thống

| # | Việc cần có |
|---|---|
| S1 | Cấu hình khoá AES (`IAesEncryptionService`) đã có; config provider được mã hoá trước khi ghi DB **[Code]** |
| S2 | Server API ra được internet tới `login.microsoftonline.com`, `graph.microsoft.com` và host của `@microsoft.graph.downloadUrl` (tải/range đi thẳng tới host này) **[Code]** |
| S3 | Frontend và Kong chạy cùng origin đã đăng ký ở M4 (dev: cổng 8443) |
| S4 | Người thao tác có quyền `SystemAdmin.Storage.Manage` **[Code]** |
| S5 | Không cần Redis/Qdrant riêng cho OneDrive |
| S6 | Đặt `OneDriveOAuth:ClientId` và `OneDriveOAuth:ClientSecret` trong user-secrets (dev) hoặc `deploy/.local/` (cùng nơi `GoogleDriveOAuth:*`). Không ghi vào `appsettings`. Hiện **không** có mục nào cho khoá này trong `appsettings*.json` hay `New-DevSecrets.ps1`, nên cần bổ sung hướng dẫn **[Code]**. Lưu ý repo từng gặp user-secrets cũ ghi đè gây lỗi redirect_uri_mismatch: kiểm tra user-secrets trước |

---

## 3. Hạn chế của OneDrive so với Google Drive

| Hạng mục | Google Drive | OneDrive (Graph) | Hệ quả cho dự án |
|---|---|---|---|
| Kích thước file tối đa | 5 TiB **[Code]** | 250 GiB **[Code]**, **[MS]** 250 GB | Lớn hơn 250 GiB phải bị từ chối ở bước init upload (đã có hằng `OneDriveMaxBytes`) |
| Chia phần upload | 16 MiB **[Code]** | Mỗi phần là **bội số của 320 KiB**, mỗi request dưới 60 MiB **[MS]**; code dùng 10 MiB **[Code]** | Phần cuối được miễn bội số: **[?]** (chỉ có nguồn bên thứ ba) |
| Upload một lệnh (không session) | | ~250 MB **[?]** (nguồn bên thứ ba) | Dưới ngưỡng này code hiện dùng đường nào cần xác nhận khi test |
| Ký tự cấm trong tên | Hầu như không | `" * : < > ? / \ \|` và dấu cách đầu/cuối **[MS]**; tên thư mục bắt đầu bằng `~` không tạo được **[MS]** | Đã có `OneDriveNameSanitizer` **[Code]**; tên hiển thị khác tên vật lý (đã đúng với kiến trúc ZIP transparent) |
| Độ dài đường dẫn | Không ràng buộc kiểu đường dẫn | Tối đa **400 ký tự** sau giải mã **[MS]** | Cây thư mục lồng sâu có thể vượt giới hạn; cần kiểm tra khi tạo thư mục |
| Thông lượng | Giới hạn theo project **[Code: khảo sát]** | Throttling **429 + Retry-After**, tính theo app/tenant; ghi có thể bị chặn khi đọc vẫn được **[MS]** | `ProviderLimitDetector` có nhận 429 **[Code]**, nhưng `OneDriveStorageService` không tự chờ và thử lại theo `Retry-After`: cần bổ sung (R7) |
| Link tải trực tiếp | Không dùng | `@microsoft.graph.downloadUrl` ngắn hạn, không cache **[MS]** (thời hạn nêu 1 giờ ở một trang, vài phút ở trang khác) | Không giữ URL; lấy mới cho mỗi lần đọc range (code đang làm vậy **[Code]**) |
| Vòng đời refresh token | Không xoay vòng (code Google chỉ giữ một token) **[Code]** | Mặc định 90 ngày; **mỗi lần dùng cấp token mới thay thế** **[MS]** | **Rủi ro lớn nhất**, xem §4 G1 |
| Quota | `about.storageQuota`, fallback 15 GB **[Code]** | `drive.quota` gồm total/used/remaining/state (`normal/nearing/critical/exceeded`) **[MS]**; fallback 1 TB **[Code]** | Fallback 1 TB sai với tài khoản cá nhân: mức miễn phí do Microsoft quy định **[?]**; nên báo lỗi thay vì đoán |
| Tổng quota tài khoản cá nhân | | Dùng chung cho nhiều dịch vụ Microsoft (không riêng drive) **[MS]** | `ExternalUsedBytes` có thể lớn mà hệ thống không tạo ra |
| Kích thước folder | Không có, phải đếm đệ quy **[Code: khảo sát]** | `size` của folder: có thể là tổng đệ quy **[?]** | Chưa dùng; quota theo thư mục hiện tính từ MySQL |
| Phạm vi quyền | `Drive` scope toàn bộ | `Files.ReadWrite` giới hạn trong drive của user đăng nhập **[Code]** | Cùng mô hình "một tài khoản = một kho" |
| ID item | Ổn định khi di chuyển **[Code]** | ID driveItem ổn định khi di chuyển **[?]** | Điều kiện cần cho tree operations (R2); phải test |

---

## 4. Hiện trạng và khoảng thiếu (đã kiểm tra trong code)

| ID | Khoảng thiếu | Bằng chứng |
|---|---|---|
| **G1** | **Refresh token mới không được lưu.** Microsoft cấp token thay thế sau mỗi lần dùng, code chỉ gán vào biến RAM `_refreshToken` và không ghi lại `StorageProviders.ConfigEncrypted`. Mỗi lần dựng service mới lại bắt đầu từ token gốc trong DB. Nếu token gốc hết hạn (90 ngày kể từ lúc cấp) thì provider chết dù hệ thống dùng hằng ngày | `OneDriveRefreshTokenCredential.cs:148-155`; `ExchangeOneDriveCodeCommand.cs:94-108` |
| **G2** | Thiếu `IStorageTreeOperations` (`InspectTreeItemAsync`, `ListTreeChildrenAsync`, `RelocateTreeItemAsync`) trên OneDrive | Google có, OneDrive 0 kết quả |
| **G3** | Ba nơi khoá cứng `Type == GoogleDrive`: di chuyển thư mục vật lý, vòng đời thư mục, khôi phục vị trí lưu. OneDrive bị bỏ qua âm thầm | `PhysicalFirstMoveService.cs:220`, `FolderStorageLifecycle.cs:30`, `StoragePlacementRecovery.cs:73` |
| **G4** | Luồng OAuth phía FE **không có `state`** (chống CSRF) và không có PKCE; callback không kiểm tra `state` | `ConnectProviderModal.tsx:368`; `OneDriveOAuthCallback.tsx` không có xử lý `state` |
| **G5** | Client secret nhập trên trình duyệt rồi gửi lên API; lệnh đổi mã phải nhận lại secret từ FE | `ExchangeOneDriveCodeCommand(ClientId, ClientSecret, Code, RedirectUri)` |
| **G6** | Tenant bị gán cứng `common` khi lưu config. **Đã quyết định (D1):** chuyển sang `consumers`, xử lý ở R13 | `ExchangeOneDriveCodeCommand.cs:92` |
| **G7** | Khi làm mới token thất bại, chỉ ném lỗi chung; không có trạng thái "cần kết nối lại" hiển thị cho admin, không cảnh báo trước khi secret hết hạn. **Xử lý ở R6, R14, R15** | `OneDriveRefreshTokenCredential.cs:131-141` |
| **G8** | Provider cố định tên "Microsoft OneDrive" (upsert theo tên), không thể có hai tài khoản OneDrive; không lưu `AccountEmail`, không tạo `RootFolderId`, không đặt `Status`. **Đã quyết định (D2):** làm như Google, xử lý ở R11 | `ExchangeOneDriveCodeCommand.cs:103-129` so với `ExchangeGoogleDriveCodeCommand.cs:127-169` |
| **G9** | Test: không có test cho `OneDriveRefreshTokenCredential`, `ExchangeOneDriveCode`, range, delete, move. Google có 5 file test riêng (14 case); OneDrive có 8 case đặt tên + vài case rải trong `StreamingDownloadContractTests`, `StorageAdapterFolderIdempotencyTests` | grep `tests/` |
| **G10** | Config nhận cả `ClientSecretCredential` (app-only, cần `userEmail`) nhưng luồng kết nối chỉ tạo loại delegated; nhánh app-only chưa có luồng nào dùng và chưa test. **Đã quyết định (D2):** ngoài phạm vi; chỉ ghi chú, không sửa nhánh này | `OneDriveStorageService.cs:84-100` |

---

## 5. Yêu cầu chức năng (EARS)

- **R1 (G1, Event-driven):** `WHEN` Microsoft trả refresh token mới ở lần làm mới, `THEN` hệ thống `SHALL` ghi token đó (đã mã hoá AES) vào `StorageProviders.ConfigEncrypted` trong cùng transaction an toàn, và không dùng token cũ cho lần sau. Khi nhiều instance cùng làm mới, `SHALL` không để token cũ ghi đè token mới.
- **R2 (G2):** `OneDriveStorageService` `SHALL` implement `IStorageTreeOperations` với cùng ngữ nghĩa Google: kiểm tra item theo ID, liệt kê con theo ID, di chuyển/đổi tên theo ID một lệnh `PATCH`, giữ nguyên ID.
- **R3 (G3):** Ba nơi ở G3 `SHALL` quyết định theo **khả năng** (`service is IStorageTreeOperations`), không theo `Type == GoogleDrive`.
- **R4 (G4, Unwanted):** `IF` callback OAuth đến mà `state` không khớp giá trị FE đã sinh cho phiên đó, `THEN` hệ thống `SHALL` từ chối, không gọi lệnh đổi mã. FE `SHALL` dùng PKCE (`code_challenge`/`code_verifier`).
- **R5 (G5, D3):** Client secret `SHALL NOT` đi qua trình duyệt ở bất kỳ bước nào. Lệnh `ExchangeOneDriveCode` `SHALL` bỏ trường `ClientSecret` (và `ClientId`); server đọc `OneDriveOAuth:*` từ cấu hình. Thêm `GET /api/storage-providers/onedrive/oauth-config` trả `{ configured, clientId }` (không bao giờ trả secret), giống `google/oauth-config`. `IF` chưa cấu hình, `THEN` FE `SHALL` hiện thông báo cho admin, không hiện ô nhập secret. Ô nhập secret và chế độ dán JSON cho OneDrive trong `ConnectProviderModal` `SHALL` bị gỡ.
- **R11 (D2, C2, C3, C4):** `WHEN` đổi mã thành công, `THEN` hệ thống `SHALL` lấy email tài khoản từ Graph `/me` (scope `User.Read` đã xin), upsert provider theo `AccountEmail`, đặt `Status = "Connected"`, tạo `CloudDMS_Root` nếu chưa có `RootFolderId`. Hiện `GetProviderQuotaAsync` của OneDrive trả `StorageQuotaDto` không có `AccountEmail` **[Code]**, cần bổ sung. `IF` không lấy được email, `THEN` từ chối kết nối (không tạo provider không định danh được).
- **R12 (C1):** Config mã hoá của provider OneDrive `SHALL` chỉ chứa `refresh_token` (+ metadata cần thiết); `client_secret` đọc lúc chạy từ cấu hình server. Constructor `OneDriveStorageService` hiện bắt buộc `client_secret` trong JSON **[Code]** nên cần đổi để nhận secret từ nguồn khác.
- **R13 (D1):** Luồng đăng nhập `SHALL` dùng endpoint `consumers`; `SHALL` bỏ vòng thử nhiều tenant/scope trong `OneDriveRefreshTokenCredential` (chỉ còn một cặp tenant/scope).
- **R14 (Event-driven, cảnh báo sớm):** `WHEN` một provider OneDrive đang bật mà **lần làm mới token thành công gần nhất** đã quá 60 ngày (ngưỡng mặc định, cấu hình được), `THEN` hệ thống `SHALL` hiện cảnh báo "sắp mất kết nối" cho SystemAdmin trước khi token hết hạn 90 ngày, kèm lối tắt tới nút "Kết nối lại" (R15). Cảnh báo `SHALL` tự tắt khi làm mới thành công trở lại. Nền tảng: `StorageCapacitySyncWorker` chạy mỗi giờ nên trong điều kiện bình thường ngưỡng này không bao giờ chạm tới; cảnh báo chỉ xuất hiện khi worker không làm mới được. **Mốc thời gian dùng cột `LastSyncAt` có sẵn, không thêm cột, không cần EF migration** (đã kiểm tra mã nguồn): cột chỉ được ghi sau khi lấy quota thành công (`StorageCapacitySyncWorker.cs:60`, `ExchangeOneDriveCodeCommand.cs`, `UpdateStorageProviderCommand.cs:54`), thất bại thì không ghi. `StorageServiceFactory.CreateService` dựng service mới mỗi lần nên không có access token cache; mỗi lần worker lấy quota thành công thì chắc chắn đã làm mới token thật. Chỉ áp dụng cho provider `IsActive` (worker bỏ qua provider đang tắt). Cột đã có trong `StorageProviderDto` nên FE tính cảnh báo được mà không cần API mới. Có thể tái dùng `NotificationType.StorageProviderAlert` và `IStorageProviderAlertMonitor` để gửi thông báo, nhưng monitor hiện chỉ được gọi ở nhánh thành công của worker, nên cảnh báo R14 và R6 cần được gọi thêm ở nhánh lỗi.
- **R15 (Event-driven, kết nối lại):** Mỗi dòng provider OneDrive `SHALL` có nút "Kết nối lại" (nổi bật khi trạng thái "cần kết nối lại" hoặc đang có cảnh báo R14). `WHEN` SystemAdmin dùng nút này, `THEN` FE mở hộp thoại Microsoft như R4 và gửi kèm `ReconnectProviderId` cho lệnh đổi mã. Server `SHALL` lấy email từ Graph `/me` (R11) và so với `AccountEmail` của provider đó: `IF` khác nhau, `THEN` từ chối, **không** tạo provider mới và không đổi provider cũ, thông báo "Bạn đã đăng nhập tài khoản khác (<email>), hãy đăng nhập đúng tài khoản <email cũ>". `IF` khớp, `THEN` chỉ thay `refresh_token`, đặt lại trạng thái "Connected", giữ nguyên `Id`, `RootFolderId`, danh sách file và quota đã phân bổ; không tạo lại `CloudDMS_Root`. Việc kiểm tra quyền `SystemAdmin.Storage.Manage` như các lệnh khác trong controller.
- **R16 (G7, phân loại lỗi):** Mọi lỗi khi làm mới token `SHALL` được phân loại theo bảng §5.1 thành đúng một trong bốn loại, mỗi loại có exception riêng và hành vi riêng. Phân loại `SHALL` chỉ dựa vào chuỗi `error` của OAuth và mã HTTP, không dựa vào số AADSTS hay nội dung thông báo (Microsoft cho biết chúng có thể đổi).
- **R6 (G7, Event-driven):** `WHEN` làm mới token thất bại thuộc loại A của §5.1 (`invalid_grant`, `interaction_required`), `THEN` hệ thống `SHALL` đặt provider ở trạng thái "cần kết nối lại", dừng nhận upload mới vào provider đó, và hiện cảnh báo cho SystemAdmin. Lỗi `invalid_client` (secret sai/hết hạn) **không** thuộc R6: đăng nhập lại không sửa được, xử lý theo loại B ở §5.1. Ngày hết hạn của client secret `SHALL` được khai báo ở cấu hình server (`OneDriveOAuth:SecretExpiresOn`, không nhập trên trình duyệt theo D3); khi còn dưới 30 ngày, hệ thống `SHALL` cảnh báo SystemAdmin. Vì mọi tài khoản dùng chung một secret, cảnh báo này áp dụng cho toàn bộ provider OneDrive. **Lưu ý triển khai:** hiện nhánh lỗi của `StorageCapacitySyncWorker` chỉ ghi log và `OneDriveRefreshTokenCredential` ném cùng một `InvalidOperationException` cho mọi phản hồi lỗi (kể cả 429, 5xx) **[Code]**; việc tách loại lỗi nằm ở R16 và §5.1.
- **R7 (Event-driven):** `WHEN` Graph trả 429 hoặc 503 kèm `Retry-After`, `THEN` adapter `SHALL` chờ đúng thời gian đó rồi thử lại tối đa N lần (N chốt khi plan), sau đó mới báo lỗi.
- **R8 (Unwanted):** `IF` đường dẫn vật lý dự kiến vượt 400 ký tự, `THEN` việc tạo thư mục/upload `SHALL` bị từ chối với mã lỗi rõ ràng, không để Graph trả lỗi thô.
- **R9 (Ubiquitous):** `GetProviderQuotaAsync` `SHALL NOT` đoán dung lượng bằng giá trị mặc định; `IF` Graph không trả `quota.total`, `THEN` kết nối bị từ chối kèm giải thích.
- **R10 (G9):** Phải có test cho từng mục R1–R9 và R11–R16 (xem §7).

### 5.1 Phân loại lỗi làm mới token (R16)

Hiện tại `OneDriveRefreshTokenCredential` ném cùng một `InvalidOperationException` ("Không thể làm mới quyền truy cập OneDrive...") cho mọi phản hồi không thành công, và chỉ ghi nội dung thô vào log **[Code: `OneDriveRefreshTokenCredential.cs:131-141`]**. Cần tách thành bốn loại:

| Loại | Nhận biết | Exception | Hành vi |
|---|---|---|---|
| **A. Cần kết nối lại** (lỗi của tài khoản, vĩnh viễn) | HTTP 400 + `error` là `invalid_grant` hoặc `interaction_required` | `OneDriveReauthRequiredException` (có `Reason`) | Đặt provider "cần kết nối lại" (R6) sau **2 lần liên tiếp ở 2 chu kỳ worker** (lựa chọn của AI để tránh một phản hồi sai làm khoá kho; builder có thể đề xuất con số khác). Dừng chọn kho này cho upload mới; thông báo admin; hiện nút "Kết nối lại" (R15) |
| **B. Cấu hình ứng dụng hỏng** (lỗi chung của mọi tài khoản) | `error` là `invalid_client`, `unauthorized_client` | `OneDriveAppConfigException` | **Không** đổi trạng thái từng kho (đăng nhập lại không sửa được). Phát một cảnh báo cấp hệ thống: "Client secret OneDrive không hợp lệ hoặc đã hết hạn" (liên quan R6/M6). Sửa bằng cấu hình server |
| **C. Tạm thời** (thử lại sau) | HTTP 429, 5xx, timeout, lỗi mạng (`HttpRequestException`, `TaskCanceledException` do timeout) | `OneDriveTransientAuthException` (có `RetryAfter` nếu có) | Không đổi trạng thái. Tôn trọng `Retry-After` (R7). Ghi log mức cảnh báo. Thử lại ở lần sau |
| **D. Không nhận diện được** | Mọi trường hợp còn lại: 4xx khác, thân phản hồi không phải JSON, thiếu trường `error` | `OneDriveUnknownAuthException` | Mặc định an toàn: **coi như tạm thời** (không khoá kho), ghi log mức lỗi. Nếu kéo dài, R14 (quá 60 ngày không làm mới được) sẽ báo |

**Quy tắc chung:**
- **Không** để thân phản hồi thô của Microsoft vào `Message` của exception (giữ NFR-SEC-01); chỉ mang `Reason`, mã HTTP và `RetryAfter`. Nội dung thô vẫn chỉ ghi log phía server như hiện nay.
- Các exception này đặt ở tầng **Application** (ví dụ `Common/Exceptions`) và được tầng Infrastructure ném ra, để worker, luồng upload và luồng đổi mã cùng nhận biết mà không phá chiều phụ thuộc kiểm bởi `LayerDependencyTests`.
- Luồng upload gặp loại A hoặc B `SHALL` trả lỗi nghiệp vụ có mã rõ ràng, không để lọt thành HTTP 500 chung chung (đây là cùng kiểu lỗi người dùng đã gặp ở ngày 9/12 khi MinIO chết).
- **Điều cần kiểm chứng:** `GraphServiceClient` có thể bọc exception của credential vào exception khác khi qua pipeline của SDK **[?]**. Builder phải xác nhận exception riêng vẫn đến được nơi bắt (kể cả qua `InnerException`) và viết test cho điều đó.

---

## 6. Phi chức năng

- **NFR-SEC-01:** Secret, refresh token, access token không bao giờ nằm trong log, response, hay `ex.Message` trả client (code hiện đã tránh ở nhánh lỗi làm mới **[Code]**; giữ nguyên).
- **NFR-SEC-02:** Không tin `Retry-After` hay `downloadUrl` vô điều kiện: giữ kiểm tra `https`, không có `UserInfo`, `AllowAutoRedirect=false` như hiện tại **[Code]**.
- **NFR-REL-01:** Mất kết nối tới Microsoft `SHALL` fail closed cho thao tác đọc/ghi, không trả file sai.
- **NFR-CMP-01:** Không đổi hành vi hiện có của Google Drive/S3; thay đổi ở §5 R3 `SHALL` có test hồi quy cho Google.

---

## 7. Tiêu chí chấp nhận và kế hoạch kiểm chứng

**Kết quả kiểm chứng (ghi sau khi chạy Task 11, 2026-12-09):** không có app Entra/tài khoản
Microsoft thật nào tồn tại ở thời điểm này ("Mình chưa tạo app trong microsoft entra chưa
tạo gì cả" — quyết định người dùng), nên **không scenario nào dưới đây được xác nhận bằng
tài khoản thật**. Trạng thái "đã xác nhận bằng test tự động" chỉ dựa trên test với
`HttpMessageHandler`/thời gian giả (mock Graph, không gọi Microsoft thật) — không chứng
minh hành vi thật của Graph API, OAuth consent thật hay token thật.

| Scenario | Trạng thái | Căn cứ |
|---|---|---|
| Refresh token xoay vòng được lưu lại (R1) | Xác nhận bằng test tự động (mock) | `tests/CleanArchCqrs.Tests/Services/Storage/OneDriveRefreshTokenCredentialTests.cs` |
| Di chuyển thư mục trên OneDrive (R2, R3) | Chưa kiểm chứng — ngoài phạm vi Đợt 1 (Q7), chưa implement | — |
| State sai (R4) | Xác nhận bằng test tự động (mock) | FE/BE test state OAuth (R4), xem `ExchangeOneDriveCodeCommandHandlerTests.cs` |
| Token bị thu hồi (R6) | Xác nhận bằng test tự động (mock) | `OneDriveAuthErrorClassifierTests.cs`, `StorageCapacitySyncWorkerOneDriveTests.cs` |
| Microsoft lỗi tạm thời không khoá kho (R16 loại C) | Xác nhận bằng test tự động (mock) | `OneDriveAuthErrorClassifierTests.cs` |
| Secret sai không khoá từng kho (R16 loại B) | Xác nhận bằng test tự động (mock) | `OneDriveAuthErrorClassifierTests.cs` |
| Thu hồi cần hai lần xác nhận (R6, R16 loại A) | Xác nhận bằng test tự động (mock) | `StorageCapacitySyncWorkerOneDriveTests.cs` |
| Cảnh báo sớm khi lâu không làm mới được (R14) | Xác nhận bằng test tự động (mock, thời gian giả) | `StorageCapacitySyncWorkerOneDriveTests.cs` |
| Kết nối lại đúng tài khoản (R15) | Xác nhận bằng test tự động (mock) | `ExchangeOneDriveCodeCommandHandlerTests.cs` |
| Kết nối lại nhầm tài khoản (R15) | Xác nhận bằng test tự động (mock) | `ExchangeOneDriveCodeCommandHandlerTests.cs` |

```gherkin
Scenario: Refresh token xoay vòng được lưu lại (R1)
  Given provider OneDrive có refresh token T1 trong DB
  When adapter làm mới và Microsoft trả T2
  Then DB chứa T2 đã mã hoá, và lần làm mới tiếp theo dùng T2

Scenario: Di chuyển thư mục trên OneDrive (R2, R3)
  Given phòng ban lưu trên provider OneDrive
  When thư mục được di chuyển trong hệ thống
  Then item vật lý được PATCH sang cha mới, ID giữ nguyên, DB và storage nhất quán

Scenario: State sai (R4)
  When callback đến với state không khớp
  Then không có lời gọi tới token endpoint và provider không đổi

Scenario: Token bị thu hồi (R6)
  When làm mới trả invalid_grant
  Then provider chuyển "cần kết nối lại" và upload mới không chọn provider đó

Scenario: Microsoft lỗi tạm thời không khoá kho (R16 loại C)
  Given provider OneDrive đang "Connected"
  When làm mới token trả HTTP 503 hoặc 429 kèm Retry-After, hoặc mạng bị ngắt
  Then provider vẫn "Connected" và vẫn nhận upload
  And lần chạy sau thử lại, tôn trọng Retry-After

Scenario: Secret sai không khoá từng kho (R16 loại B)
  When làm mới token trả error = invalid_client
  Then không provider nào chuyển sang "cần kết nối lại"
  And SystemAdmin thấy cảnh báo cấp hệ thống về client secret

Scenario: Thu hồi cần hai lần xác nhận (R6, R16 loại A)
  When làm mới trả invalid_grant ở một chu kỳ worker duy nhất
  Then provider chưa bị khoá
  When chu kỳ kế tiếp lại trả invalid_grant
  Then provider chuyển "cần kết nối lại"

Scenario: Cảnh báo sớm khi lâu không làm mới được (R14)
  Given provider OneDrive đang bật và lần làm mới thành công gần nhất cách đây 61 ngày
  Then SystemAdmin thấy cảnh báo "sắp mất kết nối" kèm nút "Kết nối lại"
  And khi một lần làm mới thành công xảy ra thì cảnh báo biến mất

Scenario: Kết nối lại đúng tài khoản (R15)
  Given provider "Microsoft OneDrive (a@outlook.com)" ở trạng thái "cần kết nối lại"
  When SystemAdmin bấm "Kết nối lại" và đăng nhập a@outlook.com
  Then token được thay, trạng thái về "Connected", Id/RootFolderId/file/quota giữ nguyên
  And không có provider mới được tạo

Scenario: Kết nối lại nhầm tài khoản (R15)
  Given provider "Microsoft OneDrive (a@outlook.com)" đang cần kết nối lại
  When SystemAdmin đăng nhập b@outlook.com ở luồng "Kết nối lại"
  Then lệnh bị từ chối kèm thông báo nêu cả hai email
  And không có provider nào được tạo hoặc thay đổi
```

**Bắt buộc test bằng tài khoản thật (đóng các mục [?]):** ID item ổn định sau move; upload nhỏ (dưới/trên ~250 MB); phần cuối không bội số 320 KiB; hành vi quota của tài khoản cá nhân; refresh token cũ còn dùng được sau khi có token mới hay không; hành vi 429 thực tế; giới hạn 400 ký tự. Không có bằng chứng thật thì không được ghi các mục này là "đã xác nhận".

**Trạng thái các mục `[?]` ở trên (ghi ngày 2026-12-09):** toàn bộ **chưa kiểm chứng** —
chưa có app registration Entra, nên không đăng nhập được tài khoản Microsoft thật để chạy
Step 3 của Task 11 (kết nối hai tài khoản, upload >100 MiB, thu hồi quyền, v.v.). Cụ thể:
- ID item ổn định sau move: **chưa kiểm chứng**
- Upload nhỏ / trên ~250 MB: **chưa kiểm chứng**
- Phần cuối không bội số 320 KiB: **chưa kiểm chứng**
- Hành vi quota tài khoản cá nhân: **chưa kiểm chứng**
- Refresh token cũ còn dùng được sau khi có token mới: **chưa kiểm chứng**
- Hành vi 429 thực tế (so với mock): **chưa kiểm chứng**
- Giới hạn 400 ký tự: **chưa kiểm chứng**

Lý do chung: chưa tạo app Entra (quyết định người dùng, 2026-12-09: "Mình chưa tạo app
trong microsoft entra chưa tạo gì cả"). Khi có app Entra, lặp lại đúng Step 3 của
`.superpowers/sdd/PLAN/task-11-brief.md` để đóng các mục này.

**Test tự động:** unit test với `HttpMessageHandler` giả cho R1, R4, R6, R7, R9, R11, R15 (cả hai nhánh email khớp và không khớp), cộng test thời gian giả cho R14; test hợp đồng cho `IStorageTreeOperations` dùng chung giữa Google và OneDrive (R2, R3); guardrail kiến trúc hiện có phải vẫn xanh.

---

## 8. Quyết định còn mở

Q1 (tài khoản cá nhân), Q2 (delegated, nhiều tài khoản) và Q3 (secret phía server) đã chốt ở §0; Q4 (nhiều provider) đã đổi thành **có**. Còn lại:

| # | Câu hỏi | Gợi ý của AI | Vì sao quan trọng |
|---|---|---|---|
| Q6 | Đã tạo app registration trong Microsoft Entra và có Client ID + Secret chưa? | Cần có trước khi test thật | Không có thì không kiểm chứng được các mục `[?]` ở §7; code chỉ test được bằng mock |
| Q7 | Làm một lượt hay **hai đợt**? Đợt 1: R1, R4–R9, R11–R16 (kết nối nhiều tài khoản, token bền, không lộ secret, cảnh báo sớm, kết nối lại một cú bấm). Đợt 2: R2, R3 (di chuyển thư mục, khôi phục vị trí lưu) | Hai đợt | Đợt 1 đã đạt mục tiêu "bấm nút để thêm OneDrive và dùng lưu trữ" và vá rủi ro mất token (G1). Đợt 2 sửa code đang chạy cho Google (3 điểm ở G3) và cần test thật về ID item sau khi di chuyển, nên rủi ro hồi quy cao hơn |
| Q5 | FE có cần widget upload riêng cho OneDrive như `GoogleDriveUploadWidget` không? | Không (AI tự quyết) | Chỉ xác nhận lại khi xem FE sau merge; không chặn việc duyệt spec |

---

## 9. Nguồn tham khảo

- [driveItem: createUploadSession](https://learn.microsoft.com/graph/api/driveitem-createuploadsession): bội số 320 KiB, dưới 60 MiB mỗi request
- [Refresh tokens in the Microsoft identity platform](https://learn.microsoft.com/entra/identity-platform/refresh-tokens): 90 ngày mặc định, thay thế sau mỗi lần dùng
- [Microsoft Graph throttling guidance](https://learn.microsoft.com/graph/throttling): 429 và Retry-After
- [Restrictions and limitations in OneDrive and SharePoint](https://support.microsoft.com/office/restrictions-and-limitations-in-onedrive-and-sharepoint-64883a5d-228e-48f5-b3d2-eb39e07630fa): ký tự cấm, 400 ký tự, 250 GB
- [Register an application (Graph)](https://learn.microsoft.com/graph/auth-register-app-v2) và [Supported account types](https://learn.microsoft.com/entra/identity-platform/supported-accounts-validation): loại tài khoản, secret tối đa 24 tháng
- [Quota resource type](https://learn.microsoft.com/graph/api/resources/quota) và [driveItem](https://learn.microsoft.com/graph/api/resources/driveitem): quota, `downloadUrl`
- Nội bộ: `docs/quota-feature/drive-onedrive-api-survey.md` (khảo sát chưa kiểm chứng bằng tài khoản thật)

---

## 10. Phạm vi khoá và phê duyệt

- **Locked Scope:** adapter OneDrive, luồng kết nối OAuth (BE+FE), ba điểm khoá cứng Google ở G3, test tương ứng.
- **Out of Scope:** đổi nền tảng storage khác, đồng bộ máy khách, đếm dung lượng theo thư mục bằng Graph.

```text
AI RECOMMENDATION: PENDING HUMAN REVIEW
HUMAN DECISION REQUIRED: Trả lời Q6, Q7 ở §8, rồi ghi APPROVED / REVISE / REJECTED.
NEXT STEP: Sau khi APPROVED mới viết PLAN.md; không implement trước đó.
```
