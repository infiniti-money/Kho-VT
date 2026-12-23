# Đối chiếu Bravo chỉ đọc bằng Excel — Tồn kho theo vật tư và kho

## 1. Quyết định đã chốt

Kho-VT sử dụng **file Excel xuất thủ công từ Bravo hàng tuần** với mục đích duy nhất là lấy số liệu tham chiếu để đối chiếu tồn kho.

- Kho-VT tiếp tục là hệ thống ghi nhận số liệu thực tế phát sinh tại kho.
- Bravo là nguồn dữ liệu tham chiếu độc lập.
- Phạm vi phiên bản đầu: tồn kho theo **mã vật tư + mã kho**.
- File Excel Bravo được mở chỉ đọc; không tạo, sửa, xóa chứng từ hoặc số dư trên Bravo. Không cần API hay credential Bravo.
- Không tự động ghi số liệu Bravo vào Kho-VT; không tự điều chỉnh tồn Kho-VT theo kết quả so sánh.
- Không hợp nhất hai database và không dùng số liệu Bravo làm nguồn tồn thực tế. Mỗi file tạo một snapshot lịch sử độc lập.

## 2. Luồng dữ liệu

```mermaid
flowchart LR
  A[Bravo Excel<br/>Read-only] --> B[Excel Import Adapter]
  B --> C[Validate + Normalize]
  C --> D[Snapshot tham chiếu Bravo]
  E[Kho-VT PostgreSQL<br/>Số liệu thực tế] --> F[Reconciliation Service]
  D --> F
  F --> G[Kết quả đối chiếu]
  G --> H[Báo cáo chênh lệch]
  G --> I[Audit + lịch sử lần chạy]
```

Luồng chỉ đi từ Bravo vào vùng dữ liệu tham chiếu của Kho-VT. Không có luồng ghi ngược.

## 3. Cấu trúc file Excel đầu vào

Mỗi dòng Excel cần có tối thiểu các cột:

| Trường | Ý nghĩa |
|---|---|
| Mã vật tư / Mã hàng / Mã SKU | Mã vật tư nguồn từ Bravo |
| Mã kho | Mã kho nguồn từ Bravo |
| Số lượng tồn / Tồn kho / Tồn cuối / Tồn hiện tại | Số lượng tồn tại thời điểm snapshot |
| Đơn vị tính (không bắt buộc) | Đơn vị tính nguồn |
| Tên vật tư (không bắt buộc) | Tên vật tư nguồn |
| Thời điểm file | Thời điểm file được cập nhật, dùng tham chiếu |
| SHA-256 | Dấu vân tay file để chống nhập trùng |

Ứng dụng giữ nguyên mã nguồn. Bản triển khai hiện tại ghép chính xác mã vật tư + mã kho; chưa tự suy đoán mapping gần đúng. Nếu mã kho trong Kho-VT và Bravo khác nhau, dòng sẽ được hiển thị là chỉ có ở một bên cho đến khi có bảng mapping được phê duyệt.

## 4. Quy tắc so sánh

Khóa đối chiếu: `(item_code, warehouse_code)`, sau khi áp dụng mapping đã được người có quyền phê duyệt.

Với từng khóa:

- `kho_vt_quantity`: số dư thực tế lấy từ Kho-VT tại snapshot đối chiếu.
- `bravo_quantity`: số dư đọc từ Bravo tại snapshot nguồn.
- `difference = kho_vt_quantity - bravo_quantity`.
- `difference = 0`: khớp.
- `difference > 0`: Kho-VT cao hơn Bravo.
- `difference < 0`: Kho-VT thấp hơn Bravo.

Phải hiển thị riêng các trường hợp chỉ có ở Kho-VT, chỉ có ở Bravo, thiếu mã kho/mã vật tư, sai đơn vị tính hoặc không thể mapping. Không tự gộp các mã không tương đương.

## 5. Snapshot, lịch sử và audit

Mỗi lần đối chiếu tạo một run riêng, tối thiểu lưu:

- ID snapshot, thời gian nhập và thời gian cập nhật file nguồn.
- Tên file, đường dẫn nguồn, SHA-256, thời điểm nhập và thời điểm file được cập nhật.
- Tổng số dòng nhận được, số dòng hợp lệ, số dòng lỗi, số khóa trùng.
- Khóa đối chiếu theo mã vật tư + mã kho; các trường hợp chưa khớp mã phải được hiển thị riêng.
- Snapshot số dư Kho-VT được dùng trong lần đối chiếu.
- Kết quả theo từng khóa và tổng hợp chênh lệch.
- Hash của payload/snapshot đã chuẩn hóa để hỗ trợ kiểm tra tính toàn vẹn.

