# An toàn truy cập workbook kho.xlsx

`kho.xlsx` là nguồn dữ liệu duy nhất. Trạng thái ứng dụng HISA nằm trong sheet `veryHidden` `_HISA_STATE` bên trong workbook; không dùng JSON sidecar hoặc localStorage làm nơi lưu nghiệp vụ.

## Quy tắc ghi
- Khi Microsoft Excel đang mở hoặc có file khóa `~$kho.xlsx`, HISA không ghi.
- Mỗi giao dịch lấy khóa độc quyền, kiểm tra fingerprint SHA-256 của các thành phần nghiệp vụ, ghi bản tạm và xác minh đọc lại.
- Chỉ sau khi xác minh mới thay thế nguyên tử bằng `File.Replace`; giữ tối đa 10 bản `.bak` gần nhất.
- Fingerprint loại trừ sheet `_HISA_STATE` và metadata OOXML bắt buộc thay đổi để cập nhật sheet ẩn; mọi sheet nghiệp vụ và tài nguyên còn lại được bảo vệ.
- Nếu workbook thay đổi ngoài HISA kể từ lần đọc gần nhất, ghi bị từ chối. Người dùng phải đồng bộ/đối chiếu lại.

## Phạm vi bảo toàn
- Sheet `Danh mục` và `Nhập Xuất` chỉ được sửa ở các ô nghiệp vụ đã được kiểm chứng bởi writer chuyên dụng.
- Công thức, charts, drawings, external links, print layout, validations và các sheet khác không thuộc phạm vi sửa đổi khi lưu trạng thái HISA.
- Sao lưu và phục hồi dùng workbook `.xlsx` đầy đủ, mang theo cả sheet `_HISA_STATE`.

## Nghiệm thu
CI không thay thế kiểm thử workbook thật. Trước phát hành phải kiểm tra trên bản sao: Excel đang mở, read-only, OneDrive/SMB, workbook có charts/external links, công thức, nhập/xuất, phiếu yêu cầu, điều chuyển nội bộ, backup và restore.