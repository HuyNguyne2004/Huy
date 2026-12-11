# Kết nối Amazon S3 làm kho lưu trữ ngang hàng — Kế hoạch thực hiện

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** SystemAdmin thêm được kho Amazon S3 (hoặc MinIO) từ giao diện, và provider S3 hoạt động ngang hàng với Google Drive / OneDrive mà không làm hỏng chức năng nào đang chạy.

**Architecture:** Backend đã hỗ trợ S3 gần đủ — chỉ sửa `S3StorageService` ở hai chỗ: thêm `forcePathStyle` suy ra từ endpoint, và cho hai thao tác thư mục trả về thành công rỗng thay vì ném. Frontend thêm nhánh thứ ba vào `ConnectProviderModal` đang có, với toàn bộ logic thuần (suy ra cờ, dựng configJson, validate, ước tính chi phí) tách ra một module riêng để test không cần render.

**Tech Stack:** .NET 8, AWSSDK.S3 4.0.104.3, xUnit · React 19, TypeScript, Vite, Vitest, React Testing Library, lucide-react

**Spec:** `docs/superpowers/specs/2026-12-07-ket-noi-amazon-s3-ui-design.md`

**Nhánh:** `feature/connect-amazon-s3` trên cả `Cloud-DMS` và `Cloud-DMS-FE` (đã tạo).

## Global Constraints

- Không thêm endpoint API mới. `POST /api/admin/storage-providers` và `POST /api/admin/storage-providers/test` đã nhận `type = 3`.
- Không sửa `ConnectStorageProviderCommand`, `UpdateStorageProviderCommand`, `TestStorageProviderConnectionCommand`.
- Không chạm hai nhánh OAuth (Google, OneDrive) trong `ConnectProviderModal.tsx`, gồm hai `useEffect` lắng nghe `postMessage`.
- Clean Architecture: `LayerDependencyTests` phải xanh.
- Mọi chuỗi hiển thị bằng tiếng Việt.
- 1 GB = 1024³ byte = `1073741824`.
- Đơn giá ước tính lưu trữ: **$0.025 / GB / tháng** (region Sydney).
- Quy tắc suy ra `forcePathStyle`: host endpoint kết thúc bằng `.amazonaws.com` (không phân biệt hoa thường) → `false`; còn lại → `true`.
### Quy ước commit

- **Tiếng Việt không dấu.**
- **Tuyệt đối không có dòng `Co-Authored-By`, không nhắc Claude hay bất kỳ tên model nào**, ở cả commit message lẫn mô tả pull request.
- **Một commit cho một task.** Không commit theo từng bước. Mỗi commit phải tự đứng được: test của nó xanh, build không vỡ.
- **Không commit rác:** không có commit kiểu `wip`, `fix typo`, `update`, `sua lai`. Lỡ cần sửa trong cùng một task thì gộp vào commit của task đó trước khi sang task sau.
- Không commit `Cloud-DMS-FE/dist/` — nó bị track trong git nên build sẽ sinh diff. Chỉ `git add` đúng các file đã liệt kê trong task.

**Khuôn commit message:**

```
<type>(<scope>): <tom tat mot dong, khong dau, duoi 72 ky tu>

<Mot doan: van de dang gap hoac yeu cau dan toi thay doi nay, va vi sao
chon cach lam nay thay vi cach khac. Day la phan quan trong nhat —
diff da noi "lam gi" roi.>

- <thay doi cu the 1>
- <thay doi cu the 2>

Kiem chung: <lenh test da chay>
Ke hoach: docs/superpowers/plans/2026-12-07-ket-noi-amazon-s3-ui.md (Task N)
```

`type` dùng `feat` hoặc `fix`. `scope` là vùng chức năng (`storage`, `system-admin`).

## Review Focus

Năm nhóm đầu vào mà spec ngụ ý nhưng không task nào tự nhiên chạm tới. Mỗi dòng đã được gắn test vào task sở hữu code:

