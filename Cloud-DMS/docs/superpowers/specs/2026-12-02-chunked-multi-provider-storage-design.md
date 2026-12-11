# Lưu trữ cắt mảnh nhiều provider, MinIO làm tầng đệm, provider dự phòng và thu hồi quota

- **Ngày:** 2026-12-02
- **Phạm vi:** Backend `Cloud-DMS` và Frontend `Cloud-DMS-FE`
- **Liên quan:**
  - `2026-10-31-quota-reduce-below-usage-design.md` (gọi tắt **spec 10-31**). Tài liệu này **thay thế** một số mục của spec 10-31, liệt kê đầy đủ ở mục 9.
  - `docs/archive-transfers.md`, `.sdd/features/files/archive-transfers/SPEC.md`, `.sdd/features/files/storage-policy/SPEC.md`.

## 1. Mục đích

**Lỗi đang gặp:** user được cấp 1GB trên Drive 1 và 1GB trên Drive 2. Màn hình báo còn 2GB, nhưng upload file 1.3GB thất bại.

**Nguyên nhân** (kiểm chứng bằng đọc code ngày 2026-12-02):
- Một file luôn phải nằm trọn trên một Drive. `QuotaAllocationPlanner.PickForUpload` chỉ chọn một phần quota còn trống ≥ kích thước file.
- Bước dự phòng `QuotaRehomeService` (dời quota của user sang Drive khác) có hai lỗi:
  - nó bỏ qua phần user đã có sẵn trên Drive đích;
  - nó yêu cầu phòng ban còn chỗ chưa chia ≥ toàn bộ kích thước file.

**Hướng giải quyết của dự án:**
1. File ZIP được **cắt thành nhiều mảnh** và đặt trên nhiều Drive, theo đúng quota user đã được cấp trên từng Drive.
2. File đi vào **MinIO/S3 trước**, làm tầng đệm. Một worker đẩy các mảnh lên Drive sau.
3. Một **provider dự phòng** riêng giữ bản đầy đủ của file, để vẫn đọc được khi một Drive chết.
4. **Thu hồi quota** không bao giờ đẩy ai xuống dưới mức đang dùng. Khi giảm, hệ thống chỉ cắt phần còn trống; giảm sâu hơn mức đó thì bị chặn.

## 2. Mục tiêu, không làm, điều không được xảy ra

### 2.1 Mục tiêu
- User upload được mọi file có kích thước ≤ tổng quota còn trống **của chính họ** trên các Drive.
- User nhận "thành công" ngay khi file đã vào MinIO, không phải chờ Google.
- Một Drive chết không làm mất file nào đã có bản dự phòng.
- Quota trên giấy luôn ≤ dung lượng thật − khoảng chừa − dùng ngoài hệ thống, tại thời điểm cấp.

### 2.2 Không làm
- Reed-Solomon / erasure coding. Chỉ ghi chỗ cho việc thêm sau (mục 5.3).
- Cache đọc cho file hay được tải. MinIO chỉ giữ file trong lúc chờ đẩy.
- Tự dựng lại mảnh của Drive chết lên các Drive khác còn sống (đã chọn cách thay Drive, mục 5.4).
- Dời mảnh giữa các Drive khi giảm quota.
- Nhập quota theo từng Drive cho phòng ban và user. TenantAdmin và DepartmentAdmin vẫn nhập một con số tổng như hiện tại; chỉ SystemAdmin cấp theo từng provider.
- Mã hoá mảnh.
- Chuyển đổi dữ liệu cũ (DB là dữ liệu test, được reset/seed lại).

### 2.3 Điều không được xảy ra
- User upload được file lớn hơn tổng quota còn trống của chính họ, hoặc lấn sang phần chưa chia của phòng ban.
- Màn hình báo còn upload được X, nhưng upload một file ≤ X bị từ chối vì quota.
- Một lần giảm quota làm tổng quota của bất kỳ chủ quota nào nhỏ hơn tổng đang dùng, hoặc làm `GrantedBytes` của bất kỳ phần nào nhỏ hơn `max(UsedBytes, AllocatedToChildrenBytes)` của phần đó.
- Một file đã báo "đã lưu" mà mất dữ liệu khi một Drive chết, trong khi file đó đang PROTECTED.
- Bản dự phòng bị trừ vào quota của user, phòng ban hay Tenant.
- Tổng quota đã cấp cho Tenant trên một provider vượt quá dung lượng thật − khoảng chừa − dùng ngoài, tại thời điểm cấp.
- Xoá hẳn file mà còn sót mảnh trên Drive, MinIO hoặc provider dự phòng, sau khi worker dọn dẹp đã chạy xong.
- Mảnh bị trả quota hai lần, hoặc không được trả.

