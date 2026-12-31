# 02. Yêu cầu

Độ ưu tiên theo MoSCoW. Trạng thái kiểm chứng nằm ở [tài liệu 04](04-truy-vet-va-khoang-trong.md).

## 1. Sản lượng

| Mã | Là… | Tôi muốn… | Để… | Ưu tiên |
|---|---|---|---|:-:|
| US-V01 | Nhân viên Khai thác | tạo kỳ cho một hợp đồng đang hiệu lực | gom sản lượng theo đúng khoảng tính tiền | Must |
| US-V02 | Nhân viên Khai thác | ghi số khách hàng yêu cầu, rồi ghi số thực hiện gắn với yêu cầu đó | so được hai con số | Must |
| US-V03 | Nhân viên Khai thác | nhập nhiều dòng từ CSV hoặc Excel và biết chính xác dòng nào sai | không phải gõ tay | Could |
| US-V04 | Trưởng phòng Khai thác | thấy các cặp bị lệch và lọc riêng chúng | xử lý trước khi chốt | Must |
| US-V05 | Trưởng phòng Khai thác | khóa và ký kỳ bằng mã OTP | chịu trách nhiệm về số liệu và chuyển cho Kế toán | Must |
| US-V06 | Kế toán | kỳ được giữ khi tôi gửi duyệt bảng thanh toán | số liệu không đổi trong lúc duyệt | Must |
| US-V07 | Trưởng phòng Khai thác | mở lại kỳ có nêu lý do khi phát hiện sai | sửa mà vẫn để lại dấu vết | Must |
| US-V08 | Kế toán | được báo khi bảng của tôi tính trên số liệu cũ | không gửi duyệt sai | Must |
| US-V09 | Kế toán | tải biên bản sản lượng có người ký | làm chứng từ đi kèm | Should |
| US-V10 | Kế toán | nhận thông báo khi kỳ được khóa hoặc mở lại | biết lúc nào lập được bảng | Should |

### Tiêu chí nghiệm thu

**US-V01**
- *Khi* hợp đồng đã có kỳ 01/10–31/10 *và* tôi tạo kỳ bắt đầu 31/10, *thì* hệ thống từ chối vì trùng ngày.
- *Khi* nhiều người cùng tạo một kỳ, *thì* chỉ một người thành công.

**US-V02, US-V04**
- *Cho* khách hàng yêu cầu 10 container *và* cảng thực hiện 8, *khi* tôi mở kỳ, *thì* thấy "Lệch -2".
- *Cho* cùng dữ liệu đó, *khi* tính tổng sản lượng, *thì* kết quả là 8, không phải 10 hay 18.

**US-V03**
- *Cho* tệp có một dòng sai đơn vị tính, *khi* tôi tải lên, *thì* thấy lỗi theo dòng và cột, và không dòng nào được ghi.
- *Khi* tôi nhập lại đúng tệp đã ghi, *thì* hệ thống từ chối.

**US-V05**
- *Khi* còn dòng chờ đối soát, *thì* tôi không khóa được kỳ.
- *Khi* kỳ đã khóa, *thì* không ai sửa được bản ghi, kể cả bằng lệnh SQL trực tiếp.
- *Khi* nhân viên Khai thác thử khóa kỳ, *thì* hệ thống từ chối.

**US-V06, US-V07, US-V08**
- *Cho* bảng thanh toán đang chờ duyệt, *khi* Trưởng phòng mở lại kỳ, *thì* hệ thống từ chối và nói kỳ đang được dùng để thanh toán.
- *Khi* lý do mở lại ngắn hơn 10 ký tự, *thì* hệ thống từ chối.
- *Cho* bảng tính ở lần khóa 1 *và* kỳ đã khóa lại lần 2, *khi* Kế toán gửi duyệt, *thì* phải tính lại trước.
- *Khi* Kế toán giữ kỳ đúng lúc Trưởng phòng mở lại, *thì* chỉ một thao tác thành công.

## 2. Nhật ký kiểm toán