1. **Endpoint thiếu scheme** (`s3.ap-southeast-2.amazonaws.com`) — server trả `Invalid S3 provider configuration.` không nói vì sao. Phải chặn ở client với thông báo rõ. → Task 2.
2. **Bucket có dấu chấm** + virtual-hosted-style → lỗi chứng chỉ TLS khó hiểu. Phải chặn ở client. → Task 2.
3. **Dung lượng trần rỗng, 0, hoặc không phải số** → `capacityBytes = 0` làm constructor ném. Phải chặn ở client. → Task 2.
4. **Dung lượng trần rất lớn** (trên ~8.000.000 GB) vượt `Number.MAX_SAFE_INTEGER` khi nhân 1024³, làm `capacityBytes` sai âm thầm. Phải chặn ở client. → Task 2.
5. **Host endpoint viết hoa** (`S3.AP-SOUTHEAST-2.AMAZONAWS.COM`) — so khớp phân biệt hoa thường sẽ suy ra `forcePathStyle` sai. → Task 1 và Task 2.

---

### Task 1: `S3StorageService` — suy ra `forcePathStyle`, bỏ ném ở thao tác thư mục

Repo: `Cloud-DMS`

**Files:**
- Modify: `src/CleanArchCqrs.Infrastructure/Services/Storage/S3StorageService.cs`
- Test: `tests/CleanArchCqrs.Tests/Services/Storage/S3StorageServiceTests.cs` (tạo mới)

**Interfaces:**
- Consumes: không có.
- Produces: `S3StorageService` nhận thêm trường `forcePathStyle` (bool, không bắt buộc) trong `rawConfigJson`; thêm property công khai `public bool ForcePathStyle { get; }` để test đọc được giá trị đã suy ra.

- [ ] **Step 1: Viết test thất bại**

Tạo `tests/CleanArchCqrs.Tests/Services/Storage/S3StorageServiceTests.cs`, namespace `CleanArchCqrs.Tests.Services.Storage`, lớp `public sealed class S3StorageServiceTests`.

Một helper dựng config, mặc định endpoint AWS:

```csharp
private static string Config(string endpoint, bool? forcePathStyle = null) =>
    System.Text.Json.JsonSerializer.Serialize(new Dictionary<string, object?>
    {
        ["endpoint"] = endpoint,
        ["bucket"] = "clouddms-test",
        ["region"] = "ap-southeast-2",
        ["accessKey"] = "AKIAEXAMPLE",
        ["secretKey"] = "secret-example",
        ["capacityBytes"] = 53687091200L,
        ["forcePathStyle"] = forcePathStyle,
    });
```

Sáu `[Fact]`:

```csharp
[Theory]
[InlineData("https://s3.ap-southeast-2.amazonaws.com")]
[InlineData("https://S3.AP-SOUTHEAST-2.AMAZONAWS.COM")]
public void EndpointAws_ThiForcePathStyleLaFalse(string endpoint)
{
    using var sut = new S3StorageService(Config(endpoint));
    Assert.False(sut.ForcePathStyle);
}

[Fact]
public void EndpointKhongPhaiAws_ThiForcePathStyleLaTrue()
{
    using var sut = new S3StorageService(Config("http://localhost:9000"));
    Assert.True(sut.ForcePathStyle);
}

[Fact]
public void CoTruongForcePathStyle_ThiDungGiaTriDoChuKhongSuyRa()
{
    using var sut = new S3StorageService(Config("https://s3.ap-southeast-2.amazonaws.com", forcePathStyle: true));
    Assert.True(sut.ForcePathStyle);
}

[Fact]
public async Task MoveItemAsync_KhongNem()
{
    using var sut = new S3StorageService(Config("https://s3.ap-southeast-2.amazonaws.com"));
    await sut.MoveItemAsync("objects/abc", "objects", CancellationToken.None);
}

[Fact]
public async Task DeleteFolderAsync_KhongNem()
{
    using var sut = new S3StorageService(Config("https://s3.ap-southeast-2.amazonaws.com"));
    await sut.DeleteFolderAsync("objects", CancellationToken.None);
}
```

- [ ] **Step 2: Chạy test, xác nhận fail**

Run: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~S3StorageServiceTests"`
Expected: FAIL — biên dịch lỗi vì `ForcePathStyle` chưa tồn tại.

- [ ] **Step 3: Sửa `S3StorageService.cs`**

Trong lớp lồng `S3StorageSettings`, thêm `public bool? ForcePathStyle { get; set; }`.

