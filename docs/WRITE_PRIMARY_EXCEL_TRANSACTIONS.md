# Ghi phiếu Nhập/Xuất vào workbook kho.xlsx chính

`kho.xlsx` là nguồn dữ liệu duy nhất của Kho-VT. Toàn bộ trạng thái HISA được lưu trong sheet ẩn `_HISA_STATE` của cùng workbook; ghi phiếu không tạo JSON hoặc database phụ.

## Quy tắc ghi giao dịch
- Phiếu nhập/xuất đã xác nhận được ghi vào sheet `Nhập Xuất` trong vùng bảng/công thức đã kiểm chứng.
- Cột A/B/C/D/G/K/L được ghi theo schema đã định; các cột công thức E/F/H/I/J được bảo toàn khi có công thức.
- Phiếu chờ chưa làm thay đổi tồn và được lưu trong `_HISA_STATE`; khi xác nhận mới ghi nghiệp vụ nhập/xuất.
- Điều chuyển nội bộ nhiều kho được lưu trong `_HISA_STATE`, không giả lập thành nhập/xuất nếu workbook gốc không có cấu trúc kho tương ứng.
- Phiếu yêu cầu vật tư được ghi vào sheet `Phiếu yêu cầu` và đồng thời lưu trạng thái trong `_HISA_STATE`.

## Điều kiện an toàn
- File chính phải là workbook `.xlsx` được chọn trong ứng dụng.
- Excel đang mở, file khóa `~$`, file read-only hoặc fingerprint đã thay đổi đều khiến thao tác ghi dừng.
- Ghi vào file tạm, xác minh và thay thế nguyên tử; giữ bản sao `.bak` trước ghi.
- Chặn mã vật tư không thuộc Danh mục, token phiếu trùng và ghi đè công thức.
- Không tự dựng lại công thức bị mất; chỉ khôi phục từ backup đã xác minh.

## Sao lưu và phục hồi
Sử dụng workbook `.xlsx` đầy đủ. Không còn xuất/nhập backup JSON. Sau phục hồi, ứng dụng đọc lại `_HISA_STATE` từ workbook mới và xác minh fingerprint trước khi tiếp tục.

## Giới hạn nghiệm thu
Kiểm thử mô phỏng không thay thế kiểm thử trên bản sao `kho.xlsx` thật bằng Microsoft Excel. Chỉ phát hành sau khi xác minh công thức, external links, charts, nhập/xuất, phiếu yêu cầu, backup/restore và chống ghi trùng.