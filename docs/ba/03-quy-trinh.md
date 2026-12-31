# 03. Quy trình nghiệp vụ

Hai sơ đồ dùng chuẩn BPMN 2.0. Tệp `.bpmn` mở và sửa được bằng [bpmn.io](https://demo.bpmn.io) hoặc Camunda Modeler.

## 1. Chốt sản lượng một kỳ

![Quy trình chốt sản lượng một kỳ](processes/01-chot-san-luong.svg)

[Tệp BPMN](processes/01-chot-san-luong.bpmn)

| Bước | Quy tắc | Khi không đạt |
|---|---|---|
| Tạo kỳ | Không chồng ngày, nằm trong hiệu lực hợp đồng | Chọn lại khoảng ngày |
| Kiểm tra dữ liệu | Đúng ngày, dịch vụ, đơn vị tính | Không ghi dòng nào, trả danh sách lỗi |
| Rà soát chênh lệch | So yêu cầu với thực tế theo từng cặp | Trả về để sửa |
| Khóa | Không còn dòng chờ đối soát | Xác nhận đối soát trước |

**Điểm kiểm soát:** người ghi số liệu không có quyền khóa kỳ. Chênh lệch không chặn việc khóa. Trưởng phòng phải chủ động xác nhận từng đợt và có thể ghi lý do, vì cảng thực hiện ít hơn yêu cầu là tình huống bình thường.

## 2. Giữ kỳ khi thanh toán và mở lại kỳ

![Quy trình giữ kỳ khi thanh toán và mở lại kỳ](processes/02-giu-va-mo-lai-ky.svg)

[Tệp BPMN](processes/02-giu-va-mo-lai-ky.bpmn)

| Tình huống | Hệ thống xử lý |
|---|---|
| Kỳ đã khóa lại sau khi Kế toán tính tiền | Từ chối gửi duyệt, yêu cầu tính lại |
| Mở lại kỳ khi bảng đang chờ duyệt | Từ chối, nêu lý do kỳ đang được dùng |
| Bảng bị trả lại hoặc từ chối | Tự động nhả kỳ, Trưởng phòng mở lại được |
| Phát hiện sai sau khi bảng đã duyệt | Không mở kỳ; lập bảng điều chỉnh (F07) |

## 3. Vì sao chọn cách giữ kỳ

Ba phương án đã được so sánh: Volume hỏi Billing lúc mở lại, Volume nghe sự kiện của Billing, hoặc Volume tự giữ danh sách chứng từ đang dùng kỳ. Nhóm chọn phương án thứ ba, vì hai phương án đầu có thời điểm mà cả "gửi duyệt" và "mở lại" cùng thành công. Bảng so sánh: [F06, mục 4.1](../specs/F06-volume.md#41-chặn-mở-lại-kỳ-khi-billing-đã-gửi-duyệt).