Trong constructor, sau khi validate endpoint, tính và gán property công khai mới `public bool ForcePathStyle { get; }`:

```csharp
ForcePathStyle = _settings.ForcePathStyle
    ?? !endpoint.Host.EndsWith(".amazonaws.com", StringComparison.OrdinalIgnoreCase);
```

rồi truyền `ForcePathStyle = ForcePathStyle` vào `AmazonS3Config` thay cho hằng `true` đang có.

Đổi `MoveItemAsync` và `DeleteFolderAsync` thành `=> Task.CompletedTask`. Giữ comment giải thích vì sao đây không phải nuốt lỗi: S3 không có cây thư mục, key phẳng và bất biến, cây nằm ở MySQL.

Không đụng `UploadPartAsync` — nó vẫn phải ném `PROXY_UPLOAD_NOT_SUPPORTED`.

- [ ] **Step 4: Chạy test, xác nhận pass**

Run: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj --filter "FullyQualifiedName~S3StorageServiceTests"`
Expected: PASS, 6 test.

- [ ] **Step 5: Chạy toàn bộ test backend**

Run: `dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj`
Expected: PASS. Không test nào đang dựa vào việc hai hàm kia ném.

- [ ] **Step 6: Commit**

```bash
git add src/CleanArchCqrs.Infrastructure/Services/Storage/S3StorageService.cs tests/CleanArchCqrs.Tests/Services/Storage/S3StorageServiceTests.cs
git commit -m @'
feat(storage): S3 suy ra forcePathStyle tu endpoint va bo nem o thao tac thu muc

S3StorageService dang hardcode ForcePathStyle = true. Dung cho MinIO nhung
AWS dung virtual-hosted-style, nen cau hinh cung mot gia tri se chay duoc
cho mot ben va hong o ben kia. Khong dat mac dinh co dinh: suy ra tu host
endpoint, va van ghi de duoc bang truong forcePathStyle trong config.

MoveItemAsync va DeleteFolderAsync truoc day nem NotSupportedException.
PhysicalMoveService duyet moi hang ExternalFolder cua mot node truoc khi
ghi DB, nen chi can mot manh tung roi vao S3 la chuc nang chuyen thu muc
chet hoan toan, ke ca voi thu muc chi chua file Google Drive. S3 khong co
cay thu muc that (key phang va bat bien, cay nam o MySQL) nen hai thao tac
nay tra ve thanh cong rong thay vi bao loi cho mot viec khong can lam.

- Them S3StorageSettings.ForcePathStyle (bool?, khong bat buoc)
- Them property cong khai ForcePathStyle de test doc duoc gia tri da suy ra
- So khop ten mien khong phan biet hoa thuong
- 6 test moi trong S3StorageServiceTests

Kiem chung: dotnet test tests/CleanArchCqrs.Tests/CleanArchCqrs.Tests.csproj
Ke hoach: docs/superpowers/plans/2026-12-07-ket-noi-amazon-s3-ui.md (Task 1)
'@
```

---

### Task 2: Module logic thuần cho cấu hình S3 (FE)

Repo: `Cloud-DMS-FE`

**Files:**
- Create: `src/features/system-admin/components/s3Config.ts`
- Test: `src/features/system-admin/components/s3Config.test.ts`

**Interfaces:**
- Consumes: không có.
- Produces:

```ts
export interface S3FormInput {
  endpoint: string;
  bucket: string;
  region: string;
  accessKey: string;
  secretKey: string;
  capacityGb: string;          // nguyên văn người dùng gõ
  forcePathStyle?: boolean;    // chỉ có khi người dùng lật checkbox ở Task 5
}

export const S3_STORAGE_USD_PER_GB_MONTH = 0.025;
export const S3_MAX_CAPACITY_GB = 1_000_000;