Không có credential Bravo trong luồng Excel. Không đưa dữ liệu bí mật hoặc dữ liệu không cần thiết vào lịch sử.

Mỗi file được đọc toàn bộ trong một lần nhập. Nếu cấu trúc file sai, có mã vật tư/mã kho thiếu, số lượng không hợp lệ hoặc khóa trùng, thao tác bị từ chối và không lưu snapshot thành công.

## 6. Bảo mật và giới hạn quyền

- File Bravo được mở chỉ đọc bằng ClosedXML; ứng dụng không lưu ngược vào file nguồn.
- Không có API Bravo, database Bravo hoặc credential Bravo trong luồng triển khai này.
- Snapshot và lịch sử được lưu trong LocalAppData của tài khoản Windows hiện tại, tách biệt với dữ liệu nghiệp vụ Kho-VT.
- Không có nút ghi ngược Bravo, đồng bộ tồn hoặc tự điều chỉnh tồn Kho-VT.
- Người dùng phải xác nhận trước khi nhập file mới.

## 7. Giao diện dự kiến

Mục **Đối chiếu Bravo** gồm:

1. Chọn thư mục chứa file Excel Bravo và quét file mới.
2. Chọn file chưa nhập; xác nhận trước khi tạo snapshot.
3. Đối chiếu chỉ đọc theo mã vật tư + mã kho.
4. Bảng kết quả: mã vật tư, tên, mã kho, tồn Kho-VT, tồn Bravo, chênh lệch, trạng thái.
5. Bộ lọc: chỉ chênh lệch, chỉ có một bên, lỗi mapping, tất cả.
6. Chi tiết tên file, SHA-256 và thời điểm snapshot.
7. Xuất báo cáo và xem lịch sử đối chiếu.

Không cung cấp nút “Đồng bộ tồn”, “Ghi sang Bravo” hoặc tự động sửa số dư. Nếu cần điều chỉnh nghiệp vụ Kho-VT, người dùng phải thực hiện quy trình nhập/xuất/kiểm kê riêng có xác nhận và audit.

## 8. Quy trình nhập file hàng tuần

- Người dùng chọn thư mục chứa file Excel xuất từ Bravo.
- Ứng dụng quét `.xlsx`/`.xlsm`, loại file lock `~$` và nhận diện file đã nhập bằng SHA-256.
- File mới được nhập theo xác nhận của người dùng; mỗi file tạo snapshot riêng, không ghi đè lịch sử.
- Header cần có mã vật tư, mã kho và số lượng tồn; tên vật tư/đơn vị tính là trường bổ sung. Tên cột được chuẩn hóa không phân biệt dấu và hoa thường.
- Ghép chính xác theo `(mã vật tư, mã kho)`. Không tự ghép gần đúng.
- Lịch sử được lưu tại LocalAppData của người dùng, kèm SHA-256 và toàn bộ kết quả đối chiếu.
- File Bravo chỉ được đọc. Không sửa file nguồn, không ghi dữ liệu Bravo vào bảng nghiệp vụ Kho-VT.

## 9. Tiêu chí nghiệm thu

- [ ] File Excel Bravo được đọc chỉ đọc, không sửa file nguồn.
- [ ] Không có kết nối ghi hoặc API call tới Bravo.
- [ ] Phát hiện file trùng bằng SHA-256 và phát hiện mã vật tư/mã kho trùng trong cùng file.
- [ ] Mapping mã vật tư + mã kho có phiên bản, audit và phê duyệt.
- [ ] So sánh đúng theo từng cặp mã vật tư/kho.
- [ ] Kiểm thử số dương, số âm, số thập phân, số 0, mã chỉ có một bên và sai đơn vị.
- [ ] Snapshot Kho-VT và Bravo hiển thị thời điểm rõ ràng; lịch sử các tuần được giữ độc lập.
- [ ] API lỗi/timeout/partial response không bị đánh dấu thành công.
- [ ] Không có thao tác ghi ngược Bravo hoặc tự sửa số liệu Kho-VT.
- [ ] Có kiểm thử bảo mật, phân quyền, log redaction và kiểm thử dữ liệu lớn.
- [ ] Người dùng nghiệm thu báo cáo chênh lệch trước khi bật sử dụng chính thức.

**Trạng thái:** Đã triển khai bản đầu chức năng chọn thư mục, quét file Excel mới, chống nhập trùng SHA-256, lưu lịch sử snapshot và so sánh theo mã vật tư + mã kho. Còn cần kiểm thử trên file Bravo thực tế, xác minh ánh xạ mã kho và nghiệm thu báo cáo.