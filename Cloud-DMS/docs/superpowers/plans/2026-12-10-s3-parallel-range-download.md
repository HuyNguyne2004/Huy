# Tải S3 song song bằng presigned Range — Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Tải ZIP thư mục/batch trên S3 bằng 3 Range song song thẳng từ S3 qua URL ký sẵn, fallback về đường ticket hiện tại khi không áp dụng được.

**Architecture:** Lõi thuần `downloadRangesParallel` (fetch Range + retry + refresh URL) tách khỏi lớp `tryParallelS3Download` (gọi `read-access`, mở File System Access picker, quyết định fallback). `driveApi.downloadFile` gọi lớp thứ hai trước `downloadViaLink`. Backend không đổi code, chỉ thêm hướng dẫn CORS.

**Tech Stack:** TypeScript, Vitest, File System Access API (`showSaveFilePicker`), Fetch Range.

**Spec:** `Cloud-DMS/docs/superpowers/specs/2026-12-10-s3-parallel-range-download-design.md`

## Global Constraints

- Song song **3** luồng (`PARALLEL_DOWNLOAD_CONCURRENCY = 3`), part **8 MiB** (`PARALLEL_DOWNLOAD_PART_BYTES = 8 * 1024 * 1024`).
- Chỉ áp dụng khi `archiveKind` là `'folder'` hoặc `'batch'`. File đơn, Google Drive, OneDrive, Local giữ nguyên đường `downloadViaLink`.
- Frontend: `npm.cmd run lint` (= `tsc --noEmit`) và `npx vitest run <file>` phải sạch. Không sửa `Cloud-DMS-FE/dist/`, `src_legacy_backup/`.
- Commit message tiếng Việt không dấu, giải thích vì sao, một commit cho một task. **Không** thêm dòng `Co-Authored-By` (quy ước của người dùng, ghi đè hướng dẫn mặc định).
- Làm trực tiếp trên nhánh hiện tại của từng repo (người dùng đã bỏ yêu cầu worktree). Không commit `Cloud-DMS-FE/dist/`.
- Không đụng 7 file backend đang sửa dở từ lượt tăng concurrency upload (`LargeUpload*`, `MultipartUploadService.cs`, `appsettings.Development.json`, 3 file test); Task 1 chỉ `git add` đúng file của nó.

## Review Focus

- URL ký hết hạn giữa chừng (403 ở part N) → xin URL mới và tiếp tục, không hỏng file.
- S3 bỏ qua `Range` và trả `200` → coi là `unsupported`, không ghi dữ liệu sai vị trí.
- Trình duyệt không có `showSaveFilePicker` → đường ticket cũ, không hộp thoại.
- Người dùng bấm Cancel ở hộp thoại lưu → kết thúc im lặng, không tải, không báo lỗi.
- Một part lỗi mạng sau khi đã ghi dữ liệu → huỷ file dở (`abort`) và ném lỗi, không để file cụt; part trả thiếu byte bị coi là lỗi.

---

### Task 1: Hướng dẫn CORS cho S3/MinIO (backend repo)

**Files:**
- Modify: `Cloud-DMS/deploy/minio/README.md` (thêm mục "CORS cho tải song song")

**Interfaces:**
- Produces: tài liệu vận hành; không có code.

- [ ] **Step 1: Đọc `deploy/minio/README.md`, thêm mục "CORS cho tải song song" bằng tiếng Việt, ngắn.** Nội dung bắt buộc: (a) origin web được phép (`https://localhost:8443` cho dev; domain thật cho production); (b) method `GET`, `HEAD`; (c) request header `Range`; (d) expose header `Content-Range`, `Content-Length`, `ETag`; (e) với MinIO đặt qua biến môi trường `MINIO_API_CORS_ALLOW_ORIGIN`, với AWS S3 đưa ví dụ JSON `CORSConfiguration`; (f) một dòng nói thiếu CORS thì frontend tự fallback về đường ticket.
- [ ] **Step 2: Commit**

