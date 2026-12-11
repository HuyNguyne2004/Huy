# MinIO buffer — hướng dẫn deploy

MinIO ở đây là **vùng đệm (staging)** cho upload: file được đưa lên MinIO trước, rồi worker quét virus và chuyển sang storage provider (S3, Google Drive, OneDrive). Nó không phải nơi lưu file lâu dài.

API gọi MinIO qua mạng nội bộ `http://minio:9000`. **Không mở cổng 9000 ra ngoài** và trình duyệt không bao giờ kết nối trực tiếp tới MinIO.

## 1. Điều kiện bắt buộc

| Mục | Yêu cầu |
|---|---|
| Docker + Compose | Docker Engine và plugin `docker compose` |
| CPU | x86-64 hoặc ARM64 (image build cùng kiến trúc với server) |
| RAM | Container giới hạn 1 GB; server cần thêm RAM cho các service khác |
| Đĩa | Còn trống đủ cho dữ liệu đang staging. Đĩa đầy thì MinIO từ chối ghi và upload lỗi |
| Cùng compose | `api` và `minio` phải chung file compose (mạng `backend`) vì API gọi `minio:9000` |

## 2. Biến cần cấp (từ secret store, không commit)

| Biến | Dùng cho |
|---|---|
| `MINIO_ROOT_USER` | Tài khoản MinIO. API tự dùng làm `MinioBuffer__AccessKey` |
| `MINIO_ROOT_PASSWORD` | Mật khẩu MinIO. API tự dùng làm `MinioBuffer__SecretKey` |

- Không dùng `minioadmin`. Mật khẩu nên dài tối thiểu 16 ký tự.
- Thiếu một trong hai biến thì `docker compose` báo lỗi ngay, không chạy sai âm thầm.
- `MinioBuffer__Endpoint` đã được compose đặt sẵn là `http://minio:9000`, không cần tự đặt.
- Tuỳ chọn trong file env của API: `MinioBuffer__Bucket` (mặc định `clouddms-buffer`) và `MinioBuffer__CapacityBytes` (mặc định 100 GiB). Đặt `CapacityBytes` không vượt dung lượng đĩa thật.

## 3. Cấu hình container (đã có trong compose, đừng bỏ)

- Chạy bằng user `65532:65532`. Thư mục `/data` trong image đã đúng quyền này.
- `cap_drop: [ALL]` và `no-new-privileges`.
- Giới hạn `1g` RAM, `1` CPU, `128` tiến trình; `restart: unless-stopped`.
- Dữ liệu nằm trên named volume `objects`.
- **Nếu đổi sang mount thư mục của host** thì phải chạy `chown -R 65532:65532 <thư mục>` trước, nếu không MinIO không ghi được và thoát ngay.

## 4. Build image

`deploy/minio/Dockerfile` biên dịch MinIO từ mã nguồn Go (pin phiên bản `RELEASE.2025-10-15T17-29-55Z`), vì image MinIO trên Docker Hub và quay.io đều cần đăng nhập.

- Lần build đầu **cần internet** (tải Go module), tốn vài phút và nhiều RAM.
- Server bị chặn mạng hoặc ít RAM nên **build ở máy khác**, đẩy image lên registry nội bộ rồi chỉ kéo về. Khi đó đổi `build: ./minio` thành `image: <registry>/cloud-dms-minio:<tag>` trong compose.

## 5. Khởi động và kiểm tra

```bash
docker compose -f deploy/compose.search-read.yml up -d --build minio
docker compose -f deploy/compose.search-read.yml ps minio        # State phải là running
docker compose -f deploy/compose.search-read.yml logs --tail 30 minio
```

Image MinIO không có shell hay curl nên **không có healthcheck** và không dùng `docker exec` được. Kiểm tra sức khoẻ bằng container tạm trong cùng mạng:

```bash
docker run --rm --network <tên-project>_backend curlimages/curl \
  -s -o /dev/null -w "%{http_code}\n" http://minio:9000/minio/health/ready
# kết quả đúng: 200
```

Tên mạng xem bằng `docker network ls | grep backend`.

Sau khi deploy hãy **upload thử một file lớn** từ giao diện, rồi xem `docker compose logs api minio`. Bucket `clouddms-buffer` do API tự tạo ở lần upload đầu, không cần tạo tay.

## 6. Lỗi thường gặp

