# Kết nối Amazon S3 làm kho lưu trữ ngang hàng

- **Ngày:** 2026-12-07
- **Phạm vi:** Backend `Cloud-DMS` + Frontend `Cloud-DMS-FE`
- **Nhánh:** `feature/connect-amazon-s3` (cả hai repo), rẽ từ `fix/file-upload` và `fix/quota-fetch-loop`
- **Liên quan:** `2026-12-02-chunked-multi-provider-storage-design.md` (cắt mảnh nhiều provider), `.sdd/features/system-admin/get-storage-providers/SPEC.md`

## 1. Mục đích

Mục tiêu sản phẩm: doanh nghiệp không phải mua dung lượng lớn, mà gom nhiều tài khoản kho rời rạc thành một pool duy nhất. Hệ thống đã hỗ trợ Google Drive và OneDrive. Amazon S3 là loại thứ ba.

**Trạng thái hiện tại, đã xác minh bằng đọc code ngày 2026-12-07:**

Backend đã hỗ trợ S3 gần như đầy đủ. `S3StorageService` (389 dòng) implement `IStorageService`, `IMultipartObjectStorage`, `IIntentObjectStorage`, `IRangeObjectStorage`, `IDirectDownloadStorage`; đã đăng ký trong `StorageServiceFactory`; `StorageProviderType.S3 = 3` đã có; `AWSSDK.S3 4.0.104.3` đã trong csproj. `ConnectStorageProviderCommand` và `TestStorageProviderConnectionCommand` nhận `type = 3` không cần sửa.

**Chỗ thật sự chặn:** frontend. `ConnectProviderModal.tsx` khai `useState<1 | 2>`, không có form nhập cấu hình S3. SysAdmin không có đường nào thêm provider S3 từ giao diện.

**Chỗ vỡ khi có provider S3:** `MoveItemAsync` và `DeleteFolderAsync` của `S3StorageService` ném `NotSupportedException`. `PhysicalMoveService` nạp mọi hàng `ExternalFolder` của một node và gọi `MoveItemAsync` trên từng provider **trước khi** ghi DB, nên chỉ cần một mảnh từng rơi vào S3 là chức năng **chuyển thư mục chết hoàn toàn**, kể cả với thư mục chỉ chứa file Google Drive.

## 2. Mục tiêu, không làm, điều không được xảy ra

### 2.1 Mục tiêu

- SystemAdmin thêm được kho Amazon S3 (hoặc MinIO) từ giao diện, kiểm tra kết nối trước khi lưu.
- Provider S3 hoạt động ngang hàng với Google Drive và OneDrive: cấp quota được, nhận mảnh được, đọc ghép mảnh được.
- Thêm provider S3 **không làm hỏng** chức năng nào đang chạy.
- Một cấu hình dùng được cho cả AWS S3 thật lẫn MinIO, không cần hai đường code.

### 2.2 Không làm

- Chuyển kho (storage migration) sang hoặc từ S3. `StorageMigrationService` sẽ trả `UNSUPPORTED_MIGRATION_PAIR`, chặn sạch, không hỏng dữ liệu.
- `ProviderLimitDetector` nhận biết `AmazonS3Exception` (throttle/SlowDown của AWS). Để đợt sau.
- Tách `CapacityBytes` thành cột riêng của `StorageProvider`.
- Sửa `HandoverPhysicalRelocator` đếm `failed` sai với file S3.
- Bỏ `StorageProviderType.Local`. Đã thống nhất làm ở đợt riêng, sau khi S3 chạy thật.
- Tự động đo dung lượng thật trên AWS. S3 không có hạn mức; trần là chính sách do người vận hành khai.
- Cây thư mục vật lý trên S3.

### 2.3 Điều không được xảy ra

- Chuyển thư mục hỏng, hoặc bất kỳ chức năng nào đang chạy hỏng, sau khi thêm provider S3.
- Secret key lộ ra trong log, response API, hoặc lưu không mã hoá. Cấu hình provider đi qua `IAesEncryptionService` như Google/OneDrive.
- Người dùng upload được quá quota của mình do trần dung lượng S3 bị bỏ qua.
- Xoá hẳn file mà còn sót object trên S3.
- Provider S3 hiển thị sai loại trên giao diện.

