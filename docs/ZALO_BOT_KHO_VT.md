# Tích hợp Zalo Bot — Kho-VT

## Quyết định kiến trúc — đồng bộ hai chiều

**Kho-VT và Zalo Bot phải sử dụng `kho.xlsx` theo hai chiều, không phải chỉ đọc Excel hoặc chỉ lưu trạng thái nội bộ.**

- Chiều Excel → Kho-VT/Zalo: khi workbook được sửa bằng Excel, ứng dụng đọc lại Danh mục, Nhập Xuất và Phiếu yêu cầu; tạo bản xem trước đối chiếu, phát hiện xung đột và chỉ áp dụng sau khi người dùng chấp nhận.
- Chiều Kho-VT/Zalo → Excel: dữ liệu được tạo trong Kho-VT (bao gồm yêu cầu khởi tạo từ Zalo sau bước xác nhận) phải được ghi vào đúng sheet/cột hiện hữu của `kho.xlsx`, sau đó đọc lại xác minh.
- Zalo không được ghi trực tiếp vào một bản sao workbook trên cloud. Bot chuyển yêu cầu tới ứng dụng Kho-VT đang mở workbook chính; ứng dụng là nơi kiểm tra quyền, xung đột, xác nhận và commit.
- `WorkbookStateStore` giữ trạng thái HISA trong sheet ẩn của chính workbook; `MaterialRequestWorkbookWriter` ghi phiếu vào sheet Phiếu yêu cầu; giao dịch nhập/xuất phải đi qua writer giao dịch hiện hữu và quy trình xác nhận.
- Không đồng bộ kiểu last-write-wins. Dùng fingerprint optimistic concurrency; nếu Excel đổi trong lúc xem trước/ghi thì dừng, yêu cầu đồng bộ lại. Không ghi đè công thức hoặc sheet ngoài phạm vi.
- Một thao tác ghi thành công phải có read-back verification, backup và audit trail. Yêu cầu vật tư không được làm thay đổi tồn kho; chỉ giao dịch nhập/xuất đã được xác nhận mới được tác động tồn.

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
- Không có grant thì từ chối mọi yêu cầu. Quyền tách riêng: ReadInventory, CreateRequest, ApproveRequest, ReceiveStock, IssueStock, ManageAccess, TrainKnowledge, ApproveKnowledge.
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

## Trợ lý AI dạy Zalo Chatbot — chế độ B

### Nguyên tắc đào tạo

- Trợ lý phân tích nguồn được phép, đề xuất câu hỏi/đáp án và tự phát hành kiến thức phổ thông không làm thay đổi dữ liệu hay quyền nghiệp vụ.
- Kiến thức liên quan quy trình, cấu trúc workbook, tồn kho, số lượng, duyệt, nhập/xuất, giá, nhà cung cấp, công nợ hoặc phân quyền được gắn nhãn BusinessCritical và phải có người được cấp quyền ApproveKnowledge duyệt.
- Quyền TrainKnowledge và ApproveKnowledge tách biệt; không suy diễn quyền duyệt từ quyền đọc, vận hành hoặc ManageAccess.
- Mọi kiến thức đã duyệt có dấu vết nguồn, fingerprint bằng chứng, thời điểm và người duyệt. Từ chối/không tìm thấy kiến thức thì bot hỏi lại hoặc trả hướng dẫn, không tự suy đoán.

### Nguồn học

| Nguồn | Cách sử dụng |
|---|---|
| Excel | Học cấu trúc sheet/cột và cách diễn giải ổn định; cần duyệt. Không sao chép tồn, số lượng, giá trị hoặc dòng nghiệp vụ vào bộ nhớ. Dữ liệu phải đọc trực tiếp từ kho.xlsx. |
| Conversation | Rút trích FAQ/ý định sau khi loại email, số điện thoại và bí mật dạng token; không lưu transcript thô. Kiến thức phổ thông được tự phát hành; nội dung nghiệp vụ nhạy cảm chờ duyệt. |
| Procedures | Học quy trình và quy tắc; luôn chờ ApproveKnowledge. |
| Errors | Rút trích cách giải thích/lỗi phổ thông để tự cập nhật; hướng dẫn có tác động nghiệp vụ phải duyệt. |
| Reports | Học cách đọc/giải thích báo cáo ở mức phương pháp; không lưu số liệu, số dư hay kết quả theo ngày. Số liệu truy vấn trực tiếp từ workbook. |