| Mã | Là… | Tôi muốn… | Để… | Ưu tiên |
|---|---|---|---|:-:|
| US-A01 | Ban Giám đốc | xem dòng thời gian của một hồ sơ: ai, lúc nào, trước và sau | hiểu vì sao số liệu thay đổi | Must |
| US-A02 | Trưởng phòng | tìm trong nhật ký thuộc phạm vi phòng mình | không phải nhờ phòng khác | Must |
| US-A03 | Quản trị | kiểm tra nhật ký còn nguyên vẹn và biết bản ghi nào bị can thiệp | chứng minh lịch sử đáng tin | Must |
| US-A04 | Kế toán trưởng | xuất nhật ký ra CSV mở được bằng Excel | nộp cho kiểm toán | Should |
| US-A05 | Quản trị | thấy các lần truy cập bị từ chối | phát hiện hành vi bất thường | Should |
| US-A06 | Ban Giám đốc | tên người thao tác giữ nguyên như lúc họ làm | lịch sử không đổi khi nhân sự đổi tên | Must |

### Tiêu chí nghiệm thu

**US-A01**
- *Khi* một thao tác thành công, *thì* có đúng một bản ghi nghiệp vụ tương ứng. *Khi* thao tác bị từ chối, *thì* không có bản ghi thành công nào.
- *Khi* cùng một sự kiện được gửi lại, *thì* vẫn chỉ có một bản ghi.

**US-A02**
- *Khi* nhân viên Khai thác mở trang tìm kiếm, *thì* bị từ chối.
- *Khi* Trưởng phòng Khai thác tìm kiếm, *thì* chỉ thấy hồ sơ sản lượng và hợp đồng.
- *Khi* Ban Giám đốc xuất theo khoảng ngày, *thì* tệp không có bản ghi dành riêng cho Quản trị.

**US-A03**
- *Cho* một bản ghi bị sửa thẳng trong cơ sở dữ liệu, *khi* kiểm tra, *thì* kết quả nêu đúng bản ghi đó.
- *Cho* một bản ghi bị xóa, ở giữa hoặc ở cuối, *khi* kiểm tra, *thì* kết quả báo không hợp lệ.
- *Khi* nhiều người thao tác cùng lúc, *thì* chuỗi vẫn hợp lệ.

## 3. Yêu cầu phi chức năng

| Mã | Yêu cầu | Cách đo | Tình trạng |
|---|---|---|---|
| NFR-B01 | Số liệu đã khóa không sửa được qua bất kỳ đường nào của ứng dụng hoặc SQL thường | Test chạy SQL trực tiếp | Đạt |
| NFR-B02 | Thao tác đồng thời không tạo ra trạng thái mâu thuẫn | Test gửi yêu cầu cùng lúc | Đạt |
| NFR-B03 | Bấm hai lần không tạo dữ liệu trùng | `Idempotency-Key` trên các thao tác ghi, trừ xóa kỳ trống | Đạt |
| NFR-B04 | Nhật ký và nghiệp vụ cùng thành công hoặc cùng hủy | Test thao tác bị từ chối | Đạt |
| NFR-B05 | Mỗi vai trò chỉ thấy nhật ký trong phạm vi | Test theo vai trò | Đạt |
| NFR-B06 | Thông báo lỗi bằng tiếng Việt, nói được việc cần làm | Bảng ánh xạ mã lỗi ở giao diện | Đạt |
| NFR-B07 | Ghi 10.000 bản ghi một kỳ dưới 5 giây | Đo hiệu năng | **Chưa đo** |
| NFR-B08 | Nhật ký chống được cả người quản trị cơ sở dữ liệu | Tách tài khoản, neo mã băm ra ngoài | **Chưa đạt** (GAP-08) |

Quy tắc nghiệp vụ chi tiết: VOL-01 đến VOL-12 trong [F06](../specs/F06-volume.md#6-quy-tắc-nghiệp-vụ), AUD-01 đến AUD-09 trong [F10](../specs/F10-audit.md#4-quy-tắc).