| Triệu chứng | Nguyên nhân | Cách xử lý |
|---|---|---|
| `required variable MINIO_ROOT_USER is missing` | Chưa cấp biến | Cấp từ secret store rồi chạy lại |
| Container `minio` thoát ngay, log báo permission denied | Thư mục dữ liệu không thuộc uid 65532 | `chown -R 65532:65532` hoặc dùng named volume |
| Build image thất bại / treo | Không có internet hoặc thiếu RAM | Build ở máy khác, dùng registry (mục 4) |
| Upload lỗi `connection refused` / `minio-buffer-not-configured.invalid` | API chưa có `MinioBuffer__Endpoint` (chạy ngoài compose, hoặc ghi đè sai) | Kiểm tra biến môi trường của `api`; chạy qua đúng `compose.search-read.yml` |
| Upload lỗi ngay sau khi vừa khởi động | MinIO chưa sẵn sàng | Chờ vài giây rồi thử lại; API tự thử lại ở lần gọi sau |
| Upload lỗi `403` / `SignatureDoesNotMatch` | Access key của API khác MinIO, hoặc đồng hồ server lệch | Đảm bảo hai biến `MINIO_ROOT_*` dùng chung một giá trị; đồng bộ NTP |
| Upload dừng, MinIO báo hết chỗ | Đĩa đầy | Giải phóng đĩa hoặc mở rộng volume |

## 7. Sao lưu và giới hạn

- Chỉ chạy **một node**, không có replication. Mất volume `objects` là mất các file đang staging, chưa kịp chuyển sang provider.
- Sao lưu volume (khi MinIO đã dừng để dữ liệu nhất quán):

```bash
docker compose -f deploy/compose.search-read.yml stop minio
docker run --rm -v <tên-project>_objects:/data -v "$PWD":/backup alpine \
  tar czf /backup/minio-objects.tgz -C /data .
docker compose -f deploy/compose.search-read.yml start minio
```

- Không đổi `MINIO_ROOT_PASSWORD` của MinIO đang chạy mà không đổi đồng thời bên API; hai giá trị luôn lấy chung một biến nên chỉ cần restart cả `minio` và `api`.
- Cấu hình MinIO trong `deploy/compose.local.yml` là bản dùng cho máy dev (có `minioadmin`, mở cổng 9000), **không dùng cho server**.

## 8. CORS cho tải song song

**Phạm vi:** chỉ áp dụng cho bucket đích của storage provider S3 mà trình duyệt đọc trực tiếp. **Không** áp dụng cho bucket `clouddms-buffer` của MinIO ở các mục trên, vì bucket đó không mở cho trình duyệt.

Frontend tải file ZIP từ bucket S3 bằng nhiều request `Range` song song, gọi trực tiếp từ trình duyệt. Thiếu CORS header đúng thì trình duyệt chặn đọc response.

- **Origin**: `https://localhost:8443` cho dev; domain thật của hệ thống cho production. Không dùng `*`.

Với AWS S3, đặt `CORSConfiguration` trong console hoặc CLI. Cần đủ bốn nhóm: origin, method `GET`/`HEAD`, request header `Range`, expose header `Content-Range`/`Content-Length`/`ETag`.

```json
[
  {
    "AllowedOrigins": ["https://localhost:8443"],
    "AllowedMethods": ["GET", "HEAD"],
    "AllowedHeaders": ["Range"],
    "ExposeHeaders": ["Content-Range", "Content-Length", "ETag"]
  }
]
```

Với MinIO (chỉ khi MinIO là bucket S3-compatible của provider), biến `MINIO_API_CORS_ALLOW_ORIGIN=https://localhost:8443` chỉ đặt origin. Method, request header và expose header do MinIO tự xử lý; chưa kiểm chứng mặc định của MinIO, nên cần kiểm tra bằng presigned URL thật:

```bash
curl -s -o /dev/null -D - -H 'Origin: https://localhost:8443' -H 'Range: bytes=0-0' '<presigned-url>'
```

Dùng GET (không dùng `curl -I`/HEAD) vì presigned URL được ký cho GET, HEAD sẽ trả 403 SignatureDoesNotMatch. Response phải có `Access-Control-Expose-Headers` chứa `Content-Range`.

Thiếu CORS thì frontend chỉ fallback về đường ticket sau khi các lần thử thất bại (mất vài giây); lúc đó có thể đã để lại một file rỗng tại vị trí người dùng vừa chọn, rồi hiện luồng lưu thứ hai.