## 3. Ràng buộc
- Clean Architecture + CQRS (MediatR). Guardrail `LayerDependencyTests` phải xanh: Application không tham chiếu Infrastructure.
- MySQL là nguồn sự thật cho metadata, quota, danh sách mảnh và trạng thái worker. Provider chỉ giữ byte.
- Test đơn vị dùng EF InMemory. Mọi nhánh `IsRelational()` / `ExecuteUpdate` cần nhánh InMemory tương đương, như code hiện có.
- Mọi việc trừ/trả quota dùng conditional update để đúng khi có thao tác đồng thời.
- Chính sách ZIP-only giữ nguyên: mọi payload mới đều là ZIP, tải từng file trong ZIP bằng đọc theo khoảng byte, không giải nén cả gói trên máy chủ.
- Service `dms` của Kong có `read_timeout` 10 giây. Upload lớn hiện đã đi qua một service Kong riêng có `read_timeout` 120 giây (`Gateway/kong.yml.template`).
- Mọi chuỗi hiển thị cho người dùng bằng tiếng Việt.
- `DbInitializer` phải seed dữ liệu khớp mô hình mới. Migration chỉ đổi schema.

## 4. Các hướng đã cân nhắc

| Hướng | Mô tả | Đánh giá |
|---|---|---|
| **A. Mảnh hiện rõ ở mọi nơi** | Mọi luồng đọc/ghi (tải file, tải từng file trong ZIP, quét virus, xoá hẳn, chuyển Drive) đều duyệt danh sách mảnh. | Dễ hiểu, nhưng phải sửa rất nhiều chỗ, kể cả phần đọc ZIP đang chạy ổn. Rủi ro hồi quy cao. |
| **B. Quyết định ở Application, giấu mảnh khi đọc** — **đã chọn** | Việc chọn Drive và trừ quota cho từng mảnh nằm ở Application, cạnh `QuotaPlacementService` / `UploadQuota`. Việc đọc đi qua một bộ đọc ghép mảnh có cùng giao diện `IRangeObjectStorage`. Code ZIP và download gần như không phải sửa. | Ít phải sửa ở luồng đọc. Cần viết cẩn thận bộ đọc ghép. |
| C. Cắt mảnh hoàn toàn trong tầng lưu trữ | Infrastructure tự quyết mảnh nằm ở đâu. | Bị loại: chọn Drive phụ thuộc quota, mà quota thuộc Application. Cách này vi phạm guardrail tầng. |

Về dự phòng:

| Hướng | Đánh giá |
|---|---|
| MinIO làm luôn bản dự phòng | Bị loại: ổ cứng máy chủ hỏng thì mất cả cache lẫn bản dự phòng. |
| **Provider dự phòng riêng giữ bản đầy đủ** — **đã chọn** | Tốn thêm 100% dung lượng, hợp với quota chia theo từng Drive, đơn giản. |
| Reed-Solomon k+m | Bị loại cho đợt này: mỗi file cần k+m Drive mà user phải có quota trên đủ ngần ấy Drive; các mảnh phải bằng nhau, mâu thuẫn với cách đặt mảnh theo quota; còn phải quyết định ai chịu phần parity. |

## 5. Thiết kế nghiệp vụ

### 5.1 Phần A: Quota

#### A.1 Mô hình
Quota vẫn chia theo từng Drive, ba tầng Tenant → phòng ban → user (và Kho chung của phòng). Bảng `QuotaAllocation` và cây phần cha/con giữ nguyên.

#### A.2 Điều kiện upload
Một file được nhận khi thoả cả hai điều kiện:
- **Theo tổng:** ở mọi cấp trên đường từ chủ Drive lên Tenant, đã dùng + kích thước file ≤ quota. Giữ nguyên như hiện tại.
- **Theo phần:** tổng chỗ trống của các phần lá của chủ Drive ≥ kích thước file. Chỗ trống của một phần lá = min(Granted − Used) trên chính phần đó và mọi phần cha của nó.

Phòng ban còn bao nhiêu chỗ chưa chia trên Drive nào cũng **không** làm tăng khả năng upload của user.

Ví dụ: user có 1GB trên Drive 1 và 1GB trên Drive 2; phòng ban còn 10GB chưa chia trên Drive 1.
- File 1.3GB được nhận: 1GB đặt ở Drive 1, 0.3GB đặt ở Drive 2.
- File 2.5GB bị từ chối.

#### A.3 Cách đặt mảnh
- Có phần lá nào đủ chỗ cho cả file thì đặt **trọn trên một Drive**, không cắt. Nếu nhiều phần đủ chỗ, chọn theo thứ tự FIFO hiện có của `PickForUpload`.
- Nếu không có phần nào đủ, cắt file và lấp vào các phần lá theo thứ tự **chỗ trống giảm dần**, cho tới khi hết file.
- Mỗi mảnh trừ quota vào **đúng phần lá** của Drive chứa nó, cùng mọi phần cha và mọi con số tổng (như `ReserveAllocationAsync` đang làm, nhưng tính cho từng mảnh).
- Dung lượng thật của Drive **không** ảnh hưởng tới việc chọn phần. Drive đầy thật hoặc đang DOWN thì mảnh nằm chờ trong MinIO (B.4). Cắt mảnh làm ở đợt 2, cùng MinIO (5.6.3).
- Việc lập kế hoạch mảnh và trừ quota cho mọi mảnh phải nằm trong **một giao dịch**. Hai upload đồng thời tranh cùng chỗ trống thì chỉ một bên thắng.

