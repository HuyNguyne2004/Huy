# SDD Phase 0: Context Discovery — Uploader-Driven File Retention & Expiration Lifecycle (Thời Hạn Lưu Trữ Do Người Tải Lên Quyết Định)

- **Feature Slug:** `file-retention-lifecycle`
- **Module:** `Core Document Management / Storage Subsystem`
- **Version:** `3.0.0`
- **Scope:** Khảo sát bối cảnh, ranh giới và quy trình quản lý thời hạn lưu trữ tệp tin do Người tải lên quyết định (Uploader-Driven File Retention Policy): Ai tải tệp lên người đó tự quyết định số ngày lưu trữ (`RetentionDays`); áp dụng giá trị mặc định cấu hình (`RetentionSettings:DefaultRetentionDays`, mặc định 30 ngày) khi không chọn; chủ sở hữu (và TenantAdmin cùng tổ chức) có quyền gia hạn; quét nền gửi **cảnh báo nhiều mốc (7, 3 và 1 ngày)** cho Chủ sở hữu và digest tổng hợp cho TenantAdmin; khi đến hạn (`ExpiresAt <= UtcNow`), **chuyển tệp vào Thùng rác (Binned) dưới danh nghĩa hệ thống**, sau 30 ngày `TrashPurgeWorker` mới xóa vĩnh viễn và hoàn Quota; người dùng có thể khôi phục tệp từ Thùng rác trước thời điểm đó.
- **Status:** `APPROVED`
- **Spec Depth Baseline:** `DETAILED`
- **Risk Posture:** `HIGH`
- **Review Route:** `Architecture & Security Review Mandatory`
- **Decision Owner:** Tech Lead & Security Lead (@arch-board)

---

## 1. Intent Packet (Mục tiêu Cốt lõi)

### WHAT (Hệ thống cần làm gì ở góc độ người dùng & nghiệp vụ)
1. **Thời hạn lưu trữ do Người tải lên tự quyết định 100% (Uploader-Driven Retention):**
   - Loại bỏ hoàn toàn quyền quyết định thời hạn của Trưởng phòng (`DepartmentAdmin`). Bỏ endpoint `PUT /api/department/retention-policy`.
   - Bất kỳ người dùng nào khi tải tệp tin lên hệ thống (dù là upload file thô hay nộp tài liệu kèm metadata) đều được quyền **chủ động chỉ định số ngày lưu trữ (`RetentionDays >= 1`)** phù hợp với mục đích sử dụng của tệp tin đó.
2. **Giá trị mặc định an toàn khi không chọn (Default Fallback):**
   - Nếu người dùng không nhập hoặc bỏ trống `RetentionDays`, hệ thống tự động gán giá trị mặc định của hệ thống (mặc định 30 ngày đọc từ cấu hình).
   - Đảm bảo 100% tệp tin trên hệ thống đều có mốc hết hạn `ExpiresAt = UtcNow + retentionDays`, không có tệp nào bị bỏ quên gây lãng phí Quota.
3. **Quyền gia hạn thời gian lưu trữ (Retention Extension):**
   - Người tải lên (chủ sở hữu tệp) có quyền gửi yêu cầu gia hạn thêm số ngày lưu trữ bất kỳ lúc nào qua `POST /api/files/{id}/extend-retention`. TenantAdmin cùng tổ chức cũng được gia hạn (ví dụ: cứu tệp của nhân viên đã nghỉ). Lệnh bắt buộc cô lập `TenantId` và chỉ áp dụng với tệp đang `Active` (Anti-BOLA/IDOR).
4. **Cảnh báo nhiều mốc gửi trực tiếp tới Người tải lên:**
   - Tác vụ quét nền rà soát tệp sắp hết hạn và gửi cảnh báo ở các mốc **7, 3 và 1 ngày** (cấu hình `RetentionSettings:ReminderStages`). Mỗi mốc gửi đúng một lần; gia hạn sẽ reset chu kỳ cảnh báo.
   - Gửi thông báo In-App + email **gom nhóm (1 email/người)** cho Uploader/Owner để tải về sao lưu hoặc bấm gia hạn; thời gian hiển thị theo giờ Việt Nam.
   - Gửi thông báo digest tổng hợp cho TenantAdmin (giới hạn tần suất, mặc định 1 lần/ngày).
5. **Tự động Chuyển Vào Thùng Rác Khi Đến Hạn (Bin on Expiry, không xóa cứng ngay):**
   - Khi tệp tin chạm mốc `ExpiresAt <= UtcNow` (và đã được nhắc ít nhất 1 lần), hệ thống chuyển tệp sang `FileLifecycle.Binned` dưới danh nghĩa hệ thống, phát outbox `DocumentBinned` (gỡ khỏi search index, gỡ link chia sẻ). **Không xóa vật lý và không hoàn Quota ngay.** Sau 30 ngày (`DriveDefaults.TrashRetentionDays`), `TrashPurgeWorker` xóa vĩnh viễn và hoàn Quota.
   - Người dùng có thể **khôi phục** tệp từ Thùng rác trước thời điểm xóa; khi khôi phục một tệp đã hết hạn, hệ thống gia hạn tạm `RestoreGraceDays` (7 ngày) để tránh bị đưa lại thùng rác ngay.
6. **Giám sát Quota & Dọn dẹp sớm cho TenantAdmin:**
   - TenantAdmin truy cập trang quản trị danh sách tệp tin sắp/đã hết hạn (`GET /api/files/expiring`) trên toàn tổ chức để theo dõi Quota và chủ động dọn dẹp sớm nếu cần.