### Lưu trữ và ranh giới dữ liệu

- Bộ nhớ kiến thức không phải kho nghiệp vụ; file kiến thức được mã hóa DPAPI CurrentUser tại LocalAppData/HISA/QuanLyKho/Secure.
- Không lưu bản sao kho.xlsx, số dư, phiếu, lịch sử nhập/xuất hoặc báo cáo số liệu trong kho kiến thức.
- Không gửi workbook/hội thoại thô tới mô hình bên ngoài trong triển khai hiện tại.
- Khi chưa có adapter AI/provider được cấu hình, lõi hiện tại chỉ truy xuất kiến thức đã phát hành theo độ tương đồng từ vựng; chưa phải mô hình sinh ngôn ngữ tự do.
- ZaloBotLearningService.Propose tạo đề xuất từ nội dung đã được ứng dụng/giáo viên chuẩn hóa. Tích hợp thu thập tự động từ luồng Zalo, parser workbook và pipeline phân tích lỗi/báo cáo vẫn cần nối vào vòng đời ứng dụng.

### Kiểm soát an toàn

- General: tự phát hành theo chế độ B.
- BusinessCritical: chỉ đưa vào kho đã phát hành sau khi người duyệt có ApproveKnowledge xác nhận.
- Chatbot chỉ dùng kiến thức đã phát hành; nội dung chờ duyệt không được truy xuất để trả lời người dùng.
- Không có bất kỳ đường đi nào từ quy trình học sang writer nhập/xuất/duyệt phiếu. Mọi giao dịch tiếp tục cần quyền nghiệp vụ và xác nhận trong ứng dụng Kho-VT.

## Trạng thái triển khai

Đã thêm lớp API client, lớp bảo vệ DPAPI, mô hình quyền deny-by-default, router tra cứu và lõi học kiến thức chế độ B (tự phát hành General, chờ duyệt BusinessCritical, lưu DPAPI, cách ly dữ liệu workbook). Smoke tests đã được mở rộng nhưng chưa có kết quả CI xác nhận. Đây vẫn là nền tảng tích hợp, **chưa phải kết nối đang hoạt động**: chưa có UI quản trị để nhập token/cấp quyền, chưa gắn polling/webhook vào vòng đời MainWindow, chưa có hàng đợi lệnh hai chiều, chưa có giao dịch xác nhận hai bước hoặc kiểm thử Zalo thật.

Trước khi bật production cần hoàn thiện:
1. UI cấu hình Bot Token (chỉ nhập vào SecureStore), kiểm tra `getMe`, quản lý grant theo Zalo user ID và giao diện quản lý kiến thức.
2. Adapter AI/provider (nếu cần sinh ngôn ngữ tự nhiên), cùng pipeline đề xuất có nguồn và kiểm thử chống prompt injection.
3. Webhook HTTPS cho production (hoặc polling chỉ để thử nghiệm); webhook phải kiểm tra `X-Bot-Api-Secret-Token` bằng so sánh constant-time. Không bật webhook và polling cùng lúc.
4. Queue sự kiện bền vững/chống trùng theo message_id, retry có giới hạn và audit log không chứa token/nội dung nhạy cảm.
5. Gắn router và learning service vào vòng đời MainWindow; thu thập nguồn hội thoại/lỗi, đọc cấu trúc Excel và phương pháp báo cáo có lọc dữ liệu.
6. Gắn router vào trạng thái workbook đang mở; đọc dữ liệu mới nhất từ `kho.xlsx` và áp dụng reconciliation có preview. Mọi ghi phải đi qua luồng UI hiện hữu và writer của workbook; không ghi từ cloud worker trực tiếp.
7. Xây hàng đợi lệnh hai chiều có mã yêu cầu, trạng thái draft/confirmed/committed/rejected, người tạo, người xác nhận và idempotency key. Bot chỉ tạo draft; người có quyền xác nhận trong Kho-VT trước khi ghi.
8. Sau commit, đọc lại workbook, kiểm tra fingerprint và dữ liệu ghi thực tế; trả kết quả cho đúng chat người tạo.
9. Smoke tests thực thi trên Windows: token sai, ID lạ, quyền chéo, nhóm chat, event trùng, workbook khóa/thay đổi, timeout API, lỗi mạng, retry, restart và rollback.