#### A.4 Bỏ rehome
Bỏ `QuotaRehomeService` cùng mọi chỗ gọi nó (`PickAsync`, `GetUploadableBytesAsync`). Cắt mảnh đã giải quyết bài toán mà rehome định giải.

#### A.5 Dung lượng còn upload được (hiển thị cho user)
Bằng min(chỗ trống theo tổng ở mọi cấp, tổng chỗ trống các phần lá của chủ Drive). Con số này thay cho công thức hiện tại trong `GetUploadableBytesAsync` (đang lấy max của từng phần và cộng thêm khả năng rehome).

#### A.6 Khoảng chừa lại trên provider (Safety Buffer)
- **Khoảng chừa = min(dung lượng thật × R%, trần GB).**
- Mặc định chung cho cả hệ thống: R = 10%, trần = 20GB. SystemAdmin chỉnh riêng được cho từng provider. Provider nào không chỉnh thì dùng mặc định.
- Ví dụ: Drive 15GB chừa 1.5GB, Drive 100GB chừa 10GB, Drive 2TB chừa 20GB.
- **Còn cấp được cho Tenant** = dung lượng thật − khoảng chừa − dùng ngoài hệ thống − tổng đã cấp cho Tenant, không âm. Công thức này thay cho D.1 của spec 10-31.
- Khoảng chừa **chỉ chặn ở bước cấp quota**, không chặn lúc upload. Tenant, phòng ban và user được dùng 100% quota của mình.
- SystemAdmin hạ chính sách xuống thấp hơn mức đã cấp thì **không thu hồi** quota đã cấp. Hệ thống chỉ chặn cấp thêm và báo cho SystemAdmin.
- Khoảng chừa áp dụng cho mọi provider, kể cả provider dự phòng. MinIO có giới hạn riêng (B.5).

#### A.7 Dùng ngoài hệ thống lấn vào phần đã cấp

| Dùng ngoài | Xử lý |
|---|---|
| Chỉ ăn vào khoảng chừa (dung lượng thật còn trống − phần đã cấp chưa dùng < khoảng chừa, nhưng vẫn ≥ 0) | User không bị ảnh hưởng. SystemAdmin nhận cảnh báo mới **"khoảng chừa bị lấn"** một lần, và thông báo "đã ổn" khi hết. |
| Vượt khoảng chừa (dung lượng thật còn trống < phần đã cấp chưa dùng) | Upload vẫn chạy khi Drive còn chỗ thật. Cấp thêm quota trên Drive đó bị chặn. SystemAdmin nhận cảnh báo **"sắp thiếu"** đang có (`LockNoticeReason.ProviderShort`, D.3 spec 10-31). |
| Drive đầy thật | Mảnh cần đặt vào Drive đó nằm chờ trong MinIO (B.4). |

Phát hiện bằng tác vụ đọc lại dung lượng định kỳ (D.2 spec 10-31). SystemAdmin gỡ tình trạng này bằng các thao tác đã có: giảm quota Tenant, nâng gói, chuyển dữ liệu sang Drive khác, dọn phần dùng ngoài.

**Quy tắc vận hành** (ghi vào tài liệu cho SystemAdmin): tài khoản Drive kết nối vào hệ thống chỉ dành riêng cho hệ thống.

#### A.8 Cách nhập và giảm quota
- Cách nhập giữ nguyên như hiện tại:
  - SystemAdmin **cấp** quota Tenant theo từng provider, và **giảm** theo tổng (`ReduceTenantStorageQuotaCommand`);
  - TenantAdmin (cho phòng ban) và DepartmentAdmin (cho user, Kho chung) nhập **một con số tổng**. `QuotaAllocationService.SetTotalAsync` tự chia vào các Drive theo FIFO khi tăng.
- **Giảm chỉ cắt phần còn trống.** Phần còn trống của một phần quota = `GrantedBytes − max(UsedBytes, AllocatedToChildrenBytes)`, không âm. Dùng `max` vì `UsedBytes` của phần cấp cha đã gồm dung lượng dùng của mọi phần con (`ReserveAllocationAsync` cộng `UsedBytes` cho cả chuỗi), nên nằm trong `AllocatedToChildrenBytes`. Giảm lấy từ phần còn trống của các phần theo thứ tự ngược FIFO (phần cấp sau cùng bị bớt trước), như `ReduceAsync` đang làm. Khác với hiện tại là **không** được bớt vào phần đã dùng hoặc đã chia xuống.
- Vì vậy **không bao giờ phải dời mảnh** khi giảm quota. Mảnh nằm ở đâu thì vẫn nằm ở đó.
- Mảnh đang chờ trong MinIO (B.4) tính là đã dùng trên phần lá của Drive đích, vì quota đã bị trừ.