export function deriveForcePathStyle(endpoint: string): boolean;
export function validateS3Form(input: S3FormInput): string | null;   // null = hợp lệ
export function buildS3ConfigJson(input: S3FormInput): string;
export function isPathStyleMismatchError(message: string): boolean;
export function estimateMonthlyCostUsd(capacityGb: string): number | null;
```

- [ ] **Step 1: Viết test thất bại**

Tạo `s3Config.test.ts`. Một `baseInput` hợp lệ dùng chung:

```ts
const baseInput: S3FormInput = {
  endpoint: 'https://s3.ap-southeast-2.amazonaws.com',
  bucket: 'clouddms-test',
  region: 'ap-southeast-2',
  accessKey: 'AKIAEXAMPLE',
  secretKey: 'secret-example',
  capacityGb: '50',
};
```

`deriveForcePathStyle`:
- `'https://s3.ap-southeast-2.amazonaws.com'` → `false`
- `'https://S3.AP-SOUTHEAST-2.AMAZONAWS.COM'` → `false`
- `'http://localhost:9000'` → `true`
- `'https://minio.noi-bo.vn'` → `true`

`validateS3Form` trả `null` với `baseInput`, và trả chuỗi tiếng Việt khác `null` với từng trường hợp:
- endpoint `'s3.ap-southeast-2.amazonaws.com'` (thiếu scheme)
- endpoint `'ftp://s3.amazonaws.com'` (scheme không phải http/https)
- bucket `'kho.cua.toi'` khi `deriveForcePathStyle` là `false` (dấu chấm + virtual-hosted)
- bucket `'ab'` (dưới 3 ký tự) và `'A'.repeat(64)` (trên 63 ký tự)
- bucket `'Kho-Test'` (có chữ hoa)
- `capacityGb` là `''`, `'0'`, `'abc'`
- `capacityGb` là `'2000000'` (vượt `S3_MAX_CAPACITY_GB`)
- thiếu `accessKey` hoặc `secretKey`

Ghi chú: bucket `'kho.cua.toi'` **hợp lệ** khi endpoint là MinIO (`http://localhost:9000`), vì path-style không dùng tên bucket trong hostname. Thêm một test cho trường hợp đó.

`buildS3ConfigJson` với `baseInput` → `JSON.parse` ra đúng:

```ts
{
  endpoint: 'https://s3.ap-southeast-2.amazonaws.com',
  bucket: 'clouddms-test',
  region: 'ap-southeast-2',
  accessKey: 'AKIAEXAMPLE',
  secretKey: 'secret-example',
  capacityBytes: 53687091200,   // 50 * 1024**3
  forcePathStyle: false,
}
```

Thêm hai test:
- Mọi trường chuỗi được `trim()` — truyền `'  AKIAEXAMPLE  '` thì kết quả không có khoảng trắng.
- Khi `input.forcePathStyle` có giá trị, nó thắng giá trị suy ra: `{ ...baseInput, forcePathStyle: true }` → `forcePathStyle: true`.

`isPathStyleMismatchError`:
- `'Lỗi kiểm tra kết nối: The bucket you are attempting to access must be addressed using the specified endpoint. (PermanentRedirect)'` → `true`
- `'Lỗi kiểm tra kết nối: SignatureDoesNotMatch'` → `false`
- `''` → `false`

`estimateMonthlyCostUsd`: `'50'` → `1.25`; `'0'` và `'abc'` và `''` → `null`.

- [ ] **Step 2: Chạy test, xác nhận fail**

Run: `npx vitest run src/features/system-admin/components/s3Config.test.ts`
Expected: FAIL — không tìm thấy module `./s3Config`.

- [ ] **Step 3: Viết `s3Config.ts`**

Dùng `new URL(endpoint)` trong `try/catch` để phân tích endpoint; URL không hợp lệ thì `deriveForcePathStyle` trả `true` và `validateS3Form` trả thông báo "Endpoint phải bắt đầu bằng https:// (hoặc http:// khi chạy MinIO trên máy)".

`validateS3Form` trả thông báo đầu tiên gặp được, không gom danh sách. Thông báo nêu đúng trường sai và cách sửa.

`buildS3ConfigJson` không được gọi khi `validateS3Form` trả khác `null` — nó giả định đầu vào đã hợp lệ.

- [ ] **Step 4: Chạy test, xác nhận pass**

Run: `npx vitest run src/features/system-admin/components/s3Config.test.ts`
Expected: PASS.

- [ ] **Step 5: Commit**