## Giới hạn hiện tại

Không tự tạo Worker/D1/KV hoặc cơ sở dữ liệu nghiệp vụ trên cloud. Khi cần nhận webhook từ internet, chỉ dùng một endpoint HTTPS làm lớp vận chuyển sự kiện; không lưu trạng thái tồn kho ở đó. Nếu ứng dụng Windows hoặc máy chứa `kho.xlsx` tắt, tích hợp không thể xử lý nghiệp vụ cho đến khi máy chạy lại.

## Kiến trúc nâng cấp đã chốt — AI Supervisor đa chuyên gia

### 1. Phân lớp hệ thống

- **Data plane:** chỉ ứng dụng Kho-VT đọc/ghi workbook `kho.xlsx`; mọi truy vấn nghiệp vụ phải lấy dữ liệu hiện thời từ workbook đã nạp. Không tạo bản sao dữ liệu nghiệp vụ trong cloud hoặc Knowledge Hub.
- **Knowledge plane:** lưu kiến thức giải thích tái sử dụng (FAQ, hướng dẫn đã duyệt, cách diễn giải lỗi và phương pháp báo cáo), có trạng thái Pending/Published/Rejected, fingerprint nguồn và người tạo/người duyệt. Không lưu tồn, số lượng, giá, phiếu, giao dịch hoặc kết quả báo cáo theo ngày.
- **Control plane:** `ZaloBotAccessPolicy` deny-by-default; tách quyền đọc, tạo yêu cầu, duyệt yêu cầu, nhập, xuất, đào tạo và duyệt kiến thức. Quyền đọc/đào tạo không suy ra quyền duyệt hay giao dịch.
- **AI plane:** `ZaloAiSupervisor` điều phối ConversationAnalyst, InventoryProcedureExpert, KnowledgeCurator và QualityEvaluator. Các chuyên gia chỉ phân tích/phân loại/kiểm định; không có tool ghi workbook hay quyền giao dịch. Supervisor là điểm duy nhất tổng hợp câu trả lời.

### 2. Mức tự chủ có kiểm soát

- Kiến thức phổ thông từ nguồn đã khử dữ liệu nhạy cảm có thể tự phát hành theo chế độ B hiện hữu.
- Quy trình, cấu trúc workbook và nội dung nghiệp vụ nhạy cảm vẫn chờ người có `ApproveKnowledge` duyệt.
- Supervisor ưu tiên truy xuất kiến thức đã phát hành. Nếu không có nguồn phù hợp, phải hỏi lại hoặc từ chối; không tự tạo số liệu.
- Yêu cầu duyệt/nhập/xuất hoặc thay đổi dữ liệu nghiệp vụ luôn bị chặn khỏi đường gọi AI provider. Bot chỉ hướng dẫn mở ứng dụng để người được phân quyền xác nhận.
- `TransactionActionAllowed` luôn false ở kết quả Supervisor. Không có dependency tới workbook writer, request writer hoặc movement writer.

### 3. Hybrid tiết kiệm

