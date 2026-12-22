# Đề xuất nhập kho theo lịch sử xuất

Màn hình **Đề xuất nhập kho** phân tích lịch sử xuất trong 90 ngày gần nhất của đúng kho đang chọn. Nhu cầu dự báo dùng trung bình xuất/ngày nhân 30 ngày; mục tiêu tồn không thấp hơn mức tồn tối thiểu đã cấu hình.

```
Mức mục tiêu = max(tồn tối thiểu, tổng xuất 90 ngày / 90 × 30)
Số lượng đề xuất = max(0, mức mục tiêu − tồn hiện tại − yêu cầu nhập đang chờ)
```

- Chỉ tính giao dịch loại **Xuất**, có ngày hợp lệ trong 90 ngày, số lượng dương và đúng kho đang chọn.
- Hiển thị tổng lượng xuất 90 ngày và số lần xuất để nhận diện vật tư thường xuyên dùng.
- Chỉ đưa vào danh sách vật tư còn hoạt động, có `MinStockDefined=true` và mức tối thiểu lớn hơn 0.
- Chỉ trừ các **Yêu cầu nhập vật tư** đang ở trạng thái **Chờ xử lý**, **Chờ duyệt** hoặc **Đã duyệt**, có lưu đúng kho. Yêu cầu thủ công thiếu kho cần kiểm tra thủ công, không tự gán.
- Số lượng đề xuất có thể được người dùng chỉnh trước khi lập phiếu.
- Tạo yêu cầu ở trạng thái **Chờ duyệt**; không thay đổi tồn kho và không tự tạo phiếu nhập.
- Mức tồn tối thiểu hiện dùng chung theo mã vật tư, áp dụng cho kho đang chọn; chưa hỗ trợ ngưỡng riêng từng kho.

## Kiểm thử hồi quy cần hoàn thành trên Windows

1. Tồn 2, tồn tối thiểu 10, không có xuất lịch sử và không có yêu cầu chờ: đề xuất 8.
2. Có xuất 90 đơn vị trong 90 ngày, tồn tối thiểu 10: mục tiêu 30 ngày là 30 đơn vị trước khi trừ tồn và yêu cầu chờ.
3. Giao dịch ngoài 90 ngày, tương lai, thiếu ngày, không phải loại Xuất hoặc thuộc kho khác không được tính.
4. Tồn bằng 0 hoặc âm vẫn được đề xuất; mã chưa khai báo tồn tối thiểu bị bỏ qua.
5. Yêu cầu nhập đang chờ của kho khác không làm giảm đề xuất của kho hiện tại.
6. Yêu cầu nhập đang chờ đúng kho được trừ; khi hoàn thành, yêu cầu không còn được trừ.
7. Sửa số lượng về 0, NaN hoặc trống rồi tạo phiếu: bị từ chối.
8. Tạo phiếu, in, thoát ứng dụng rồi mở lại: thông tin kho và số lượng còn nguyên.
9. Đối chiếu các tổng lượng xuất, số lần xuất với sheet Nhập Xuất trên workbook thật trước khi duyệt mua/nhập hàng.