#### A.9 Mức sàn khi giảm
| Người giảm | Đối tượng | Mức sàn của tổng mới |
|---|---|---|
| SystemAdmin | Tenant | Tổng đã chia xuống phòng ban |
| TenantAdmin | Phòng ban | Tổng đã chia xuống user và Kho chung |
| DepartmentAdmin | User | Tổng user đang dùng |
| DepartmentAdmin | Kho chung | Tổng Kho chung đang dùng |

- Tổng mới thấp hơn mức sàn thì **bị chặn**, kèm thông báo rõ, ví dụ: "Không thể giảm xuống X vì người dùng đang dùng Y. Mức thấp nhất có thể đặt là Y."
- Ở cấp user, thông báo chặn kèm nút **"Yêu cầu giải phóng dung lượng"**. Nút này gửi thông báo cho user, liệt kê các tệp lớn nhất đang chiếm chỗ. Kho chung không có nút này vì người giảm (DepartmentAdmin) cũng chính là người quản lý Kho chung.
- Ở cấp Tenant và phòng ban, muốn giảm sâu hơn thì phải giảm cấp dưới trước. Thông báo chặn nêu cấp dưới nào đang giữ phần đã chia.

#### A.10 Quota tạm thời hết hạn (`QuotaGrantExpiryWorker`)
- `QuotaGrant` gắn với tổng của một chủ quota (`TargetKind`, `TargetEntityId`), không gắn với Drive. Khi hết hạn, worker giảm tổng theo A.8.
- Nếu tổng sau khi trừ cả quota tạm thấp hơn mức sàn (A.9): worker chỉ thu hồi **phần cắt được**, phần còn lại được **gia hạn thêm**, và DepartmentAdmin (hoặc TenantAdmin với phòng ban) nhận thông báo để xử lý.

#### A.11 Ảnh hưởng tới khoá và thông báo của spec 10-31
- User không còn bị đẩy xuống dưới mức đang dùng do bị giảm. Vì vậy "thông báo khoá do bị giảm" và "khoá thực tế" (2.5 spec 10-31) **bỏ**.
- Khoá theo tổng khi user tự upload tới đầy **giữ nguyên**.
- Thông báo trong ứng dụng, API thông báo và ngăn kéo thông báo của spec 10-31 giữ nguyên.

### 5.2 Phần B: Upload qua MinIO

#### B.1 Đường đi của byte
- Trình duyệt **đẩy thẳng vào MinIO** bằng presigned URL, chia thành nhiều phần (multipart). API chỉ cấp link và ghi nhận trạng thái, không chuyển byte.
- MinIO được truy cập qua **một route Kong riêng** có `read_timeout` đủ lớn cho một phần, theo cùng mẫu service riêng 120 giây đang dùng cho upload lớn. Kích thước phần phải nằm trong giới hạn đó.
- Bỏ "Tải lên Cloud (Direct)" (trình duyệt đẩy thẳng lên Google). Upload qua server hiện có cũng ghi vào MinIO. Chỉ còn một đích ghi đầu tiên là MinIO.
- Quota bị trừ ngay khi **bắt đầu** phiên upload, theo kế hoạch mảnh A.3. Hành vi này giữ nguyên như hiện tại.

#### B.2 Hai giai đoạn hoàn tất

| Giai đoạn | Ý nghĩa | User thấy |
|---|---|---|
| **Staging Complete** | File đã nằm trọn trong MinIO, quota đã bị trừ | File xuất hiện với nhãn "đang xử lý". Tải về được sau khi quét virus sạch, đọc từ MinIO |
| **Persisted Complete** | Mọi mảnh đã nằm trên Drive (không còn mảnh nào chờ trong MinIO) | Nhãn "đã lưu" |

Trạng thái dự phòng là một cờ riêng (C.2), không thuộc hai giai đoạn này.

#### B.3 Worker phân phối
1. Sau Staging Complete, file được quét virus **ngay trên MinIO**. Giới hạn 25MiB và trạng thái `TooLargeToScan` giữ nguyên như chính sách hiện tại.
2. Chỉ file `Clean` hoặc `TooLargeToScan` mới được phân phối. File nhiễm virus thì xoá khỏi MinIO, trả quota, xử lý theo luồng quét hiện có.
3. Worker cắt file theo kế hoạch mảnh đã lập lúc bắt đầu, rồi đẩy từng mảnh lên Drive. Folder vật lý còn thiếu thì tạo ngay (`ExternalFolderService`).
4. Worker chép **bản đầy đủ** sang provider dự phòng (C.1), đọc từ MinIO.
5. Mọi mảnh đã lên Drive → **Persisted Complete**.
6. Đẩy thất bại thì thử lại với khoảng chờ tăng dần. Quá số lần thử thì báo SystemAdmin. File vẫn ở "đang xử lý" và vẫn đọc được từ MinIO.