```bash
git add src/features/system-admin/components/s3Config.ts src/features/system-admin/components/s3Config.test.ts
git commit -m @'
feat(system-admin): module logic thuan cho cau hinh S3

ConnectProviderModal.tsx da khoang 900 dong. Nhoi them phan suy ra
forcePathStyle, validate, doi GB sang byte va uoc tinh chi phi vao do thi
chi test duoc bang cach render ca modal, trong khi day la phan logic de
sai nhat. Tach ra module thuan de test bang goi ham.

Validate chan truoc bon dau vao ma server se tu choi bang thong bao kho
hieu: endpoint thieu scheme, bucket co dau cham khi dung virtual-hosted
(hong chung chi TLS), dung luong tran rong hoac bang 0, va dung luong tran
qua lon lam phep nhan 1024^3 vuot Number.MAX_SAFE_INTEGER.

- deriveForcePathStyle, validateS3Form, buildS3ConfigJson
- isPathStyleMismatchError, estimateMonthlyCostUsd
- Trim moi truong chuoi truoc khi dung config

Kiem chung: npx vitest run src/features/system-admin/components/s3Config.test.ts
Ke hoach: docs/superpowers/plans/2026-12-07-ket-noi-amazon-s3-ui.md (Task 2)
'@
```

---

### Task 3: Nhãn và kiểu cho provider loại 3

Repo: `Cloud-DMS-FE`

**Files:**
- Modify: `src/features/system-admin/types/systemAdmin.dto.ts:181`
- Modify: `src/features/system-admin/api/systemAdminQueries.ts:242`
- Modify: `src/features/system-admin/components/EditProviderModal.tsx`
- Create: `src/features/system-admin/types/storageProviderType.ts`
- Test: `src/features/system-admin/types/storageProviderType.test.ts`

**Interfaces:**
- Consumes: không có.
- Produces: `export function storageProviderTypeName(type: number): string` — dùng ở `systemAdminQueries.ts` thay cho chuỗi ba nhánh ternary đang có.

- [ ] **Step 1: Viết test thất bại**

`storageProviderType.test.ts`: `storageProviderTypeName` trả `'Local Storage'` cho `0`, `'Google Drive'` cho `1`, `'OneDrive'` cho `2`, `'Amazon S3'` cho `3`, và `'Không xác định'` cho `99`.

- [ ] **Step 2: Chạy test, xác nhận fail**

Run: `npx vitest run src/features/system-admin/types/storageProviderType.test.ts`
Expected: FAIL — không tìm thấy module.

- [ ] **Step 3: Viết `storageProviderType.ts` và nối vào ba chỗ dùng**

- Tạo `storageProviderTypeName`.
- `systemAdminQueries.ts:242`: thay `p.type === 1 ? ... : p.type === 2 ? ... : 'Local Storage'` bằng `p.typeName || storageProviderTypeName(p.type)`. Giữ nguyên ưu tiên `typeName` từ server.
- `systemAdmin.dto.ts:181`: `StorageProviderTypeEnum` thành `0 | 1 | 2 | 3`, sửa luôn comment.
- `EditProviderModal.tsx`: khi `providerTypeNum === 3`, nhãn ô cấu hình thành `'Cấu hình S3 mới (JSON)'`, placeholder thành JSON S3 sáu trường, chú thích dưới ô và dòng trạng thái `'Đang kết nối thử đến Google Drive...'` đổi theo loại provider. Giữ nguyên luồng: vẫn phải dán lại toàn bộ cấu hình.

Về cột tài khoản ở spec §5.5: **không phải làm gì.** `StorageProvidersView.tsx:273` đã bọc trong `p.accountEmail && (...)`, nên `accountEmail` null của provider S3 không render ra chuỗi rỗng. Đã kiểm, ghi ở đây để khỏi đi tìm.

- [ ] **Step 4: Chạy test và lint**

Run: `npx vitest run src/features/system-admin/types/storageProviderType.test.ts`
Expected: PASS.

Run: `npm.cmd run lint`
Expected: không lỗi.

- [ ] **Step 5: Commit**