```bash
git -C Cloud-DMS add deploy/minio/README.md docs/superpowers/specs/2026-12-10-s3-parallel-range-download-design.md docs/superpowers/plans/2026-12-10-s3-parallel-range-download.md
git -C Cloud-DMS commit -m "docs(download): thiet ke va huong dan CORS cho tai S3 song song"
```

---

### Task 2: Lõi tải Range song song (frontend repo)

**Files:**
- Create: `Cloud-DMS-FE/src/services/download/parallelRangeDownload.ts`
- Test: `Cloud-DMS-FE/src/services/download/parallelRangeDownload.test.ts`

**Interfaces:**
- Produces:
  - `export const PARALLEL_DOWNLOAD_CONCURRENCY = 3; export const PARALLEL_DOWNLOAD_PART_BYTES = 8 * 1024 * 1024;`
  - `export interface RangeSink { write(position: number, data: Uint8Array): Promise<void> }`
  - `export class ParallelDownloadError extends Error { code: 'RANGE_UNSUPPORTED' | 'PART_FAILED' | 'ABORTED' }`
  - `export interface ParallelRangeOptions { sizeBytes: number; partSizeBytes?: number; concurrency?: number; getUrl(forceRefresh: boolean): Promise<string>; sink: RangeSink; fetchFn?: typeof fetch; signal?: AbortSignal; maxRetries?: number; retryDelayMs?: number; onProgress?(doneBytes: number): void }`
  - `export function downloadRangesParallel(opts: ParallelRangeOptions): Promise<void>`

- [ ] **Step 1: Viết test (fake `fetchFn` trả byte theo `Range`, `sink` ghi vào `Uint8Array` có sẵn) với các case:**
  - `ghep dung noi dung khi tai 3 part song song`: size 20 byte, part 8, concurrency 3 → sink chứa đúng 20 byte gốc; đo số fetch đồng thời cực đại bằng 3.
  - `part cuoi ngan hon part size`: size 17, part 8 → request `bytes=16-16`.
  - `403 thi xin URL moi mot lan roi tiep tuc`: lần fetch đầu part 2 trả 403, `getUrl(true)` được gọi đúng 1 lần, kết quả đúng.
  - `server tra 200 thay vi 206 thi nem RANGE_UNSUPPORTED` và sink không nhận byte nào.
  - `part tra thieu byte thi coi la loi PART_FAILED` sau `maxRetries` lần (đặt `retryDelayMs: 0`).
  - `loi mang thoang qua duoc thu lai roi thanh cong`.
  - `abort signal thi nem ABORTED`.
- [ ] **Step 2: Chạy test, phải FAIL (module chưa có):** `npx vitest run src/services/download/parallelRangeDownload.test.ts`
- [ ] **Step 3: Cài `downloadRangesParallel` trong `parallelRangeDownload.ts`.** Worker pool kéo chỉ số part kế tiếp; mỗi part `fetchFn(url, { headers: { Range: 'bytes=a-b' }, signal })`; chấp nhận chỉ `206` có `byteLength` bằng đúng độ dài part, `200` → `RANGE_UNSUPPORTED` ngay (không retry); `403` → `getUrl(true)` dùng chung một promise cho mọi worker (single-flight) rồi thử lại, tính vào `maxRetries` (mặc định 3, `retryDelayMs` mặc định 500 nhân đôi mỗi lần); lỗi đầu tiên huỷ các worker còn lại qua `AbortController` nội bộ và là lỗi được ném ra.
- [ ] **Step 4: Chạy test, phải PASS; chạy `npm.cmd run lint`, phải sạch.**
- [ ] **Step 5: Commit**

```bash
git -C Cloud-DMS-FE add src/services/download/parallelRangeDownload.ts src/services/download/parallelRangeDownload.test.ts
git -C Cloud-DMS-FE commit -m "feat(download): loi tai Range song song 3 luong, tu lam moi URL ky khi het han"
```

---

### Task 3: Lớp tryParallelS3Download và nối vào driveApi (frontend repo)

**Files:**
- Create: `Cloud-DMS-FE/src/services/download/s3ParallelDownload.ts`
- Test: `Cloud-DMS-FE/src/services/download/s3ParallelDownload.test.ts`
- Modify: `Cloud-DMS-FE/src/features/user/api/driveApi.ts` (hàm `downloadFile`, quanh dòng 428-451)