#### B.4 Mảnh chờ khi Drive đầy thật hoặc DOWN
- Mảnh nằm chờ trong MinIO. Upload vẫn thành công đối với user.
- Mảnh chờ **vẫn trừ vào quota** của phần lá trên Drive đích.
- Đọc file: mảnh nào còn trong MinIO thì đọc từ MinIO.
- Worker thử đẩy lại khi Drive có chỗ hoặc hoạt động lại.
- SystemAdmin nhận cảnh báo khi có mảnh chờ quá ngưỡng thời gian (mặc định 24 giờ, cấu hình được).

#### B.5 Dọn MinIO và giới hạn
- Xoá file khỏi MinIO khi đã Persisted Complete **và** việc chép dự phòng đã kết thúc (thành công, hoặc file bị đánh dấu `UNPROTECTED`). Mảnh đang chờ Drive thì giữ lại.
- MinIO có một **giới hạn dung lượng** do SystemAdmin cấu hình. Giới hạn này tính cả file đang chờ phân phối lẫn mảnh chờ Drive. Chạm giới hạn thì **từ chối upload mới**, kèm thông báo "Kho lưu trữ tạm thời hết chỗ, quản trị viên đã được báo", và SystemAdmin được báo.
- MinIO không tính vào quota của ai.

#### B.6 Xoá file chưa Persisted
Huỷ việc đang chờ, xoá file trong MinIO và các mảnh đã lỡ đẩy lên, trả quota như bình thường.

#### B.7 MinIO đệm tách khỏi các provider lưu trữ
- MinIO đệm là **một thành phần hệ thống**, cấu hình bằng `IOptions`/user-secrets. Nó **không phải** một dòng `StorageProvider` và không nằm trong nhóm nhận cấp quota.
- Một bucket đệm dùng chung cho toàn hệ thống. Object key có tiền tố theo Tenant.
- Provider loại S3/MinIO đang có vẫn được cấp quota và vẫn nhận mảnh như mọi Drive khác. MinIO đệm phải là một bucket hoặc một endpoint khác với các provider đó.
- Khoảng chừa (A.6) không áp dụng cho MinIO đệm. MinIO đệm chỉ dùng giới hạn riêng ở B.5.

### 5.3 Phần C: Provider dự phòng

#### C.1 Vai trò
- **Một provider dự phòng duy nhất cho toàn hệ thống** (ví dụ một tài khoản S3 hoặc Google khác), do SystemAdmin chỉ định. Mọi Tenant dùng chung, và Tenant không nhìn thấy hay cấu hình được provider này. Provider này không nhận cấp quota cho Tenant.
- Provider dự phòng giữ **bản đầy đủ** (một object nguyên ZIP) của mỗi phiên bản file, không giữ theo mảnh.
- Bản dự phòng **không trừ vào quota** của user, phòng ban hay Tenant.
- Mỗi phiên bản file có một trường **"cách dự phòng"**, hiện chỉ có giá trị "bản sao đầy đủ", để sau này thêm erasure coding mà không phải đổi cấu trúc dữ liệu.

#### C.2 Chế độ giảm cấp khi provider dự phòng đầy
- Mỗi phiên bản file có cờ `PROTECTED` / `UNPROTECTED`.
- Khi provider dự phòng đầy (tính cả khoảng chừa), upload **vẫn được phép**:
  - hộp thoại upload cảnh báo **trước khi** upload: "Tệp này sẽ chưa được sao lưu dự phòng. Rủi ro mất dữ liệu nếu ổ lưu trữ gốc gặp sự cố.", kèm nút "Vẫn tiếp tục upload";
  - file được đánh dấu `UNPROTECTED`;
  - trong danh sách file, file `UNPROTECTED` có biểu tượng cảnh báo màu vàng.
- SystemAdmin nhận cảnh báo khi provider dự phòng sắp đầy và khi đã đầy.
- **Vá lại:** khi provider dự phòng có chỗ trở lại, worker quét các file `UNPROTECTED`, chép bản đầy đủ lên (đọc từ các mảnh trên Drive), rồi chuyển sang `PROTECTED`. Thứ tự xử lý: file cũ nhất trước.

### 5.4 Phần D: Drive chết

#### D.1 Phát hiện
- Worker kiểm tra sức khoẻ từng Drive định kỳ. Lỗi liên tiếp N lần thì đánh dấu Drive là `DOWN` và báo SystemAdmin.
- Nguyên nhân thường gặp: token bị thu hồi, tài khoản bị khoá, mất quyền.
- Drive trở lại hoạt động (ví dụ SystemAdmin kết nối lại token) thì tự chuyển về `ACTIVE`, không cần khôi phục.