```bash
git add src/features/system-admin/types/ src/features/system-admin/api/systemAdminQueries.ts src/features/system-admin/components/EditProviderModal.tsx
git commit -m @'
feat(system-admin): hien dung nhan Amazon S3 cho provider loai 3

systemAdminQueries.ts dung chuoi ternary ba nhanh, nen type = 3 roi vao
nhanh mac dinh va hien sai la "Local Storage". EditProviderModal.getNumericType
da nhan dien chuoi co "s3" nhung khong bao gio nhan duoc chuoi do vi nhan
dau vao sai. Dua phep anh xa ra mot ham thuan de ca hai cho dung chung va
test duoc.

EditProviderModal con ghi cung chu cho Google Drive o nhan o nhap,
placeholder va dong trang thai dang cho — doi theo loai provider.

- storageProviderTypeName(type) thay cho ternary
- StorageProviderTypeEnum them gia tri 3
- Cot tai khoan khong phai sua: StorageProvidersView da boc dieu kien
  accountEmail nen gia tri null cua S3 khong render ra chuoi rong

Kiem chung: npx vitest run src/features/system-admin/types/storageProviderType.test.ts; npm.cmd run lint
Ke hoach: docs/superpowers/plans/2026-12-07-ket-noi-amazon-s3-ui.md (Task 3)
'@
```

---

### Task 4: Tab Amazon S3 trong `ConnectProviderModal`

Repo: `Cloud-DMS-FE`

**Files:**
- Modify: `src/features/system-admin/components/ConnectProviderModal.tsx`
- Test: `src/features/system-admin/components/ConnectProviderModal.s3.test.tsx` (tạo mới)

**Interfaces:**
- Consumes: `buildS3ConfigJson`, `validateS3Form`, `estimateMonthlyCostUsd`, `S3FormInput`, `S3_STORAGE_USD_PER_GB_MONTH` từ Task 2.
- Produces: `providerType` mở rộng thành `1 | 2 | 3`; state S3 nằm trong component, không xuất ra ngoài.

- [ ] **Step 1: Viết test thất bại**

`ConnectProviderModal.s3.test.tsx`, mock `../api/systemAdminCommands` giống `EditHeadroomModal.test.tsx` (mock cả `getGoogleDriveOAuthConfigApi` trả `{ configured: false }` để `useEffect` lúc mở modal không nổ).

Bốn test:

1. **Hiện tab Amazon S3 và sáu ô nhập.** Render modal mở, bấm tab `Amazon S3`, thấy các nhãn `Endpoint`, `Bucket`, `Region`, `Access Key ID`, `Secret Access Key`, `Dung lượng trần`.
2. **Lưu gửi đúng payload.** Điền sáu ô bằng `baseInput` của Task 2, submit form, `expect(connectStorageProviderApi)` được gọi một lần với `type: 3` và `JSON.parse(configJson)` khớp đối tượng kỳ vọng ở Task 2 (gồm `capacityBytes: 53687091200` và `forcePathStyle: false`).
3. **Form sai thì không gọi API.** Để `capacityGb` rỗng rồi submit — `connectStorageProviderApi` không được gọi, và thông báo lỗi từ `validateS3Form` hiện trên màn hình.
4. **Hiện ước tính chi phí.** Gõ `50` vào ô dung lượng, màn hình có chuỗi chứa `1.25`.

- [ ] **Step 2: Chạy test, xác nhận fail**

Run: `npx vitest run src/features/system-admin/components/ConnectProviderModal.s3.test.tsx`
Expected: FAIL — không tìm thấy tab `Amazon S3`.

- [ ] **Step 3: Sửa `ConnectProviderModal.tsx`**

- `useState<1 | 2>(1)` → `useState<1 | 2 | 3>(1)`.
- Thêm sáu state chuỗi cho S3 và một `s3ForcePathStyleOverride: boolean | undefined` (Task 5 dùng).
- `getEffectiveConfigJson()`: thêm nhánh đầu `if (providerType === 3) return buildS3ConfigJson({...})`. Giữ nguyên hai nhánh cũ.
- `handleTestConnection` và `handleSave`: thêm nhánh `providerType === 3` gọi `validateS3Form` trước; sai thì `setTestResult({ success: false, message })` rồi `return`. Không đụng điều kiện của hai loại kia.
- `handleFileUpload`: nhánh `else` hiện tại gán vào `oneDriveJson` cho **mọi** loại khác 1 — thêm điều kiện để loại 3 không rơi vào đó.
- Thêm nút tab thứ ba, theo đúng khuôn hai nút đang có.
- Thêm khối JSX form S3 theo phác thảo ở spec §5.2, gồm dòng ước tính chi phí dưới ô dung lượng và dòng cảnh báo về việc sửa trần phải nhập lại Secret Access Key. `Secret Access Key` dùng `type="password"`.
- Khối "tải file JSON" ở cuối modal đang hiện khi `!(providerType === 1 && googleInputMode === 'oauth')` — loại 3 không có file credential nên phải ẩn.

