# Lưu trữ một workbook duy nhất — kho.xlsx

## Mục tiêu

`kho.xlsx` là nguồn dữ liệu nghiệp vụ duy nhất của HISA Kho-VT. Không dùng WebView2 localStorage, tệp JSON runtime, SQLite, database hoặc workbook phụ để lưu trạng thái đang hoạt động.

## Cấu trúc

- Các sheet gốc `Danh mục` và `Nhập Xuất` tiếp tục là sổ tồn và sổ giao dịch Excel.
- HISA tạo sheet `HISA_State` ở chế độ `veryHidden` trong cùng workbook.
- Sheet này chứa trạng thái ứng dụng đã tuần tự hóa, chia thành các đoạn Base64 dưới giới hạn ký tự mỗi ô.
- Trạng thái gồm danh mục mở rộng, phân bổ tồn theo kho con, phiếu chờ, yêu cầu vật tư, cấu hình, mẫu in, lịch sử và dấu vân tay đồng bộ.

## Khởi động và di trú

1. Nếu workbook đã có `HISA_State`, đọc trạng thái từ workbook.
2. Nếu chưa có, nhập một lần từ cache localStorage phiên bản cũ; nếu không có cache thì dùng dữ liệu seed đi kèm để khởi tạo.
3. Khi nhận một workbook khác, đối chiếu và nhập số tồn/sổ giao dịch từ workbook trước khi ghi trạng thái.
4. Chỉ xóa khóa localStorage cũ sau khi ghi workbook thành công.
5. Mọi lần lưu tiếp theo ghi vào workbook chính.

`data/initial_data.json` chỉ còn vai trò dữ liệu seed cho lần khởi tạo mới, không phải nơi lưu dữ liệu hoạt động.

## An toàn ghi

- Không ghi khi Excel đang mở, workbook chỉ đọc hoặc file đang bị khóa.
- Ghi vào file tạm cùng thư mục, so sánh SHA-256 nguồn trước khi commit và thay thế nguyên tử.
- Chỉ sửa metadata workbook/relationships/content-types và sheet do HISA sở hữu; giữ nguyên các package part khác.
- Nếu phát hiện xung đột thay đổi ngoài HISA, dừng ghi và yêu cầu đối chiếu lại.

## Giới hạn nghiệm thu

- Không coi CI build là bằng chứng workbook thật đã được Excel mở và lưu thành công.
- Phải kiểm thử trên bản sao `kho.xlsx` thật: mở/lưu Excel, công thức, biểu đồ, external links, validation và in ấn.
- Phải kiểm tra luồng nhập, xuất, điều chuyển, phiếu chờ, yêu cầu vật tư, backup/restore và khởi động lại ứng dụng.
- Bản đang chạy trên máy ASUS chỉ được thay sau khi xác minh installer, SHA-256 và có bản sao lưu workbook.