#### D.2 Trong lúc Drive DOWN
- **Đọc:** mảnh trên Drive đó được lấy từ provider dự phòng. Bộ đọc ghép đọc theo khoảng byte trên object đầy đủ ở provider dự phòng.
- **Upload:** mảnh cần đặt vào Drive đó nằm chờ trong MinIO (B.4).
- File `UNPROTECTED` có mảnh trên Drive đó thì **tạm thời không đọc được**. User thấy thông báo rõ lý do.

#### D.3 Khôi phục sang Drive mới
- SystemAdmin kết nối một Drive mới rồi bấm **"Khôi phục sang Drive này"** trên Drive DOWN.
- Drive mới phải có dung lượng thật ≥ tổng quota đã cấp trên Drive chết + khoảng chừa của Drive mới.
- Toàn bộ cây quota (Tenant → phòng ban → user, Kho chung) của Drive chết **chuyển nguyên** sang Drive mới. Không con số quota nào thay đổi.
- Worker chép mọi mảnh của Drive chết từ provider dự phòng sang Drive mới, kiểm tra mã băm, rồi cập nhật danh sách mảnh.
- Trong lúc khôi phục, việc đọc vẫn lấy từ provider dự phòng.
- Cách làm đi theo mẫu của chức năng chuyển dữ liệu giữa các Drive đã có (`StorageMigrationWorker`): có checkpoint, chạy tiếp được sau khi gián đoạn, chặn ghi đúng chỗ.

### 5.5 Phần E: Ảnh hưởng tới chức năng đang có

| Chức năng | Sau thay đổi |
|---|---|
| "Tải lên Cloud (Direct)" lên Google | Bỏ. Thay bằng upload thẳng vào MinIO (B.1). |
| Quét virus ClamAV | Quét trên MinIO trước khi phân phối (B.3). |
| Tải file, tải từng file trong ZIP | Giữ nguyên code đọc ZIP. Đọc qua bộ đọc ghép mảnh có giao diện `IRangeObjectStorage`. Đoạn byte vắt qua hai mảnh thì đọc cả hai. |
| Chuyển dữ liệu giữa các Drive | Giữ nguyên. Phải hiểu được file nhiều mảnh: chỉ chuyển những mảnh nằm trên Drive nguồn. |
| Xoá hẳn | Trả quota ngay như hiện tại, cho từng mảnh vào đúng phần lá của nó. Worker xoá mảnh trên mọi Drive, bản dự phòng và MinIO, thử lại nếu lỗi. |
| Upload phiên bản mới | Theo cùng luồng B, kế thừa phần quota của phiên bản cũ và chỉ tính phần chênh lệch (5.6.1). |
| Bàn giao khi nghỉ việc (`TransferOwnerAsync`) | Giữ nguyên việc chuyển/gộp phần quota sang Kho chung. Khi một phần nguồn được gộp vào phần đích, mọi mảnh đang trỏ vào phần nguồn phải được trỏ sang phần đích trong cùng giao dịch. Mảnh không di chuyển vật lý. |
| File cũ (nằm nguyên trên một Drive) | Coi là file **một mảnh**. Không chép lại. Dữ liệu test được reset nên không cần chuyển đổi. |

### 5.6 Quyết định bổ sung

#### 5.6.1 Phiên bản mới của file
- Danh sách mảnh gắn với **từng phiên bản** (`FileContentVersion`), không gắn với `FileEntry`.
- Giữ bất biến của spec 10-31 mục 3: lượng quota đang tính cho một file luôn bằng lượng sẽ được trả khi xoá hẳn file đó, và **chỉ tính phần chênh lệch**:
  - Phiên bản mới **kế thừa** phần quota theo từng phần lá của phiên bản hiện tại (Drive 1: 1GB, Drive 2: 0.3GB…).
  - Mới **lớn hơn**: phần tăng thêm được đặt theo A.3, vào các phần lá còn trống (đã kế thừa hay chưa đều được).
  - Mới **nhỏ hơn**: phần dư được trả, lấy từ các phần lá theo thứ tự ngược với thứ tự lấp ở A.3.
  - Vị trí vật lý của mảnh phiên bản mới đi theo phần quota đã kế thừa. Bỏ quy tắc "phiên bản mới phải cùng tài khoản với file cũ" của spec 10-31 mục 2.4.
- Phiên bản cũ được giữ lại **không** trừ quota của user. Nó được tính là dung lượng vật lý giữ lại trên từng provider, theo cơ chế `RetainedStagingBytes` đang có, áp cho từng mảnh.
- Xoá hẳn file thì trả quota của phiên bản hiện tại theo từng phần lá, và dọn dung lượng giữ lại của các phiên bản cũ. Sau đó mọi con số quay về như trước lần upload đầu.

#### 5.6.2 Trạng thái provider và việc chọn phần

| Trạng thái provider | Được chọn để đặt mảnh mới | Tính vào con số "còn upload được" (A.5) |
|---|---|---|
| `IsActive` và `ACTIVE` | Có | Có |
| `DOWN` (lỗi kiểm tra sức khoẻ) | Có, mảnh chờ trong MinIO | Có |
| Đầy thật | Có, mảnh chờ trong MinIO | Có |
| `IsActive = false` (SystemAdmin tắt) | Không | Không |
| `MigrationReadOnly` (đang chuyển dữ liệu) | Không | Không |