## 3. Ràng buộc

- Clean Architecture + CQRS qua MediatR. `LayerDependencyTests` phải xanh.
- Không thêm endpoint mới. Hai endpoint `POST /api/admin/storage-providers` và `POST /api/admin/storage-providers/test` đã nhận `type = 3`.
- Không sửa `ConnectStorageProviderCommand`, `UpdateStorageProviderCommand`, `TestStorageProviderConnectionCommand` — chúng không phân biệt loại provider và đang chạy đúng cho Google/OneDrive.
- Không chạm vào hai nhánh OAuth (Google, OneDrive) trong `ConnectProviderModal.tsx`, gồm hai `useEffect` lắng nghe `postMessage` từ popup.
- Mọi chuỗi hiển thị bằng tiếng Việt.
- `npm.cmd run lint` (`tsc --noEmit`) phải sạch.

## 4. Các hướng đã cân nhắc

### 4.1 Phạm vi

| Hướng | Nội dung | Đánh giá |
|---|---|---|
| **1. Tối thiểu để S3 chạy được** — **đã chọn** | Form S3 + sửa chỗ vỡ chuyển thư mục + `forcePathStyle` cấu hình được | Ranh giới giữa "dùng được thật" và "làm cho đẹp". Không chặn đường lên hướng 2 — mọi việc ở hướng 2 đều cộng thêm, không phải làm lại |
| 2. Đầy đủ theo rà soát | Thêm `ProviderLimitDetector`, tách trần, sửa handover, bỏ Local | Gấp đôi khối lượng. Không việc nào chặn người dùng |
| 3. Chỉ chứng minh qua Postman | Không làm form | SysAdmin vẫn không tự thêm được kho từ giao diện — yếu nhất ở chỗ người dùng nhìn thấy |

### 4.2 Cách xếp code cho form

| Hướng | Nội dung | Đánh giá |
|---|---|---|
| **A. Thêm nhánh thứ ba vào modal hiện có** — **đã chọn** | `providerType: 1 \| 2 \| 3`, thêm một nhánh JSX | Không chạm dòng nào của Google/OneDrive. S3 là provider cuối cùng trong ba loại dự án nhắm tới |
| B. Tách mỗi provider thành một component form | Modal còn khung, ba form riêng | Phải bóc hai nhánh OAuth đang chạy ổn ra ngoài — phần dễ vỡ nhất, không liên quan gì tới S3. Chỉ đáng khi có provider thứ tư |
| C. Backend trả schema, FE sinh form động | Thêm endpoint schema | OAuth không mô tả được bằng danh sách trường nhập, nên cơ chế động chỉ phục vụ đúng S3 và Local |

## 5. Thiết kế

### 5.1 Hợp đồng cấu hình S3

`S3StorageSettings` hiện có sáu trường bắt buộc: `endpoint`, `bucket`, `region`, `accessKey`, `secretKey`, `capacityBytes`.

**Thêm trường thứ bảy: `forcePathStyle` (bool).**

Lý do: `S3StorageService` đang hardcode `ForcePathStyle = true`. Đúng cho MinIO. AWS dùng virtual-hosted-style; path-style chỉ còn được hỗ trợ ở các region ra mắt trước tháng 9/2020. Chưa ai kiểm chứng với AWS thật, nên giá trị này phải cấu hình được.

**Không có giá trị mặc định cố định — suy ra từ endpoint.** Một giá trị mặc định cố định là cách chắc chắn để sinh ra một lỗi không ai lần ra được: người vận hành nhập đúng mọi thứ, hệ thống vẫn báo lỗi, và không có gì trên màn hình gợi ý rằng nguyên nhân nằm ở một cờ họ chưa từng nghe tên.

Quy tắc suy ra, áp dụng ở cả client (khi dựng `configJson`) và server (khi trường vắng mặt, cho cấu hình cũ hoặc lời gọi API trực tiếp):

