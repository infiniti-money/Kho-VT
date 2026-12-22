# Tích hợp Zalo Bot — Kho-VT

## Quyết định kiến trúc

- Nền tảng: **Zalo Bot Creator / Zalo Bot API**, không phải Zalo OA OpenAPI.
- Nguồn dữ liệu nghiệp vụ duy nhất: workbook `kho.xlsx` được Kho-VT nạp và ghi qua `WorkbookStateStore`.
- Zalo là giao diện tương tác; không tạo bản sao tồn kho, lịch sử giao dịch, phiếu hoặc danh mục trên cloud.
- Không cho phép chatbot tự duyệt yêu cầu, tự nhập kho hoặc tự xuất kho.
- Quyền được gán riêng theo Zalo user ID; mặc định từ chối (deny by default).

## API đã xác minh

- API root: `https://bot-api.zaloplatforms.com/bot{BOT_TOKEN}/{method}`.
- `getMe`, `getUpdates`, `sendMessage` dùng POST JSON.
- `getUpdates` trả sự kiện trong `result`; tin nhắn văn bản có `message.from.id`, `message.chat.id`, `message.text`, `message.message_id`.
- `sendMessage` yêu cầu `chat_id` và `text`, giới hạn văn bản 1–2000 ký tự.
- Polling và webhook loại trừ nhau. Zalo khuyến nghị webhook cho production; polling phù hợp phát triển/thử nghiệm. Không được chạy đồng thời.

Tài liệu chính thức:
- https://docs.zaloplatforms.com/zalo-bot
- https://docs.zaloplatforms.com/docs/BOT/apis/getUpdates
- https://docs.zaloplatforms.com/docs/BOT/apis/sendMessage
- https://docs.zaloplatforms.com/docs/BOT/create_bot

## Bảo mật

- `ZaloBotSecretStore` mã hóa Bot Token, webhook secret và danh sách cấp quyền bằng Windows DPAPI với `DataProtectionScope.CurrentUser`; file nằm trong LocalAppData/HISA/QuanLyKho/Secure.
- Không lưu token trong Git, workbook, localStorage, file JSON rõ, log hoặc thông báo lỗi.
- Token được đặt trong URL theo giao thức Bot API nên không được ghi lại URL request hoặc bật HTTP request logging.
- Danh sách người dùng theo ID Zalo; không dùng tên hiển thị để cấp quyền.
- Không có grant thì từ chối mọi yêu cầu. Quyền tách riêng: ReadInventory, CreateRequest, ApproveRequest, ReceiveStock, IssueStock, ManageAccess.
- Tin nhắn nhóm không được dùng để phê duyệt hoặc ghi giao dịch; chỉ chấp nhận private chat ở lớp tích hợp khi hoàn thiện.
- Tin nhắn không phải văn bản, người gửi lạ và lệnh không rõ đều bị từ chối an toàn.
- Cần cơ chế chống phát lại theo message_id trước khi bật nhận lệnh production.

## Lệnh dự kiến

| Lệnh | Quyền | Hành vi |
|---|---|---|
| `TON <SKU>` | ReadInventory | Tra tồn theo từng kho và tổng tồn |
| `TIM <tên/SKU>` | ReadInventory | Tìm vật tư |
| `LICHSU <SKU>` | ReadInventory | 10 giao dịch gần nhất đã nạp |
| `YEUCAU` | CreateRequest | Khởi tạo luồng yêu cầu; phải xác nhận và ghi vào workbook qua ứng dụng |
| `DUYET <mã>` | ApproveRequest | Chỉ hiển thị/đề nghị mở phiếu để xác nhận trong ứng dụng |
| `NHAP` | ReceiveStock | Không tự ghi; cần xác nhận trong ứng dụng |
| `XUAT` | IssueStock | Không tự ghi; cần xác nhận trong ứng dụng |

## Trạng thái triển khai

Đã thêm lớp API client, lớp bảo vệ DPAPI, mô hình quyền deny-by-default và router lệnh tra cứu. Đây là nền tảng tích hợp, **chưa phải kết nối đang hoạt động**: chưa có UI quản trị để nhập token/cấp quyền, chưa gắn polling/webhook vào vòng đời MainWindow, chưa có giao dịch xác nhận hai bước hoặc kiểm thử Zalo thật.

Trước khi bật production cần hoàn thiện:
1. UI cấu hình Bot Token (chỉ nhập vào SecureStore), kiểm tra `getMe`, quản lý grant theo Zalo user ID.
2. Webhook HTTPS cho production (hoặc polling chỉ để thử nghiệm); webhook phải kiểm tra `X-Bot-Api-Secret-Token` bằng so sánh constant-time. Không bật webhook và polling cùng lúc.
3. Queue sự kiện bền vững/chống trùng theo message_id, retry có giới hạn và audit log không chứa token/nội dung nhạy cảm.
4. Gắn router vào trạng thái workbook đang mở; mọi ghi phải đi qua luồng UI hiện hữu và `PersistAsync`/writer của workbook.
5. Luồng yêu cầu: tạo bản nháp → xem lại chi tiết → người có quyền xác nhận → ghi đúng sheet/cột có sẵn trong `kho.xlsx`.
6. Luồng duyệt/nhập/xuất: xác thực lại người thực hiện, hiển thị đầy đủ SKU/số lượng/kho/phiếu, xác nhận trong ứng dụng, kiểm tra fingerprint workbook và ghi nguyên tử; tin nhắn Zalo không phải xác nhận cuối cùng.
7. Smoke tests: token sai, ID lạ, quyền chéo, nhóm chat, event trùng, workbook khóa/thay đổi, timeout API, lỗi mạng, retry, restart và rollback.

## Giới hạn hiện tại

Không tự tạo Worker/D1/KV hoặc cơ sở dữ liệu nghiệp vụ trên cloud. Khi cần nhận webhook từ internet, chỉ dùng một endpoint HTTPS làm lớp vận chuyển sự kiện; không lưu trạng thái tồn kho ở đó. Nếu ứng dụng Windows hoặc máy chứa `kho.xlsx` tắt, tích hợp không thể xử lý nghiệp vụ cho đến khi máy chạy lại.