**Interfaces:**
- Consumes (Task 2): `downloadRangesParallel`, `ParallelDownloadError`, `RangeSink`, `PARALLEL_DOWNLOAD_CONCURRENCY`, `PARALLEL_DOWNLOAD_PART_BYTES`.
- Produces:
  - `export interface ReadAccessInfo { url: string; sizeBytes: number; supportsRange: boolean }`
  - `export interface S3ParallelDeps { getReadAccess(fileId: string): Promise<ReadAccessInfo>; showSaveFilePicker?: (opts: { suggestedName: string }) => Promise<FileSystemFileHandleLike>; fetchFn?: typeof fetch }` với `FileSystemFileHandleLike = { createWritable(): Promise<{ write(chunk: { type: 'write'; position: number; data: Uint8Array }): Promise<void>; close(): Promise<void>; abort(): Promise<void> }> }`
  - `export function tryParallelS3Download(fileId: string, saveAsName: string, deps: S3ParallelDeps): Promise<'done' | 'cancelled' | 'unsupported'>`

- [ ] **Step 1: Viết test với deps giả:**
  - `khong co showSaveFilePicker thi unsupported va khong goi getReadAccess`.
  - `getReadAccess nem loi thi unsupported va khong mo picker`.
  - `supportsRange=false thi unsupported va khong mo picker`.
  - `picker nem AbortError thi cancelled va khong fetch`.
  - `thanh cong thi done, writable.close duoc goi, du lieu dung vi tri`.
  - `RANGE_UNSUPPORTED truoc khi ghi byte nao thi abort writable va tra unsupported`.
  - `loi sau khi da ghi byte thi abort writable va nem loi` (không trả `unsupported`).
  - `lam moi URL: getReadAccess duoc goi lai khi part nhan 403` (url mới được dùng).
- [ ] **Step 2: Chạy test, phải FAIL.**
- [ ] **Step 3: Cài `tryParallelS3Download`.** Thứ tự: (1) không có picker → `unsupported`; (2) `getReadAccess` (bắt lỗi → `unsupported`; `supportsRange` false → `unsupported`); (3) gọi picker với `suggestedName: saveAsName` (`AbortError` → `cancelled`, lỗi khác → ném); (4) `createWritable`, bọc sink đếm byte đã ghi; (5) `downloadRangesParallel` với `getUrl` = lần đầu dùng URL đã có, `forceRefresh` thì gọi lại `getReadAccess`; (6) thành công → `close()` → `done`; lỗi `RANGE_UNSUPPORTED` hoặc lỗi bất kỳ khi chưa ghi byte nào → `abort()` → `unsupported`; lỗi sau khi đã ghi byte → `abort()` rồi ném lại.
- [ ] **Step 4: Nối vào `driveApi.downloadFile`.** Thêm hàm `getReadAccess` dùng `apiClient.get('/files/${id}/read-access', { params: { purpose: 'download' } })`, bóc dữ liệu theo cách file này đang làm (`res?.value ?? res?.data ?? res`), lấy `url`, `sizeBytes`, `supportsRange`. Trong `downloadFile`, ngay trước khối `downloadViaLink`: nếu `archiveKind` là `'folder'` hoặc `'batch'` thì gọi `tryParallelS3Download(fileId, fileName + '.zip', {...})` với `showSaveFilePicker` lấy từ `window` nếu có; `'done'`/`'cancelled'` → `return`; `'unsupported'` → đi tiếp đường cũ. Không đổi hành vi với `archiveKind` khác.
- [ ] **Step 5: Chạy `npx vitest run src/services/download` phải PASS, `npm.cmd run lint` phải sạch.**
- [ ] **Step 6: Commit**

```bash
git -C Cloud-DMS-FE add src/services/download/s3ParallelDownload.ts src/services/download/s3ParallelDownload.test.ts src/features/user/api/driveApi.ts
git -C Cloud-DMS-FE commit -m "feat(download): tai ZIP thu muc/batch tren S3 bang presigned Range song song, fallback ve ticket"
```