| Host của endpoint | `forcePathStyle` | Vì sao |
|---|---|---|
| Kết thúc bằng `.amazonaws.com` | `false` | AWS dùng virtual-hosted-style |
| Mọi host khác | `true` | MinIO và các cài đặt tương thích S3 dùng path-style |

Quy tắc này đúng cho cả hai trường hợp dự án thực sự dùng, và người vận hành không phải biết khái niệm path-style tồn tại.

**Khi suy ra sai thì hệ thống tự chỉ ra.** AWS trả `PermanentRedirect` (hoặc thông báo *"must be addressed using the specified endpoint"*) đúng khi kiểu địa chỉ sai. Xử lý ở frontend (5.2): nhận diện thông báo đó, dịch sang tiếng Việt, và **hiện ra một checkbox `forcePathStyle` ngay tại chỗ** để người vận hành lật rồi thử lại. Ô tuỳ chọn chỉ xuất hiện khi nó là câu trả lời, không nằm sẵn trên form như một cái bẫy.

Validation hiện tại trong constructor giữ nguyên: endpoint phải tuyệt đối, scheme `https` (hoặc `http` chỉ khi loopback), không có đường dẫn/query/fragment/userinfo, các trường chuỗi không rỗng, `capacityBytes > 0`.

Thêm một kiểm tra ở client: với virtual-hosted-style, tên bucket phải hợp DNS (chữ thường, không dấu chấm, 3–63 ký tự). Bucket có dấu chấm sẽ hỏng chứng chỉ TLS khi dùng virtual-hosted — chặn sớm ở form rõ ràng hơn là để AWS trả về lỗi TLS khó hiểu.

### 5.2 Form kết nối (FE)

Thêm tab thứ ba vào `ConnectProviderModal.tsx`. Nhánh S3 không có popup OAuth, không `postMessage`, không callback route — nó đơn giản hơn hai nhánh hiện có.

```
┌─ Kết nối kho lưu trữ ───────────────────────────────┐
│  [ Google Drive ]  [ OneDrive ]  [ Amazon S3 ]      │
│                                                     │
│  Tên kho          [ S3 Primary                    ] │
│  Endpoint         [ https://s3.ap-southeast-2.…   ] │
│  Bucket           [ clouddms-prod                 ] │
│  Region           [ ap-southeast-2                ] │
│  Access Key ID    [ AKIA…                         ] │
│  Secret Access Key[ ••••••••••••                  ] │
│  Dung lượng trần  [ 50           ] GB               │
│    ≈ $1.25/tháng tiền lưu trữ nếu dùng hết          │
│    (ước tính theo $0.025/GB/tháng, region Sydney)   │
│                                                     │
│  ⓘ S3 không có hạn mức. Dung lượng trần là con số   │
│    bạn tự đặt; hệ thống không kiểm chứng được với   │
│    AWS. Sửa trần sau này phải nhập lại toàn bộ      │
│    cấu hình, kể cả Secret Access Key.               │
│                                                     │
│  [ Kiểm tra kết nối ]          [ Huỷ ] [ Lưu ]      │
└─────────────────────────────────────────────────────┘
```

Không có ô `forcePathStyle` trên form ở trạng thái bình thường — nó được suy ra từ endpoint (5.1). Chỉ khi Kiểm tra kết nối thất bại vì `PermanentRedirect` thì khối lỗi mới mọc thêm:

```
│  ✖ Bucket này không nhận kiểu địa chỉ đang dùng.    │
│    ☐ Dùng path-style thay vì virtual-hosted         │
│    Bật ô này rồi kiểm tra lại.                      │
```

**Ước tính chi phí dưới ô dung lượng** cập nhật ngay khi gõ: `GB × $0.025`. Một hằng số trong code, kèm chú thích rằng đơn giá thay đổi theo region và theo thời gian, và rằng đây là ước tính cho người vận hành ước lượng, không phải hoá đơn. Không gọi API giá của AWS lúc chạy.

Form gom bảy trường thành `configJson` rồi gọi đúng hai hàm đang dùng: `testStorageProviderConnectionApi({ type: 3, configJson })` và `connectStorageProviderApi({ name, type: 3, configJson })`.

