# 01. Bối cảnh và các bên liên quan

## 1. Vấn đề

Công ty dịch vụ cảng tính tiền khách hàng theo sản lượng thực hiện mỗi kỳ. Bốn rủi ro mà hai phân hệ này phải giải quyết:

| Rủi ro | Hậu quả nếu không xử lý |
|---|---|
| Số khách hàng yêu cầu khác số cảng thực hiện, nhưng không ai phát hiện trước khi tính tiền | Khách hàng khiếu nại, phải sửa chứng từ đã phát hành |
| Sản lượng bị sửa sau khi đã lập bảng thanh toán | Số tiền trên bảng không còn khớp số liệu gốc |
| Hai kỳ của cùng hợp đồng chồng ngày nhau | Một ngày sản lượng bị tính tiền hai lần |
| Không biết ai đã sửa số liệu, hoặc lịch sử bị xóa | Không quy được trách nhiệm khi có tranh chấp |

## 2. Mục tiêu

1. Kế toán chỉ tính tiền trên số liệu đã đối soát và đã khóa.
2. Mọi chênh lệch giữa yêu cầu và thực tế đều hiện ra trước khi khóa.
3. Số liệu đã dùng để gửi duyệt thanh toán không thay đổi được.
4. Mọi thay đổi đều có người chịu trách nhiệm, và việc sửa lịch sử bị phát hiện.

## 3. Các bên liên quan

| Bên | Cần gì | Mối lo chính | Ảnh hưởng | Quan tâm |
|---|---|---|:-:|:-:|
| Nhân viên Khai thác | Ghi nhanh, nhập được tệp lớn, biết dòng nào sai | Phải nhập lại từ đầu khi tệp có lỗi | Thấp | Cao |
| Trưởng phòng Khai thác | Thấy ngay chỗ lệch, chốt số liệu có trách nhiệm | Ký vào số liệu còn sai | Cao | Cao |
| Kế toán, Kế toán trưởng | Số liệu ổn định để lập bảng thanh toán | Số liệu đổi sau khi đã tính | Cao | Cao |
| Ban Giám đốc | Tra được ai làm gì trên hồ sơ | Lịch sử không đáng tin | Cao | Trung bình |
| Phòng Kinh doanh, Pháp chế | Xem lịch sử hồ sơ của mình | Phòng khác thấy hồ sơ không liên quan | Trung bình | Trung bình |
| Quản trị hệ thống | Kiểm tra được nhật ký còn nguyên vẹn | Bị nghi ngờ sửa dữ liệu | Trung bình | Thấp |
| Khách hàng (gián tiếp) | Bị tính đúng số đã sử dụng | Không đối chiếu được khi có chênh lệch | Trung bình | Cao |

## 4. Phân công trách nhiệm (RACI)

R: làm · A: chịu trách nhiệm cuối · C: được hỏi ý kiến · I: được báo

| Hoạt động | NV Khai thác | TP Khai thác | Kế toán | Ban Giám đốc | Quản trị |
|---|:-:|:-:|:-:|:-:|:-:|
| Ghi, nhập sản lượng | R | A | | | |
| Đối soát chênh lệch | R | A | C | | |
| Khóa và ký kỳ | | R, A | I | | |
| Mở lại kỳ | C | R, A | I | | |
| Giữ kỳ khi thanh toán | | I | R, A | | |
| Tra cứu nhật ký | | R | R | R | R |
| Kiểm tra nhật ký nguyên vẹn | | | | I | R, A |

Cột "I" mô tả mong muốn. Hiện hệ thống chưa gửi thông báo khi khóa hoặc mở lại kỳ (khoảng trống GAP-04).

## 5. Phạm vi

**Trong phạm vi:** ghi sản lượng hai bước, nhập tệp, đối soát, khóa, ký, mở lại, giữ kỳ, biên bản PDF, nhật ký, tra cứu, xuất tệp, kiểm tra nguyên vẹn.

**Ngoài phạm vi:** kết nối hệ thống điều hành cảng, khách hàng tự đăng nhập để xác nhận, chữ ký số có giá trị pháp lý, tính tiền.

**Giả định:** kỳ thường theo tháng dương lịch, nhưng hệ thống cho phép khoảng ngày khác. Dữ liệu khách hàng yêu cầu do nhân viên Khai thác nhập thay.
