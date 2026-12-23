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

## 3. Hợp đồng dữ liệu chuẩn hóa

Mỗi dòng tồn kho Bravo sau khi chuẩn hóa phải có tối thiểu:

| Trường | Ý nghĩa |
|---|---|
| `item_code` | Mã vật tư chuẩn từ Bravo |
| `warehouse_code` | Mã kho chuẩn từ Bravo |
| `quantity` | Số lượng tồn tại thời điểm snapshot |
| `unit_code` | Đơn vị tính nếu API cung cấp |
| `as_of` | Thời điểm dữ liệu có hiệu lực |
| `source_record_id` | ID dòng nguồn nếu API cung cấp |
| `source_updated_at` | Thời điểm cập nhật nguồn nếu API cung cấp |

Adapter phải giữ nguyên mã nguồn; mapping mã vật tư/kho (nếu cần) được lưu thành cấu hình đối chiếu có phiên bản và audit. Không tự ghép theo tên gần giống.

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

## 5. Snapshot, tính nhất quán và audit

Mỗi lần đối chiếu tạo một run riêng, tối thiểu lưu:

- ID lần chạy, trạng thái, người khởi chạy, thời gian bắt đầu/kết thúc.
- Tên file, đường dẫn nguồn, SHA-256, thời điểm nhập và thời điểm file được cập nhật.
- Tổng số dòng nhận được, số dòng hợp lệ, số dòng lỗi, số khóa trùng.
- Phiên bản mapping mã vật tư/kho.
- Snapshot số dư Kho-VT được dùng trong lần đối chiếu.
- Kết quả theo từng khóa và tổng hợp chênh lệch.
- Hash của payload/snapshot đã chuẩn hóa để hỗ trợ kiểm tra tính toàn vẹn.

Không ghi token, mật khẩu, API key hoặc dữ liệu xác thực vào log, artifact hay bảng audit. Secret phải được lưu trong kho bí mật phù hợp, không commit vào Git và không đưa vào file cấu hình người dùng.

Nếu API phân trang, adapter phải đọc đủ trang, phát hiện trang lặp/thiếu và chỉ đánh dấu snapshot hoàn chỉnh khi toàn bộ phân trang thành công. Lỗi API hoặc dữ liệu không đầy đủ phải làm run ở trạng thái failed/incomplete, không hiển thị như một lần đối chiếu thành công.

## 6. Bảo mật và giới hạn quyền

- Dùng credential Bravo chỉ có quyền đọc đúng API tồn kho cần thiết.
- Tách credential Bravo khỏi Supabase và khỏi đăng nhập người dùng Kho-VT.
- Không cho client WPF gọi endpoint tùy ý; dùng adapter có allowlist host/path, TLS validation, timeout, giới hạn kích thước và retry có kiểm soát.
- Không log Authorization header hoặc response chứa dữ liệu nhạy cảm.
- Dữ liệu tham chiếu Bravo được lưu tách biệt với bảng nghiệp vụ tồn kho Kho-VT.
- Tài khoản không có quyền đối chiếu không được xem snapshot/kết quả; thao tác chạy đối chiếu và thay đổi mapping phải có phân quyền/audit.

## 7. Giao diện dự kiến

Mục **Đối chiếu Bravo** gồm:

1. Trạng thái kết nối và kiểm tra API.
2. Chọn thời điểm/phạm vi snapshot (theo API Bravo hỗ trợ).
3. Chạy đối chiếu chỉ đọc.
4. Bảng kết quả: mã vật tư, tên, mã kho, tồn Kho-VT, tồn Bravo, chênh lệch, trạng thái.
5. Bộ lọc: chỉ chênh lệch, chỉ có một bên, lỗi mapping, tất cả.
6. Chi tiết nguồn và thời điểm snapshot.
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

**Trạng thái:** Đã chốt kiến trúc và phạm vi; adapter live còn chờ tài liệu API Bravo và thông tin môi trường không chứa bí mật.