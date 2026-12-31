# 04. Truy vết và khoảng trống

## 1. Truy vết yêu cầu

Tên test đầy đủ nằm trong `backend/tests/PortFlow.Tests` và `frontend/src/features`. "Tích hợp" là gọi HTTP thật trên PostgreSQL thật.

| Yêu cầu | Quy tắc | Kiểm chứng tự động | Loại |
|---|---|---|---|
| US-V01 | VOL-01 | `Overlapping_periods_are_rejected_even_when_created_at_the_same_time` | Tích hợp |
| US-V02 | VOL-05, VOL-11 | `Period_is_locked_only_after_requested_and_actual_quantities_are_reconciled` | Tích hợp |
| US-V03 | VOL-04, VOL-10 | `Import_with_one_wrong_row_writes_nothing`, `Import_is_committed_once_and_the_same_file_is_refused` | Tích hợp |
| US-V04 | VOL-05 | `flags the difference between requested and handled quantity…` | Giao diện |
| US-V05 | VOL-05, VOL-06, VOL-12 | `Locked_period_rejects_edits_from_the_api_and_from_direct_sql`, `Operations_staff_cannot_lock_a_period`, `Only_a_locked_period_can_be_signed` | Tích hợp |
| US-V06 | VOL-08 | `Billing_hold_blocks_reopening…`, `Hold_and_reopen_at_the_same_time_never_both_succeed` | Tích hợp |
| US-V07 | VOL-07, VOL-08 | `Billing_hold_blocks_reopening…`; `explains why a period used by a payment sheet cannot be reopened` | Tích hợp, giao diện |
| US-V08 | VOL-09 | `Billing_hold_blocks_reopening_and_a_reopened_period_needs_a_new_calculation` | Tích hợp |
| US-V09 | – | Chưa có test tự động | – |
| US-V10 | – | Chưa làm (GAP-04) | – |
| US-A01 | AUD-01, AUD-05 | `Rejected_change_leaves_no_entry`, `Event_delivered_twice_is_recorded_once` | Tích hợp |
| US-A02 | AUD-07 | `Search_is_limited_to_what_each_role_may_see` | Tích hợp |
| US-A03 | AUD-02, 03, 04 | `Entries_cannot_be_updated_or_deleted`, `Verification_names_the_entry_that_was_altered`, `Verification_detects_a_deleted_entry`, `Chain_stays_valid_when_many_changes_are_written_at_once`; `VerifyDrawer.test.tsx` | Tích hợp, giao diện |
| US-A04 | AUD-07, AUD-08 | `Export_by_date_hides_what_search_hides` | Tích hợp |
| US-A05 | AUD-09 | Kiểm gián tiếp trong test xuất tệp | Tích hợp |
| US-A06 | AUD-06 | Chưa có test tự động | – |

**Tổng kết:** 13/16 yêu cầu có test tự động, 2 yêu cầu đã làm nhưng chưa có test, 1 yêu cầu chưa làm. Bước OTP được kiểm riêng khi ký kỳ đã khóa (`SigningOtpIT`), chưa kiểm khi khóa kỳ. Chưa có buổi nghiệm thu với người dùng thật.

## 2. Phân tích khoảng trống

So sánh đặc tả với hệ thống đang chạy, ngày 31/12/2026.

### Đã xử lý

| Mã | Phát hiện | Tác động | Cách xử lý |
|---|---|---|---|
| GAP-01 | Xóa bản ghi nhật ký **mới nhất** thì kiểm tra vẫn báo hợp lệ | Người can thiệp xóa được dấu vết cuối cùng | Đối chiếu thêm với `audit_chain_head` |
| GAP-02 | API cho ký kỳ chưa khóa | Chữ ký nằm trên số liệu còn sửa được | Chỉ kỳ đã khóa mới được ký |
| GAP-03 | Xuất nhật ký theo ngày bỏ qua giới hạn loại hồ sơ của trang tìm kiếm | Ban Giám đốc tải được bản ghi dành riêng cho Quản trị | Dùng chung một quy tắc cho cả hai |

### Còn mở

| Mã | Khoảng trống | Tác động | Mức | Đề xuất |
|---|---|---|:-:|---|
| GAP-04 | Khóa và mở lại kỳ chưa gửi thông báo | Kế toán phải tự vào kiểm tra; dễ trễ lập bảng | Cao | Phát sự kiện `VolumePeriodLocked`, `VolumePeriodReopened` cho F09 |
| GAP-05 | Người ghi số liệu cũng xác nhận đối soát được | Bước đối soát không độc lập; còn lại một lớp kiểm soát là Trưởng phòng khóa kỳ | Cao | Tách quyền `Volume.Reconcile`, hoặc chặn tự xác nhận dòng do mình tạo. Cần nhóm Khai thác quyết định |
| GAP-06 | API nhận dòng thực tế độc lập ở trạng thái đã xác nhận | Tích hợp qua API có thể bỏ qua đối soát | Trung bình | Luôn đặt `PENDING_RECONCILE` |
| GAP-07 | API cho khóa kỳ không có dòng thực tế | Có thể có kỳ khóa với sản lượng bằng 0 | Trung bình | Chặn ở máy chủ, hoặc cho phép có xác nhận nếu kỳ thực sự không phát sinh |
| GAP-08 | Mã băm không có khóa bí mật; ứng dụng dùng một tài khoản cơ sở dữ liệu | Quản trị viên cơ sở dữ liệu có thể tính lại toàn bộ chuỗi | Trung bình | Tách tài khoản chỉ được thêm; định kỳ lưu mã băm đầu chuỗi ra nơi khác |
| GAP-09 | Phân vùng nhật ký chỉ có đến 01/2027 | Từ 02/2027 dữ liệu dồn vào phân vùng mặc định, tìm kiếm chậm dần | Trung bình | Tác vụ F11 tạo phân vùng trước hai tháng |
| GAP-10 | `RequireOtp` mặc định tắt | Triển khai thiếu cấu hình thì khóa kỳ không cần OTP | Cao | Mặc định bật; chỉ tắt trong môi trường kiểm thử |
| GAP-11 | Không lưu tệp nhập gốc | Khi tranh chấp chỉ còn mã SHA-256, không xem lại được tệp | Thấp | Lưu vào MinIO, cột `storage_key` đã có sẵn |
| GAP-12 | Chưa đo hiệu năng với 10.000 bản ghi | Chưa biết NFR-B07 có đạt không | Thấp | Viết kịch bản đo với dữ liệu giả |
| GAP-13 | Kế toán có quyền gửi duyệt có thể tự nhả kỳ (nút "Nhả giữ") trong khi bảng thanh toán vẫn đang chờ duyệt hoặc đã duyệt | Kỳ mở lại được, trái với mục đích của VOL-08 | Cao | Bỏ thao tác nhả thủ công, chỉ để Billing tự nhả khi bảng bị trả lại; hoặc giới hạn cho Quản trị và bắt buộc lý do |

### Thứ tự đề xuất

1. **GAP-10**, **GAP-13** và **GAP-04**: thay đổi nhỏ, giảm rủi ro ngay.
2. **GAP-05**: cần thống nhất nghiệp vụ trước, vì phòng ít người có thể không tách được hai vai.
3. **GAP-06, GAP-07, GAP-09**: làm cùng một đợt chỉnh API và tác vụ nền.
4. **GAP-08, GAP-11, GAP-12**: khi chuẩn bị vận hành thật.