Nhập `GB` ở UI, đổi sang byte khi dựng `configJson` (`GB × 1024³`). Người vận hành không nên phải tự nhân.

Nút Lưu bật khi sáu trường bắt buộc có giá trị. Không ép phải bấm Kiểm tra trước — giống hành vi hiện tại của hai nhánh kia.

Secret Access Key dùng `type="password"`, không log, không đưa vào thông báo lỗi.

### 5.3 Sửa provider S3 đã lưu

**Quyết định: giữ nguyên hành vi hiện tại — nhập lại toàn bộ cấu hình.**

`UpdateStorageProviderCommand.ConfigJson` không nullable và handler luôn dựng adapter mới từ nó. Với Google/OneDrive điều này hợp lý vì người ta sửa provider chính vì token hết hạn. Với S3 thì phiền: đổi trần dung lượng cũng phải nhập lại Secret Access Key, mà AWS chỉ hiện secret một lần.

Chấp nhận ở đợt này vì phương án thay thế — tách `CapacityBytes` thành cột riêng — kéo theo migration, sửa `ConnectStorageProviderCommand`, và một endpoint cập nhật riêng. Không chặn ai. Bù lại bằng dòng cảnh báo trên form (5.2) để người vận hành biết mà lưu secret ở chỗ khác.

`EditProviderModal.tsx` chỉ cần sửa nhãn và placeholder cho đúng khi `getNumericType() === 3`: hiện đang ghi cứng "Chứa Refresh Token hoặc Service Account", "Đang kết nối thử đến Google Drive…", và placeholder là JSON của Google.

### 5.4 S3 không có cây thư mục

`MoveItemAsync` và `DeleteFolderAsync` của `S3StorageService` **trả về thành công rỗng** thay vì ném `NotSupportedException`.

Đây không phải nuốt lỗi. S3 không có thư mục: `CreateFolderAsync` vốn đã trả hằng số `"objects"`, `FindFolderIdByNameAsync` cũng vậy, và `UploadFileAsync` bỏ qua hoàn toàn `parentFolderId` để sinh key phẳng `objects/{guid}`. Cây thư mục người dùng thấy nằm trong MySQL. Không có gì để di chuyển, nên báo lỗi là báo lỗi cho một việc không cần làm.

Một thay đổi này sửa bốn chỗ:

| Chỗ | Trước | Sau |
|---|---|---|
| Chuyển thư mục (`PhysicalMoveService`) | **Chặn cứng toàn bộ thao tác** | Chạy bình thường |
| Khôi phục thư mục từ thùng rác | Log lỗi best-effort | Hết log rác |
| Khôi phục file về gốc Drive | Log lỗi best-effort | Hết log rác |
| Offboard / bàn giao file | Đếm nhầm vào `failed` | Đếm đúng |

`DeleteFolderAsync` no-op an toàn vì đường xoá hẳn file **không** dựa vào xoá thư mục: `DocumentIndexProcessor` (dòng 456-464) duyệt `FileChunks` và gọi `DeleteObjectAsync` theo **từng chunk key**, chỉ dùng `version.ObjectKey` cho file cũ không cắt mảnh. Object trên S3 được xoá theo key, không mồ côi.

Giữ nguyên `UploadPartAsync` ném `PROXY_UPLOAD_NOT_SUPPORTED` — đó là tín hiệu có chủ đích để client quay về dùng presigned URL.

### 5.5 Hiển thị provider S3

- `systemAdminQueries.ts:242`: thêm nhánh `p.type === 3 → 'Amazon S3'`. Hiện `type === 3` rơi vào nhánh mặc định và hiện sai là "Local Storage".
- `systemAdmin.dto.ts:181`: `StorageProviderTypeEnum` từ `0 | 1 | 2` thành `0 | 1 | 2 | 3`.
- `EditProviderModal.tsx:57-63`: `getNumericType()` đã nhận `t.includes('s3')` — chỉ chạy đúng sau khi nhãn ở trên trả về chuỗi có "S3".
- Cột tài khoản sẽ trống với provider S3. `AccountEmail` null là đúng thiết kế (`StorageProvider.cs:29-35`), không phải lỗi. Hiển thị dấu gạch ngang hoặc "—", không hiện chuỗi rỗng.