Bị từ chối vì MinIO đệm đầy là **ngoại lệ duy nhất** của bất biến "màn hình báo còn X mà upload ≤ X bị từ chối", giống ngoại lệ "kho lưu trữ tạm thời hết chỗ" của spec 10-31.

#### 5.6.3 Đợt 1 không đổi luồng upload
Cắt mảnh được làm cùng MinIO ở đợt 2 (mục 7). Vì vậy ở đợt 1, luồng upload, `PickForUpload`, `QuotaRehomeService` và công thức `GetUploadableBytesAsync` **giữ nguyên**. Bỏ rehome (A.4) và đổi công thức còn upload được (A.5) chỉ làm ở đợt 2, cùng lúc với cắt mảnh. Nếu bỏ sớm hơn, con số hiển thị sẽ hứa nhiều hơn khả năng upload thật.

## 6. Kiến trúc đã chọn (hướng B)
- **Application:**
  - lập kế hoạch mảnh và trừ/trả quota theo từng mảnh, đặt cạnh `QuotaPlacementService` và `UploadQuota`;
  - luồng thu hồi A.8–A.10;
  - các hợp đồng (interface) cho bộ đọc ghép, worker phân phối, dự phòng, kiểm tra sức khoẻ và khôi phục.
- **Infrastructure:**
  - bộ đọc ghép mảnh có giao diện `IRangeObjectStorage`, tự chọn nguồn đọc theo thứ tự: Drive (ACTIVE) → MinIO → provider dự phòng;
  - các worker mới theo mẫu worker hiện có (outbox, checkpoint).
- **Domain:**
  - danh sách mảnh của mỗi phiên bản file: thứ tự, offset, kích thước, Drive, phần quota bị trừ, trạng thái (chờ trong MinIO / đã lên Drive), mã băm;
  - trạng thái phiên bản: Staging/Persisted, `PROTECTED`/`UNPROTECTED`, cách dự phòng;
  - trạng thái Drive `ACTIVE`/`DOWN`; chính sách khoảng chừa theo provider.

## 7. Thứ tự triển khai
Mỗi đợt chạy được độc lập và có test riêng.
1. **Quota:** khoảng chừa theo provider (A.6–A.7), giảm chỉ cắt phần còn trống và chặn dưới mức sàn (A.8–A.10), nút "Yêu cầu giải phóng dung lượng". Không đổi luồng upload (5.6.3).
2. **Cắt mảnh + upload qua MinIO:** A.2–A.5, B.1–B.7, 5.6.1–5.6.2, cùng việc bỏ đường upload thẳng lên Google ở frontend. Ví dụ 1.3GB được giải quyết ở đợt này.
3. **Provider dự phòng:** C.1–C.2.
4. **Drive chết:** D.1–D.3.

Cắt mảnh được gộp vào đợt 2 vì làm cắt mảnh trên luồng upload hiện tại (thẳng lên Google) sẽ thành code tạm phải bỏ khi chuyển sang MinIO. Mỗi đợt có một kế hoạch triển khai riêng.

## 8. Để người xây dựng quyết định
- Giới hạn kích thước tối đa của một mảnh (nếu cần, để thử lại theo đơn vị nhỏ).
- Kích thước phần upload lên MinIO và `read_timeout` của route Kong riêng.
- Cấu trúc bảng mảnh, chỉ mục, và cách lưu trạng thái worker.
- Thuật toán mã băm (ví dụ SHA-256) và thời điểm tính.
- N lần lỗi và chu kỳ kiểm tra sức khoẻ Drive; số lần thử lại và khoảng chờ của worker.
- Thời gian gia hạn quota tạm khi không thu hồi được (A.10).
- Giao diện cấu hình chính sách khoảng chừa và giới hạn MinIO cho SystemAdmin.
- Mẫu nội dung thông báo và email.
- Cách bộ đọc ghép giữ kết nối đến nhiều provider và giải phóng tài nguyên khi stream bị huỷ.

## 9. Phần của spec 10-31 bị thay thế
| Mục spec 10-31 | Thay bằng |
|---|---|
| 2.1 Cho giảm dưới mức đã dùng | A.8–A.10: giảm chỉ cắt phần còn trống, chặn dưới mức sàn |
| 2.4 Tự chuyển sang tài khoản khác (rehome) | A.3 cắt mảnh, A.4 bỏ rehome |
| 2.5 Khoá thực tế | Bỏ (A.11) |
| 2.6 Dung lượng còn upload được | A.5 |
| Phần C: thông báo khoá khi bị giảm | Bỏ phần khoá do giảm. Hạ tầng thông báo giữ nguyên |
| D.1 Còn cấp được cho Tenant | A.6 (thêm khoảng chừa) |
| D.3 Cảnh báo "đầy" khi upload | Thay bằng cảnh báo mảnh chờ (B.4) và MinIO đầy (B.5) |

