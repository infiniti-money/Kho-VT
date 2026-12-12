# HISA · Quản lý kho vật tư

Ứng dụng Windows viết bằng C# WPF. Các biểu mẫu nghiệp vụ hiển thị ngay trong khung nội dung của cửa sổ chính, không mở cửa sổ ứng dụng con; lỗi nhập liệu được báo bằng thông báo ngay trong app. Giao diện gồm tổng quan, danh mục tồn, tìm kiếm nhanh, quản lý danh mục kho/đơn vị/bộ phận/người nhận, cảnh báo âm kho, phiếu nhập/xuất/điều chuyển có hàng chờ xác nhận, phiếu yêu cầu cấp/nhập vật tư, mẫu in chỉnh sửa được, nhật ký, báo cáo chi tiết, đối chiếu tồn thực tế từ Excel, tem mã vạch, ảnh vật tư và sao lưu. Logo được dùng trong cửa sổ và biểu tượng ứng dụng. Hai biểu đồ dùng Chart.js 4.5.1 trong WebView2; tệp Excel được đọc và tạo bằng ClosedXML.

![Logo HISA](Assets/hisa_logo.png)

**Bản Windows chính thức:** [v0.2.8](https://github.com/infiniti-money/Kho-VT/releases/tag/v0.2.8). Release gồm bộ cài `HISA-KhoVT-Setup.exe`, gói `HISA-KhoVT-Windows-x64.zip` và `SHA256SUMS.txt`. Kiểm SHA-256 bằng `Get-FileHash -Algorithm SHA256 <tệp>` rồi đối chiếu tệp công bố trước khi cài.

## Mục lục

- [Điều hướng nghiệp vụ](#điều-hướng-nghiệp-vụ)
- [Phạm vi trợ lý AN](#phạm-vi-trợ-lý-an)
- [Chạy từ mã nguồn](#chạy-từ-mã-nguồn)
- [Dữ liệu và lưu trữ](#dữ-liệu-và-lưu-trữ)
- [Kiến trúc và kiểm thử](#kiến-trúc-và-kiểm-thử)
- [Ảnh giao diện](#ảnh-giao-diện)

## Điều hướng nghiệp vụ

| Nhóm chức năng | Cách dùng | Khi nào dữ liệu thay đổi |
| --- | --- | --- |
| Trang đầu · danh mục và tra cứu | Xem tồn, biểu đồ, tìm SKU hoặc mã vạch; mở trang danh mục để chỉnh mặt hàng | Tra cứu không ghi sổ. |
| Nhập / xuất / điều chuyển | Tạo phiếu, chọn kho và vật tư; lưu chờ nếu chưa xác nhận thực tế | Phiếu chờ không tăng/giảm tồn. Khi xác nhận, ứng dụng kiểm lại số dư. |
| Yêu cầu vật tư | Soạn phiếu yêu cầu cấp/nhập | Không tác động tồn cho đến phiếu kho tương ứng. |
| Nhật ký · báo cáo · mẫu in | Rà giao dịch, kiểm chứng từ, xem trước mẫu phiếu và tem Code 39 | In không tạo giao dịch mới. |
| Sao lưu & dữ liệu → Đối chiếu nguồn tồn | Chọn nguồn Excel, xem chênh lệch, chọn kho và dòng cần điều chỉnh | Chỉ sau khi áp dụng, chênh lệch được ghi thành giao dịch Điều chỉnh. |
| Trò chuyện với An | Hỏi nghiệp vụ xuất / nhập / tồn, xem trước đề xuất hoặc bật giọng nói nếu đã đồng ý | AI không xác nhận thay người dùng hoặc tự ghi workbook. |

**Một lượt xuất vật tư:** kiểm SKU/kho → tạo phiếu → xem trước chứng từ → lưu chờ nếu chưa giao → xác nhận thực tế → kiểm nhật ký → in nếu cần. Khi chuyển máy, xuất JSON ở máy cũ và thử phục hồi trên hồ sơ thử trước.

## Phạm vi trợ lý AN

**AN chỉ hỗ trợ xuất - nhập - tồn kho vật tư**: tra cứu mã và tồn theo đơn vị, cảnh báo âm/thiếu kho, báo cáo giao dịch, đối chiếu tồn giữa KHO.xlsx và Bravo, hỗ trợ xem trước phiếu nhập/xuất và đề xuất để người dùng duyệt. AN có thể trò chuyện và nhận dạng giọng nói tiếng Việt qua Gemini với sự đồng ý của người dùng.

**Không tích hợp lịch hoặc ảnh Zalo**. Không đọc lịch giao hàng từ ảnh, không quản lý hợp đồng/kiện hàng và không tạo phiếu chờ từ lịch Zalo. Phiếu chờ nhập/xuất thông thường vẫn hoạt động độc lập và không thay đổi tồn đến khi người dùng xác nhận nghiệp vụ thực tế.

Các màn hình nghiệp vụ và quyền xác nhận giao dịch vẫn thuộc về người dùng; AI không tự ghi KHO.xlsx hoặc tự xác nhận nhập/xuất. Khi nâng cấp từ dữ liệu cũ, các trường kế hoạch Zalo không còn được nạp/lưu trong dữ liệu ứng dụng; **hãy sao lưu JSON trước khi nâng cấp** nếu cần giữ thông tin lịch sử. Những phiếu chờ đã lưu vẫn tiếp tục được quản lý như phiếu kho thông thường.

## Chạy từ mã nguồn

1. Cài .NET 10 SDK cho Windows.
2. Mở `run_from_source.bat`, hoặc chạy `dotnet run --project HisaWarehouse.csproj` trong thư mục này.
3. Nếu máy chưa có Microsoft Edge WebView2 Runtime, cài runtime Evergreen của Microsoft rồi mở lại ứng dụng.

## Mở bản Windows có sẵn

Chạy `open_app.bat`, hoặc mở `publish-reconciled/HISA Quan Ly Kho.exe`.

## Tạo lại bản Windows

Chạy `build_windows.bat`. Bản phát hành self-contained nằm trong `publish-reconciled`. Thư mục phát hành cần giữ các tệp nội dung `Assets`, `data`, `Web` và `static` cạnh chương trình. WebView2 Runtime vẫn cần được cài trên Windows.

## Dữ liệu và lưu trữ

Lần chạy đầu, ứng dụng nạp danh mục và lịch sử từ `data/initial_data.json`. Những thay đổi sau đó được lưu bằng `localStorage` của WebView2 trên máy hiện tại. Hồ sơ WebView2 được giữ tại `%LOCALAPPDATA%\HISA\QuanLyKho\WebView2`. Dùng **Sao lưu & dữ liệu** để xuất hoặc phục hồi tệp JSON khi chuyển máy.

App chỉ tạo giao dịch mới cho các phiếu nhập, xuất, điều chuyển và điều chỉnh. Các dòng lịch sử nhập từ Excel được giữ làm nhật ký tham chiếu và không cộng lại vào số dư snapshot. Phiếu nhập kho và phiếu xuất kho có thể in từ Nhật ký giao dịch sau khi lưu.

## Nhập và xuất Excel

Trong danh mục tồn kho, dùng **Mẫu Excel** để tạo mẫu có các cột SKU, tên, nhóm, đơn vị, bộ phận và số dư theo kho; **Xuất Excel** để tải danh mục hiện tại; **Nhập Excel** để thêm hoặc cập nhật hàng hóa. Ứng dụng cũng nhận cột `Mã hàng`, `Tên hàng`, `Đơn vị`, `Tồn tối thiểu`, `Bộ phận` và `Tồn hiện tại` từ workbook kho. Các số dư mới nhập sẽ tạo dòng điều chỉnh trong nhật ký.

Ảnh vật tư được nén trước khi lưu trong hồ sơ ứng dụng và bản sao lưu. Dung lượng ảnh tối đa toàn bộ danh mục là 2 MB để giữ dữ liệu cục bộ ổn định.

## Hàng chờ phiếu và đối chiếu tồn

Khi lập phiếu nhập/xuất/điều chuyển, tích **Lưu phiếu ở trạng thái chờ xác nhận** để giữ phiếu trong danh sách chờ mà chưa làm thay đổi tồn. Khi xác nhận, app kiểm tra lại số tồn hiện tại cho phiếu xuất/điều chuyển rồi mới ghi sổ.

Menu **Yêu cầu vật tư** tạo phiếu yêu cầu cấp hoặc nhập vật tư. Các yêu cầu giữ trạng thái riêng, không cập nhật tồn cho đến khi người dùng thực hiện phiếu kho tương ứng. Menu **Mẫu in phiếu** cho phép sửa đơn vị, tiêu đề, phần đầu/cuối và chữ ký; các mẫu được lưu cục bộ.

Trong **Sao lưu & dữ liệu**, chọn một thư mục có tệp `.xlsx` (app lấy tệp được cập nhật gần nhất) hoặc chọn thẳng một workbook. Trang **Đối chiếu nguồn tồn** so sánh SKU/Mã hàng và cột Tồn thực tế/Tồn hiện tại với tổng tồn trên app. Chọn kho ghi điều chỉnh, sửa cột **Tồn đề xuất**, chọn các dòng rồi áp dụng; phần chênh lệch được ghi thành giao dịch Điều chỉnh trong nhật ký. SKU chỉ có ở nguồn cần được thêm vào danh mục trước khi cập nhật tồn.

## Mã vạch và phiếu in

Tem SKU dùng chuẩn Code 39, hiển thị xem trước và in nhiều mã theo lưới A4. Phiếu nhập kho, xuất kho và điều chuyển có số chứng từ, kho, người thực hiện, vật tư, số lượng và khu vực ký nhận. Máy quét barcode hoạt động như bàn phím: đặt con trỏ vào ô quét, quét mã rồi nhấn Enter.

## Cấu trúc mã nguồn

- `MainWindow.xaml` và `MainWindow.xaml.cs`: cửa sổ Windows, điều hướng và các màn hình nghiệp vụ.
- `ItemEditorWindow.*`, `MovementWindow.*`, `PendingMovementsWindow.*`, `MaterialRequestsWindow.*`, `MaterialRequestEditorWindow.*`, `PrintTemplateWindow.*`, `CatalogsWindow.*`, `QuickSearchWindow.*`, `NegativeStockWindow.*`, `DetailedReportsWindow.*`, `ReferenceInventoryWindow.*`: biểu mẫu vật tư, luồng phiếu, danh mục và tra cứu/báo cáo.
- `Services/InventoryStore.cs`: lưu trạng thái vào localStorage của WebView2.
- `Services/BarcodeService.cs`: tạo hình Code 39 cho tem.
- `Services/ExcelInventoryService.cs`: tạo mẫu, nhập danh mục và xuất báo cáo Excel.
- `Services/ImageDataService.cs`: nén và hiển thị ảnh vật tư.
- `Assets/hisa_logo.png`, `Assets/hisa.ico`: logo giao diện và icon Windows.
- `Web/charts.html`, `Web/charts.js`: hai biểu đồ Chart.js.
- `data/initial_data.json`: dữ liệu khởi tạo được trích từ workbook nguồn.
- `PHAN_TICH_KHO.md`: phân tích workbook và quy tắc nhập số dư ban đầu.

## Kiến trúc và kiểm thử

```mermaid
flowchart LR
  Operator["Nhân viên kho"] --> WPF["Cửa sổ WPF .NET 10"]
  WPF --> Rules["Kiểm chứng từ và số tồn"]
  Rules --> Store["Trạng thái cục bộ · WebView2"]
  WPF --> Charts["WebView2 · Chart.js"]
  WPF --> Excel["Đọc và xuất workbook · ClosedXML"]
  WPF --> Print["Tem Code 39 và in chứng từ"]
```

Trên Windows có .NET 10 SDK, từ thư mục mã nguồn:

```powershell
dotnet build HisaWarehouse.csproj --configuration Release --nologo
dotnet run --project tests/WorkbookWriteSafety.SmokeTests/WorkbookWriteSafety.SmokeTests.csproj --configuration Release --nologo
dotnet run --project tests/BravoStock.SmokeTests/BravoStock.SmokeTests.csproj --configuration Release --nologo
dotnet run --project tests/WorkspaceNavigation.SmokeTests/WorkspaceNavigation.SmokeTests.csproj --configuration Release --nologo
```

- [CI Windows](.github/workflows/windows-build.yml) còn kiểm cấu trúc workbook, ghi bổ sung, điều hướng, phân nhóm thanh bên, nhận biết âm thanh và trình cập nhật ngoại tuyến. CI tạo gói thử; [workflow phát hành](.github/workflows/release.yml) là luồng riêng.
- Xem [phân tích workbook](PHAN_TICH_KHO.md) và [thành phần lưu trữ](Services/InventoryStore.cs). Kiểm tra nhập Excel bằng bản sao và nghiệm thu máy in/máy quét thực tế; không dùng Excel sản xuất làm fixture.
- Khi WebView2 không mở, kiểm WebView2 Runtime và tệp cạnh EXE. Khi số dư lệch, đối chiếu SKU, đơn vị, số dư đầu và giao dịch đã xác nhận trước khi chỉnh. Khi báo lỗi, gửi phiên bản, bước tái hiện và ảnh đã che dữ liệu; không đính kèm workbook thật hoặc khóa AI.

## Ảnh giao diện

Logo phía trên là nhận diện thương hiệu, không phải ảnh chụp. Chưa có album ảnh QA xác minh ở nhánh mặc định. Khi chụp Windows với dữ liệu mẫu, ưu tiên Trang đầu, danh mục/tồn, phiếu chờ, đối chiếu Excel và xem trước tem A4; chú thích phiên bản, Windows và DPI. Không chụp workbook đang dùng hoặc thông tin người nhận thật.
