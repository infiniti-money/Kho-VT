# Kho-VT — một workbook kho.xlsx duy nhất

## Quyết định kiến trúc

`kho.xlsx` là nguồn dữ liệu duy nhất cho toàn bộ nghiệp vụ Kho-VT. Ứng dụng không tạo JSON sidecar, không dùng WebView `localStorage` để lưu trạng thái hoạt động và không duy trì database nghiệp vụ thứ hai.

Toàn bộ trạng thái HISA được ghi vào worksheet `_HISA_STATE` có trạng thái `veryHidden` bên trong chính workbook. Nội dung được chia thành các ô dưới giới hạn ký tự của Excel; mỗi lần đọc/ghi đều kiểm tra dấu nhận diện và xác minh round-trip.

## Dữ liệu được lưu trong workbook

- Danh mục vật tư, mã vạch, nhóm, đơn vị, bộ phận và ảnh vật tư.
- Tồn theo từng kho, mức tồn tối thiểu, kho đang chọn.
- Nhật ký giao dịch nội bộ, thông tin nguồn và dấu vết đồng bộ.
- Phiếu nhập/xuất/điều chuyển chờ xác nhận.
- Phiếu yêu cầu vật tư và trạng thái xử lý.
- Người nhận, danh mục kho, đơn vị, bộ phận.
- Mẫu in và cấu hình in.
- Đường dẫn tham chiếu và metadata đối chiếu.

Các sheet Excel gốc như `Danh mục`, `Nhập Xuất`, báo cáo, tìm kiếm, phiếu in, dashboard, hướng dẫn và các thành phần biểu đồ/liên kết ngoài không bị ghi lại khi chỉ lưu trạng thái HISA.

## Khởi tạo và di chuyển

1. Ứng dụng yêu cầu chọn `kho.xlsx` ở lần chạy đầu. Registry Windows chỉ nhớ đường dẫn tệp, không chứa dữ liệu nghiệp vụ.
2. Nếu workbook đã có `_HISA_STATE`, ứng dụng đọc trực tiếp từ đó.
3. Nếu chưa có, ứng dụng chỉ đọc localStorage cũ đúng một lần để di chuyển; nếu không có dữ liệu cũ, danh mục và tồn được khởi tạo từ sheet `Danh mục` và lịch sử tham chiếu từ `Nhập Xuất`.
4. Sau khi ghi và đọc lại thành công, khóa localStorage cũ được xóa.
5. Không còn seed `data/initial_data.json` trong gói Windows.

## Giao dịch ghi an toàn

- Kiểm tra `.xlsx`, quyền ghi và file khóa Excel `~$kho.xlsx`.
- Mở file với `FileShare.None` trong thời gian tạo snapshot.
- So sánh fingerprint SHA-256 của các thành phần nghiệp vụ. Fingerprint bỏ sheet `_HISA_STATE`, loại quan hệ/override của sheet này và chuẩn hóa metadata tính toán của Excel; các metadata workbook khác, mọi sheet nghiệp vụ và tài nguyên còn lại vẫn được bao phủ.
- Ghi vào file tạm cạnh workbook; xác minh JSON trong sheet ẩn đọc lại đúng.
- Kiểm tra lại hash nguồn rồi thay thế nguyên tử bằng `File.Replace`.
- Giữ tối đa 10 bản sao lưu `.bak` gần nhất. Backup chỉ là điểm phục hồi, không phải nguồn dữ liệu hoạt động.
- Nếu workbook thay đổi ngoài HISA hoặc Excel đang mở, thao tác ghi bị từ chối; phải đồng bộ/đối chiếu trước.

## Luồng nhập/xuất và phiếu yêu cầu

`PrimaryWorkbookTransactionWriter` và `MaterialRequestWorkbookWriter` cùng dùng fingerprint nghiệp vụ thống nhất. Ghi phiếu nhập/xuất vào sheet `Nhập Xuất` và ghi phiếu yêu cầu vào sheet `Phiếu yêu cầu` không làm mất `_HISA_STATE`. Sau khi ghi, fingerprint mới được cập nhật để các lần lưu tiếp theo không tự coi thay đổi do chính HISA là xung đột ngoài.

## Cấu hình nhạy cảm

Khóa Gemini được mã hóa bằng DPAPI theo tài khoản Windows và quyền/thiết bị micro vẫn thuộc hồ sơ thiết bị. Không đưa API key hoặc quyền truy cập thiết bị vào workbook để tránh làm lộ bí mật khi chia sẻ/sao lưu `kho.xlsx`. Đây không phải dữ liệu nghiệp vụ kho.

## Sao lưu và phục hồi

Sao lưu/nhập bản sao lưu dùng workbook `.xlsx` đầy đủ. Không còn xuất hoặc nhập JSON. Mỗi workbook backup mang theo cả dữ liệu gốc lẫn sheet HISA.

## Nghiệm thu bắt buộc

- CI Windows build và `WorkbookStateStore.SmokeTests`: round-trip, giữ nguyên sheet gốc, sheet HISA `veryHidden`, ghi lặp lại và từ chối fingerprint cũ.
- Kiểm thử trên bản sao `kho.xlsx` thật: Excel đang mở, file read-only, workbook external links/charts, đồng bộ từ Excel, nhập/xuất, phiếu chờ, yêu cầu vật tư, backup/restore.
- Chỉ phát hành sau khi CI và kiểm thử workbook thật đều đạt. Không dùng file dữ liệu kinh doanh thật làm artifact công khai.


## Đối chiếu Phiếu yêu cầu theo cột workbook
- Sheet `Phiếu yêu cầu` dùng đúng 15 cột theo thứ tự: ID phiếu, Số phiếu, Ngày, Loại yêu cầu, Cần trước, Bộ phận, Kho, Người yêu cầu, Người nhận / nguồn, Trạng thái, Mã hàng, Tên vật tư, ĐVT, Số lượng yêu cầu, Ghi chú.
- Đối chiếu theo ID phiếu: dữ liệu Excel cập nhật phiếu cùng ID; phiếu chỉ tồn tại trong HISA được giữ lại, không xóa lịch sử. Phiếu chỉ có trong Excel được nhập vào HISA.
- Mỗi vật tư là một dòng, các dòng cùng phiếu dùng chung ID và số phiếu. Ghi số lượng vào cột N; không ghi vào sheet Nhập Xuất và không thay đổi tồn kho.
- Writer chỉ thay thế các dòng thuộc những ID đang đồng bộ; giữ các ID khác và mọi sheet/công thức/tài nguyên ngoài sheet Phiếu yêu cầu.
- Nếu sheet thiếu/sai tiêu đề, có công thức không được hỗ trợ, workbook thay đổi fingerprint hoặc đang bị khóa, thao tác dừng an toàn và yêu cầu đối chiếu lại.