- `IZaloAiCompletionProvider` là hợp đồng trung lập nhà cung cấp; không khóa vào Gemini/OpenAI hoặc nhà cung cấp trả phí.
- Mặc định `AllowExternalProvider=false`: chỉ dùng kiến thức đã duyệt, không phát sinh chi phí mô hình.
- Chỉ khi cấu hình rõ `AllowExternalProvider=true` và provider đã được cấu hình, Supervisor mới gửi tối đa một câu hỏi đã giới hạn độ dài/khử email, điện thoại và chuỗi bí mật.
- Không gửi workbook, số liệu tồn, phiếu, giao dịch, transcript thô hoặc token Zalo tới provider.
- Không có provider được cấu hình trong PR này; đây là abstraction và orchestration an toàn, không tuyên bố AI model đã hoạt động.

### 4. Các thành phần mã mới

- `Services/ZaloAiSupervisor.cs`: mô hình kết quả, vai trò chuyên gia, knowledge retriever adapter, provider contract, policy và orchestrator.
- `Services/ZaloBotCommandRouter.cs`: bổ sung `HandleAsync` để đưa hội thoại tự nhiên qua Supervisor; các lệnh nghiệp vụ hiện hữu vẫn giữ nguyên hành vi an toàn.
- `tests/ZaloBot.SmokeTests/ZaloAiSupervisorSmokeTests.cs`: kiểm tra deny-before-provider, local-first, sensitive-intent block, specialist findings, giới hạn một lần gọi provider và khử dữ liệu.
- Supervisor không thực hiện thao tác ghi và không có đường truy cập writer của `kho.xlsx`.

### 5. Gate còn phải nghiệm thu

1. Chạy Windows build và toàn bộ Zalo smoke tests trên SHA mới nhất.
2. Kiểm thử provider adapter thực tế với quota/cost cap, timeout, lỗi mạng và redaction; không bật provider mặc định.
3. Kiểm thử tích hợp router với luồng polling/webhook và Zalo private chat; hiện chưa bật lifecycle production.
4. Hoàn thiện UI cấu hình provider/token/grants và màn hình duyệt kiến thức; không đưa token vào Git hoặc workbook.
5. Kiểm thử workbook thực tế: fingerprint, xung đột, backup/read-back; không cho bot ghi trực tiếp.
6. Kiểm thử prompt injection, nội dung độc hại, câu hỏi nghiệp vụ lách từ khóa và rò rỉ dữ liệu.
7. Chỉ xem xét Ready for review/merge khi PR #50 nền và PR #51 có CI/QA đủ bằng chứng. Không bypass Branch Protection.


## Cập nhật triển khai UI và vòng đời Bot

- `ZaloBotAdminWindow.xaml` / `.xaml.cs`: màn hình quản trị cấu hình Bot Token/Webhook Secret (chỉ lưu DPAPI CurrentUser), kiểm tra `getMe`, quản lý grant theo Zalo User ID, duyệt/từ chối kiến thức và xem kiến thức đã phát hành.
- `MainWindow.xaml` / `.xaml.cs`: thêm điều hướng “AI & Zalo Bot”.
- `Services/ZaloBotPollingService.cs`: polling nền khi ứng dụng Windows đang mở; chỉ xử lý private chat, gọi router/Supervisor và gửi phản hồi. Khi ứng dụng chưa nạp `kho.xlsx`, bot từ chối tra cứu và yêu cầu mở workbook chính.
- `Services/ZaloBotUpdateLedger.cs`: sổ chống phát lại chỉ lưu khóa chat/message, mã hóa DPAPI, giới hạn 5.000 khóa; không lưu transcript.
- Zalo smoke suite bổ sung kiểm tra replay ledger tồn tại qua lần khởi động lại.
- Polling và webhook không được chạy đồng thời. UI hiện cung cấp polling thực tế; webhook chưa bật vì cần endpoint HTTPS công khai, xác minh header secret constant-time, durable ingress và kiểm thử mạng. Không tạo Worker/D1/KV hay bản sao dữ liệu kho.
- UI quản lý quyền/kiến thức là thao tác local trên máy Windows; sau khi thay đổi grant cần lưu cấu hình DPAPI trước khi khởi động lại polling. AI không được cấp tool ghi workbook.