- [ ] **Step 4: Chạy test, xác nhận pass**

Run: `npx vitest run src/features/system-admin/components/ConnectProviderModal.s3.test.tsx`
Expected: PASS, 4 test.

- [ ] **Step 5: Chạy toàn bộ test FE và lint**

Run: `npm.cmd test`
Expected: PASS — đặc biệt không test nào của Google/OneDrive vỡ.

Run: `npm.cmd run lint`
Expected: không lỗi.

- [ ] **Step 6: Commit**

```bash
git add src/features/system-admin/components/ConnectProviderModal.tsx src/features/system-admin/components/ConnectProviderModal.s3.test.tsx
git commit -m @'
feat(system-admin): them tab ket noi Amazon S3

Backend da nhan type = 3 tu lau nhung SysAdmin khong co duong nao them kho
S3 tu giao dien: modal khai providerType la 1 | 2. Day la cho duy nhat chan
viec dung Amazon S3 trong he thong.

Them nhanh thu ba, khong cham mot dong nao cua hai nhanh OAuth dang chay.
Chon cach nay thay vi tach moi provider thanh mot component rieng: S3 la
loai provider cuoi cung trong ba loai du an nham toi, con viec boc hai
nhanh OAuth ra ngoai se dung vao hai useEffect lang nghe postMessage —
phan de vo nhat, va khong lien quan gi toi S3.

Nhap dung luong bang GB va hien uoc tinh chi phi ngay duoi o, de nguoi van
hanh thay duoc hau qua tien bac cua con so minh dat: S3 khong co han muc
nen tran la chinh sach tu khai, he thong khong kiem chung duoc voi AWS.

- providerType mo rong thanh 1 | 2 | 3
- getEffectiveConfigJson them nhanh S3, goi buildS3ConfigJson
- handleFileUpload: loai 3 khong con roi vao nhanh else ghi vao oneDriveJson
- An khoi tai file JSON voi loai 3 vi S3 khong co file credential

Kiem chung: npm.cmd test; npm.cmd run lint
Ke hoach: docs/superpowers/plans/2026-12-07-ket-noi-amazon-s3-ui.md (Task 4)
'@
```

---

### Task 5: Hiện ô `path-style` khi bucket từ chối kiểu địa chỉ

Repo: `Cloud-DMS-FE`

**Files:**
- Modify: `src/features/system-admin/components/ConnectProviderModal.tsx`
- Modify: `src/features/system-admin/components/ConnectProviderModal.s3.test.tsx`

**Interfaces:**
- Consumes: `isPathStyleMismatchError` từ Task 2; state `s3ForcePathStyleOverride` từ Task 4.
- Produces: không có.

- [ ] **Step 1: Viết test thất bại**

Thêm hai test vào `ConnectProviderModal.s3.test.tsx`:

1. **Lỗi `PermanentRedirect` thì hiện ô chọn.** Mock `testStorageProviderConnectionApi` trả `{ success: false, message: 'Lỗi kiểm tra kết nối: The bucket you are attempting to access must be addressed using the specified endpoint. (PermanentRedirect)' }`. Điền form S3, bấm Kiểm tra kết nối, chờ hiện checkbox có nhãn chứa `path-style`. Khẳng định checkbox **không** tồn tại trước khi bấm.
2. **Lật ô chọn rồi thử lại thì gửi `forcePathStyle: true`.** Sau test trên, tick checkbox, bấm Kiểm tra kết nối lần nữa, lần gọi thứ hai có `JSON.parse(configJson).forcePathStyle === true`.

Thêm một test nữa: lỗi **khác** (`'Lỗi kiểm tra kết nối: SignatureDoesNotMatch'`) thì checkbox không hiện.

- [ ] **Step 2: Chạy test, xác nhận fail**