### WHY (Tại sao cần tính năng này & giải quyết vấn đề gì)
- **Tôn trọng quyền chủ động của người tạo tài liệu:** Người trực tiếp tạo ra hoặc tải tệp lên là người hiểu rõ nhất tài liệu đó cần lưu trữ trong bao lâu (tệp nháp tạm vài ngày vs tài liệu nghiên cứu nhiều tháng/năm). Việc để Trưởng phòng áp đặt một con số chung cho cả phòng ban là không thực tế và gây phiền toái.
- **Giải phóng Quota có kiểm soát:** Tệp hết hạn vào Thùng rác và được xóa vĩnh viễn sau 30 ngày để hoàn Quota, cân bằng giữa tiết kiệm chi phí đám mây và an toàn dữ liệu (có cửa sổ khôi phục).
- **Tránh mất dữ liệu bất ngờ:** Có cảnh báo ở nhiều mốc (7/3/1 ngày) để người dùng kịp tải về hoặc gia hạn; kể cả khi đã hết hạn vẫn còn 30 ngày trong Thùng rác để khôi phục.

---

## 2. Actors & Roles

| Tác nhân / Vai trò | Trách nhiệm & Quyền hạn đối với Retention |
| :--- | :--- |
| **Uploader / Owner (Người tải lên)** | **Toàn quyền quyết định thời hạn của tệp mình tải lên:** Chọn `RetentionDays` khi upload; nhận thông báo nhắc nhở trước 7 ngày; chủ động tải backup hoặc gia hạn (`extend-retention`). Xem danh sách file sắp hết hạn của mình (`GET /api/files/my-expiring`). |
| **DepartmentAdmin** | Không còn quyền áp đặt thời hạn lưu trữ chung cho phòng ban. Đóng vai trò là Uploader thông thường đối với tệp của mình. |
| **TenantAdmin** | **Giám sát Quota & Dọn dẹp tệp tin hết hạn:** Nhận thông báo Quota tổng hợp; truy cập trang quản lý `GET /api/files/expiring`; thực hiện xóa dọn dẹp sớm các file hết hạn trên toàn Tenant để giải phóng dung lượng. |
| **Background Worker** | Tiến trình quét tự động: rà soát tệp sắp hết hạn để gửi cảnh báo nhiều mốc (7/3/1 ngày); khi tệp chạm mốc hết hạn `ExpiresAt <= UtcNow` thì chuyển vào Thùng rác (Binned). Việc xóa vĩnh viễn + hoàn Quota do `TrashPurgeWorker` thực hiện sau 30 ngày. |

---

## 3. Change Impact Record

```markdown
- Changed intent, requirement, architecture, or task assumption (v3.0.0):
  1. Cảnh báo chuyển từ "1 lần trước 7 ngày" sang "nhiều mốc 7/3/1 ngày" (thêm cột FileEntry.ExpiryReminderStage).
  2. Hành vi khi hết hạn chuyển từ "xóa vĩnh viễn + hoàn Quota ngay" sang "chuyển vào Thùng rác (Binned)"; xóa vĩnh viễn + hoàn Quota do TrashPurgeWorker thực hiện sau 30 ngày.
  3. Bổ sung luồng khôi phục tệp đã hết hạn kèm gia hạn tạm RestoreGraceDays (7 ngày).
  4. Lệnh extend-retention siết Anti-BOLA/IDOR (cô lập TenantId, chỉ tệp Active); TenantAdmin cùng tổ chức được gia hạn.
  5. Email gom nhóm (1 email/người), digest cho TenantAdmin giới hạn tần suất, hiển thị giờ Việt Nam; thêm NotificationType FileExpiring/FileExpiredBinned và Notification.RelatedFileId.
  6. Giá trị mặc định đọc từ cấu hình RetentionSettings:DefaultRetentionDays cho cả UploadFile và Multipart.
- Feature Lock boundary affected: Vẫn trong phạm vi Uploader-Driven Retention; thay đổi hành vi hết hạn (bin thay vì purge) và cơ chế cảnh báo.
- Material state-change classification: Major business rule change (expiry disposition) & schema addition (migration AddRetentionReminderStages).
- Downstream artifacts invalidated: SPEC.md, PLAN.md, TASKS.md (đồng bộ lên v3.0.0).
- Review follow-up: Architecture & Security Review Mandatory.
```

---

## 4. AI Recommendation & Human Final Review

### AI Agent Recommendation
- **Status:** `PENDING HUMAN REVIEW`
- **Assessment:** Ngữ cảnh v3.0.0 cập nhật theo quyết định của Human Project Owner: cảnh báo nhiều mốc 7/3/1 ngày, hết hạn thì vào Thùng rác (giữ cửa sổ khôi phục 30 ngày) thay vì xóa cứng ngay, và siết bảo mật lệnh gia hạn.
- **Next Step:** Human Reviewer phê duyệt `CONTEXT.md` v3.0.0.

### Human Final Review
- **Reviewer:** Human Project Owner (@arch-board)
- **Decision:** APPROVED — Phê duyệt CONTEXT.md v3.0.0 (cảnh báo 7/3/1 ngày, hết hạn vào Thùng rác, khôi phục, siết bảo mật gia hạn).
- **Timestamp:** 2026-11-29