### 5.6 Chọn trần dung lượng với tài khoản AWS Free Plan $100

Phần này không phải code — nó là thứ người vận hành cần biết để đặt con số ở 5.2 cho đúng, và là lý do form phải hiện ước tính chi phí.

Đơn giá region Sydney (`ap-southeast-2`), theo nguồn thứ ba, chưa đối chiếu trang giá chính thức của AWS:

| Hạng mục | Đơn giá |
|---|---|
| Lưu trữ S3 Standard | $0.025 / GB / tháng |
| Tải ra internet | $0.114 / GB, **miễn phí 100 GB đầu mỗi tháng** |
| Ghi (PUT, part) | $5.50 / triệu request |
| Đọc (GET) | $0.44 / triệu request |

Free Plan kết thúc sau 6 tháng hoặc khi hết credit, nên 6 là số tháng tối đa cần tính.

| Trần cấp | Lưu trữ 6 tháng nếu luôn đầy | Phần của $100 |
|---|---|---|
| **50 GB** | **$7.50** | 7.5% |
| 100 GB | $15.00 | 15% |
| 200 GB | $30.00 | 30% |
| 500 GB | $75.00 | 75% |
| 667 GB | $100.00 | cạn sạch, chưa tính tải xuống |

**Khuyến nghị: trần 50 GB.** Với một đồ án, 50 GB chia cho toàn bộ tài khoản test là thừa, và nó giữ hơn 90% credit làm đệm.

Đệm cho cái gì: **tải xuống, không phải lưu trữ.** Mỗi tháng 100 GB đầu miễn phí, vượt thì $0.114/GB. Tải 1 TB trong một tháng là $105 — hết credit trong một buổi demo. Request thì không đáng kể: 1000 lượt upload file 200 MB (part 8 MiB) chỉ khoảng $0.14.

Lưu ý khi cấp quota: chính sách khoảng chừa của hệ thống là `min(trần × 10%, 20 GB)`. Trần 50 GB thì chừa 5 GB, nên SysAdmin cấp xuống Tenant được tối đa **45 GB**, không phải 50.

## 6. Để lại cho người code

- Cách bố trí JSX của nhánh S3 trong modal, miễn không chạm vào hai nhánh OAuth.
- Thông điệp lỗi cụ thể khi validate từng trường ở client.
- Icon cho tab Amazon S3 (`lucide-react` đã có sẵn trong dự án).
- Có hay không chuẩn hoá endpoint người dùng dán vào (bỏ dấu `/` cuối, thêm `https://` nếu thiếu) trước khi gửi. Nếu làm thì làm ở client, không đổi validation ở server.

## 7. Nghiệm thu

Backend, chạy được ngay:

- `dotnet build dotnet-clean-architecture-cqrs-starter.sln` sạch.
- `dotnet test tests/CloudDms.UnitTests/CloudDms.UnitTests.csproj` xanh, gồm `LayerDependencyTests`.
- Test đơn vị mới:
  - `S3StorageService` dựng được với `forcePathStyle` cả `true` lẫn `false`.
  - Khi trường đó vắng mặt, giá trị được suy ra đúng theo 5.1: endpoint `https://s3.ap-southeast-2.amazonaws.com` → `false`; endpoint `http://localhost:9000` → `true`.
  - `MoveItemAsync` và `DeleteFolderAsync` trả về thành công, không ném.

Frontend:

- `npm.cmd run lint` sạch.
- `npm.cmd test` xanh.
- Test mới: suy ra `forcePathStyle` từ endpoint; đổi GB sang byte đúng (1 GB = 1073741824); ước tính chi phí hiện đúng con số.

Chạy thật — người dùng tự kiểm, theo thứ tự này:

1. Thêm provider S3 từ giao diện SysAdmin, nút Kiểm tra kết nối báo thành công.
2. Provider hiện trên danh sách với nhãn **Amazon S3**.
3. Cấp quota xuống tới một user trên provider S3, user đó upload và tải lại được một file.
4. Cấp cho một user quota nhỏ trên cả S3 lẫn Google Drive, upload file lớn hơn từng phần quota lẻ. Kiểm bảng `FileChunks`: nhiều hàng, `StorageProviderId` khác nhau, tất cả `Status = OnDrive`. Tải file về, hash khớp bản gốc.
5. Kéo một thư mục sang thư mục khác **sau khi** đã có mảnh nằm trên S3 — phải chạy bình thường.

Bước 5 là bước quan trọng nhất: nó kiểm đúng chỗ mà thêm S3 có thể làm hỏng thứ đang chạy.

## 8. Giả định chưa kiểm chứng

Đợt này code trước khi chạy thử với AWS. Đã thống nhất: **chạy thật sau khi code xong**, theo đúng thứ tự ở mục 7. Ba điều sau là giả định cho tới lúc đó, không phải sự thật đã xác minh:

1. **Kiểu địa chỉ bucket với AWS.** Đã xử lý bằng thiết kế: `forcePathStyle` suy ra từ endpoint, và khi suy sai thì AWS trả `PermanentRedirect` và form hiện ngay checkbox để lật (5.1, 5.2). Cả hai khả năng đều dùng được mà không phải sửa code, và người vận hành không phải đoán.
2. **CORS cho presigned PUT.** Bucket phải cấu hình CORS cho phép `PUT` từ `https://localhost:8443` và **expose header `ETag`**. Thiếu `ExposeHeaders: ["ETag"]` thì upload chạy hết các part rồi chết ở bước complete, vì JS đọc được ETag là `null`. Đây là cấu hình phía AWS, không phải code.
3. **`MultipartUploadRecoveryWorker` chưa từng chạy thật.** Nó có một vòng lặp chỉ chạy trên provider loại S3, hiện là code chết vì DB chưa có provider nào loại đó. Thêm S3 là kích hoạt nó lần đầu. Nó có chốt an toàn: `IsManagedMultipartKey` chỉ nhận key đúng dạng `objects/{guid}/{guid}/{version}/{guid}`, nên không abort upload của ứng dụng khác dùng chung bucket.

Hai điều chưa trace hết, cần xem lại nếu gặp lạ khi chạy thật:

- Chỗ **tạo** `FilePreviewArtifact` chọn provider thế nào (mới chỉ tìm thấy chỗ xoá, trong `DocumentIndexProcessor`).
- `DocumentIndexProcessor` đối chiếu `f.StorageProviderId == version.ProviderId` ở năm chỗ; với file cắt mảnh cả hai đều null nên phép so sánh vẫn khớp, nhưng chưa chạy thử để chắc.

## 9. Rủi ro ngoài phạm vi kỹ thuật

Tài khoản AWS dùng để thử là **AWS Free Plan**: kết thúc khi hết credit hoặc sau 6 tháng, cái nào đến trước; nâng lên Paid Plan là một chiều. Nếu ngày bảo vệ đồ án rơi sau mốc đó, provider S3 sẽ chết vào đúng hôm demo.

Giảm rủi ro: **MinIO cũng nói giao thức S3 và dùng chung đúng adapter này, không sửa gì.** Demo chạy trên MinIO, AWS chỉ để chứng minh hệ thống nối được cloud thật. Đây là lợi ích phụ của việc `S3StorageService` không phải adapter riêng cho Amazon — và là một lý do nữa để `forcePathStyle` suy ra từ endpoint thay vì hardcode: cùng một build phục vụ cả hai.

## 10. Nguồn đơn giá

Số liệu ở 5.6 lấy từ các bảng tổng hợp bên thứ ba, **chưa đối chiếu trang giá chính thức của AWS**. Dùng để ước lượng bậc độ lớn, không dùng làm cam kết chi phí:

- <https://costgoat.com/pricing/amazon-s3>
- <https://cloudburn.io/blog/amazon-s3-pricing>
- <https://tools.getfinops.cloud/s3-cost-calculator/>
- <https://www.cloudzero.com/blog/s3-pricing/>

Điều kiện AWS Free Plan (6 tháng, $100 credit, nâng cấp một chiều): <https://docs.aws.amazon.com/accounts/latest/reference/upgrade-account.html>