Run: `npx vitest run src/features/system-admin/components/ConnectProviderModal.s3.test.tsx`
Expected: FAIL — không tìm thấy checkbox.

- [ ] **Step 3: Sửa `ConnectProviderModal.tsx`**

Trong khối hiển thị `testResult` khi thất bại, nếu `providerType === 3 && isPathStyleMismatchError(testResult.message)` thì hiện thêm:
- Một dòng tiếng Việt giải thích bucket không nhận kiểu địa chỉ đang dùng.
- Một checkbox buộc vào `s3ForcePathStyleOverride`, nhãn `Dùng path-style thay vì virtual-hosted`.
- Một dòng nhắc bấm Kiểm tra kết nối lại.

`s3ForcePathStyleOverride` khi khác `undefined` được truyền vào `buildS3ConfigJson` qua trường `forcePathStyle` — Task 2 đã lo phần ưu tiên.

Khi đổi bất kỳ ô nhập S3 nào, đặt lại `s3ForcePathStyleOverride` về `undefined` để endpoint mới được suy ra lại từ đầu.

- [ ] **Step 4: Chạy test, xác nhận pass**

Run: `npx vitest run src/features/system-admin/components/ConnectProviderModal.s3.test.tsx`
Expected: PASS, 7 test.

- [ ] **Step 5: Chạy toàn bộ test FE và lint**

Run: `npm.cmd test` và `npm.cmd run lint`
Expected: PASS, không lỗi.

- [ ] **Step 6: Commit**

```bash
git add src/features/system-admin/components/ConnectProviderModal.tsx src/features/system-admin/components/ConnectProviderModal.s3.test.tsx
git commit -m @'
feat(system-admin): hien o path-style khi bucket tu choi kieu dia chi

forcePathStyle suy ra tu endpoint dung cho AWS va MinIO, nhung quy tac nao
cung co truong hop sai. Khi suy sai, AWS tra PermanentRedirect — mot thong
bao ma nguoi van hanh khong co cach nao noi duoc voi mot co ho chua tung
nghe ten.

Dat san mot checkbox tren form la cach chac chan sinh ra loi khong ai lan
ra: no mac dinh sai am tham. Thay vao do chi hien o chon khi dung no la
cau tra loi — tuc la khi kiem tra ket noi that bai dung vi ly do do.

Doi bat ky o nhap S3 nao se dat lai lua chon ve khong xac dinh, de endpoint
moi duoc suy ra lai tu dau thay vi giu lua chon cua endpoint cu.

Kiem chung: npm.cmd test; npm.cmd run lint
Ke hoach: docs/superpowers/plans/2026-12-07-ket-noi-amazon-s3-ui.md (Task 5)
'@
```

---

## Sau khi xong năm task: chạy thật

Phần này người dùng tự làm, theo mục 7 của spec. Không phải task tự động.

Chuẩn bị trên AWS trước: bucket ở `ap-southeast-2`, IAM user chỉ có quyền trên bucket đó, lifecycle rule abort incomplete multipart sau 1 ngày, và CORS cho `https://localhost:8443` với `ExposeHeaders: ["ETag"]`.

Năm bước nghiệm thu, theo thứ tự:

1. Thêm provider S3 từ giao diện SysAdmin, Kiểm tra kết nối báo thành công.
2. Provider hiện trên danh sách với nhãn **Amazon S3**.
3. Cấp quota xuống một user trên provider S3, user đó upload và tải lại được một file.
4. Cấp cho một user quota nhỏ trên cả S3 lẫn Google Drive, upload file lớn hơn từng phần quota lẻ. Kiểm `FileChunks`: nhiều hàng, `StorageProviderId` khác nhau, tất cả `Status = OnDrive`. Tải file về, hash khớp bản gốc.
5. Kéo một thư mục sang thư mục khác **sau khi** đã có mảnh nằm trên S3 — phải chạy bình thường. Đây là bước quan trọng nhất: nó kiểm đúng chỗ mà thêm S3 có thể làm hỏng thứ đang chạy.

Nếu bước 1 báo `PermanentRedirect`, tick ô path-style vừa hiện ra rồi thử lại — đó là đường đã thiết kế sẵn cho tình huống này.