Các phần khác của spec 10-31 (Phần B trả quota khi xoá hẳn, API thông báo, D.2 đọc lại định kỳ, D.4 màn hình SystemAdmin) giữ nguyên.

## 10. Kiểm thử bắt buộc
- **Ví dụ gốc:** user 1GB Drive 1 + 1GB Drive 2, file 1.3GB → thành công, 1GB ở Drive 1 và 0.3GB ở Drive 2, quota mỗi phần trừ đúng.
- **Không lấn phòng ban:** phòng ban còn 10GB chưa chia trên Drive 1, user tổng còn 2GB → file 2.5GB bị từ chối.
- **Đặt trọn khi vừa:** file 0.8GB → một mảnh duy nhất.
- **Con số còn upload được** khớp kết quả upload thật trong mọi tình huống trên.
- **Upload đồng thời** tranh chỗ trống cuối → đúng một bên thành công, không phần nào âm.
- **Khoảng chừa:**
  - Drive 15GB / 100GB / 2TB với mặc định → cấp tối đa 13.5GB / 90GB / 2028GB;
  - chính sách riêng của một provider ghi đè mặc định;
  - hạ chính sách dưới mức đã cấp → không thu hồi, chặn cấp thêm.
- **Giảm quota (A.8–A.9):**
  - user 1GB Drive 1 (dùng 1GB) + 1GB Drive 2 (dùng 0.3GB), giảm tổng từ 2GB xuống 1.3GB → thành công, chỉ phần trống trên Drive 2 bị cắt, không mảnh nào di chuyển, không phần nào có `GrantedBytes < UsedBytes`;
  - cùng user, giảm xuống 1.2GB → bị chặn, thông báo nêu mức thấp nhất 1.3GB, có nút "Yêu cầu giải phóng dung lượng";
  - phòng ban giảm dưới tổng đã chia → bị chặn; Tenant giảm trên một provider dưới phần đã chia → bị chặn;
  - giảm đồng thời với upload tranh cùng phần trống → không phần nào âm, không ai vượt quota.
- **Quota tạm hết hạn (A.10):** cắt được hết → thu hồi; chỉ cắt được một phần → thu hồi phần đó, gia hạn phần còn lại, báo đúng người.
- **Phiên bản mới (5.6.1):** lớn hơn → chỉ trừ thêm phần chênh lệch; nhỏ hơn → trả phần dư; xoá hẳn sau nhiều phiên bản → mọi con số quay về như trước lần upload đầu.
- **Trạng thái provider (5.6.2):** provider `IsActive = false` hoặc `MigrationReadOnly` không nhận mảnh mới và không tính vào con số còn upload được; Drive `DOWN` vẫn nhận (mảnh chờ trong MinIO).
- **Khoảng chừa bị lấn (A.7):** dùng ngoài tăng làm phần trống thật − phần đã cấp chưa dùng < khoảng chừa → SystemAdmin nhận cảnh báo "khoảng chừa bị lấn" đúng một lần; hết tình trạng → nhận "đã ổn".
- **Bàn giao khi nghỉ việc:** sau `TransferOwnerAsync`, mọi mảnh trỏ đúng phần quota của Kho chung; xoá hẳn file đã bàn giao trả quota đúng chỗ.
- **MinIO:**
  - Staging Complete trước, Persisted Complete sau;
  - file chưa quét sạch không tải được và không được phân phối;
  - Drive đầy → mảnh chờ trong MinIO, upload vẫn thành công, đọc được, sau đó tự đẩy khi Drive có chỗ;
  - MinIO chạm giới hạn → từ chối upload mới;
  - xoá file chưa Persisted → không sót gì.
- **Dự phòng:**
  - upload thường → `PROTECTED`;
  - provider dự phòng đầy → cảnh báo trước upload, file `UNPROTECTED`, biểu tượng vàng;
  - mở rộng provider dự phòng → worker vá thành `PROTECTED`;
  - bản dự phòng không làm thay đổi bất kỳ con số quota nào.
- **Drive chết:**
  - Drive DOWN → file `PROTECTED` vẫn đọc được (kể cả tải từng file trong ZIP), file `UNPROTECTED` báo không đọc được;
  - upload khi Drive DOWN → mảnh chờ trong MinIO;
  - khôi phục sang Drive mới → cây quota chuyển nguyên, mọi mảnh có mặt và mã băm khớp;
  - Drive trở lại → ACTIVE, không cần khôi phục.
- **Xoá hẳn** file nhiều mảnh → mọi con số quota quay về như trước khi upload; worker dọn xong không còn object ở Drive, MinIO hay provider dự phòng.
- **Guardrail:** `LayerDependencyTests`, `EndpointAuthorizationCoverageTests` xanh. Endpoint mới (nếu có) không anonymous.
