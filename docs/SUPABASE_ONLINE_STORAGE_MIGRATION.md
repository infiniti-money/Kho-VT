# Chuyển Kho-VT sang Supabase PostgreSQL

## Quyết định
Supabase PostgreSQL sẽ là nguồn dữ liệu nghiệp vụ duy nhất sau khi cutover được nghiệm thu. `kho.xlsx` chỉ còn là nguồn di chuyển/đối chiếu trong giai đoạn chuyển đổi và sau đó là định dạng xuất/nhập báo cáo, không còn được dùng làm database song song.

## Trạng thái hiện tại
- Đã chốt lựa chọn Supabase PostgreSQL.
- PR nền #50 đang mở Draft và vẫn giữ mô hình workbook; PR #51 (Zalo Bot) đang mở Draft, xếp chồng trên PR #50.
- Nhánh chuyển đổi này được tạo từ head PR #51 để giữ nguyên chuỗi phụ thuộc, không sửa main.
- Kết nối Supabase hiện tại chỉ liệt kê hai project không liên quan đến Kho-VT; không xác minh được project Kho-VT và không có quyền đọc project ID từng được nhắc trước đây.
- Vì vậy KHÔNG áp dụng migration vào bất kỳ project nào, không tạo project mới, không phát sinh chi phí.
- Migration SQL bên cạnh chỉ là bản thiết kế có kiểm soát trong Git, chưa được triển khai lên Supabase.

## Mô hình dữ liệu đích
- `inventory_items`: danh mục vật tư và metadata ổn định.
- `stock_balances`: tồn theo mã vật tư/kho.
- `inventory_transactions`: nhật ký nhập/xuất/điều chuyển/điều chỉnh.
- `pending_movements`: phiếu chờ xác nhận.
- `material_requests`: phiếu yêu cầu và các dòng chi tiết.
- `warehouse_settings`: danh mục kho, đơn vị, bộ phận, người nhận, mẫu in và cấu hình không bí mật.
- `warehouse_memberships`: quyền owner/manager/operator/viewer gắn với Supabase Auth.
- `warehouse_migration_runs`: fingerprint, số lượng bản ghi và kết quả đối chiếu của từng lần di chuyển; không chứa bản sao dữ liệu nghiệp vụ.

## Nguyên tắc bảo toàn
1. Đóng băng thao tác ghi trên workbook trong cửa sổ chụp dữ liệu.
2. Sao lưu workbook gốc byte-for-byte, tính SHA-256, ghi kích thước và thời điểm.
3. Đọc workbook bằng parser hiện có, giữ nguyên ID, SKU, mã phiếu, ngày, số lượng, kho, người thực hiện, trạng thái, cờ legacy/affects-stock và dữ liệu phụ.
4. Preview import: đếm từng nhóm, phát hiện SKU/ID trùng, dòng thiếu khóa, giá trị không hợp lệ, ảnh quá lớn, lịch sử legacy.
5. Import theo batch có idempotency; không cộng tồn từ nhật ký legacy. Snapshot số dư và ledger phải được giữ riêng để so sánh, không tự suy diễn lại.
6. Đọc lại từ PostgreSQL và đối chiếu counts, unique IDs, SKU, từng số dư theo kho, tổng tồn, tổng dòng giao dịch, phiếu chờ, yêu cầu, cấu hình và fingerprint payload.
7. Chỉ cutover khi mọi sai lệch đã được giải thích và được người có thẩm quyền chấp nhận; nếu không, giữ Excel là nguồn chính và rollback không mất dữ liệu.
8. Sau cutover, tất cả thao tác app/bot đi qua cùng business services/API và giao dịch PostgreSQL; không cho AI gọi SQL trực tiếp.

## Bảo mật
- Không nhúng service-role key vào WPF, repo, file cấu hình công khai hoặc client.
- Đăng nhập bằng Supabase Auth; RLS bật trên mọi bảng public.
- Thành viên được cấp quyền qua quy trình quản trị riêng; không cho người dùng tự nâng role.
- Viewer chỉ đọc; operator ghi nghiệp vụ; manager/owner quản trị theo ma trận quyền.
- Secret lưu bằng Windows DPAPI hoặc secret store phù hợp; không ghi token vào workbook/Knowledge Hub.
- Kiểm thử RLS đa tài khoản, truy cập chéo, thu hồi phiên, và không dùng user_metadata để phân quyền.

## Gate bắt buộc trước cutover
- [ ] Xác minh đúng project ref và quyền truy cập project Supabase Kho-VT.
- [ ] Kiểm tra gói hiện tại/usage để xác nhận không phát sinh phí.
- [ ] Migration SQL review + Supabase security/performance advisors.
- [ ] Xây dựng importer/exporter thật từ workbook; không thay đổi file nguồn.
- [ ] Backup và SHA-256 được lưu ngoài workbook.
- [ ] Preview migration không ghi dữ liệu.
- [ ] Import thử vào môi trường được cấp phép; idempotent và có thể chạy lại.
- [ ] Read-back reconciliation đạt 100% cho counts/IDs/số dư/phiếu/lịch sử.
- [ ] App chuyển đọc/ghi sang PostgreSQL qua API có optimistic concurrency và transaction.
- [ ] Bot chỉ đọc/ghi qua cùng business API; event thông báo nhóm chỉ phát sau commit.
- [ ] CI Windows + smoke tests + kiểm thử workbook thực tế + kiểm thử RLS.
- [ ] Kế hoạch rollback được diễn tập.
- [ ] Chỉ chuyển chính thức sau phê duyệt nghiệm thu; không merge/release trước gate.

## Không làm trong giai đoạn này
- Không xóa hoặc chỉnh sửa `kho.xlsx`.
- Không import dữ liệu thật khi chưa xác định đúng project và chưa có file workbook thực tế.
- Không tự tạo Supabase project/branch có thể phát sinh phí.
- Không deploy Edge Function/Worker hoặc bật production.