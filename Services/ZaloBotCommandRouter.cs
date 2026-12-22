using System.Globalization;

namespace HisaWarehouse.Services;

/// <summary>
/// Read-only command router. Business writes are deliberately delegated to a
/// desktop confirmation workflow and are never executed by a chat message.
/// </summary>
public sealed class ZaloBotCommandRouter
{
    private readonly ZaloBotAccessPolicy _access;

    public ZaloBotCommandRouter(ZaloBotAccessPolicy access) => _access = access;

    public string Handle(string senderId, string command, InventoryState state)
    {
        if (!_access.IsAllowed(senderId, ZaloKhoPermission.ReadInventory))
            return "Tài khoản Zalo này chưa được cấp quyền tra cứu Kho-VT. Liên hệ quản trị kho.";

        var parts = command.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return Help();
        var verb = parts[0].TrimStart('/').ToLowerInvariant();
        var query = parts.Length > 1 ? parts[1].Trim() : "";

        return verb switch
        {
            "start" or "help" or "trogiup" => Help(),
            "ton" or "tonkho" => GetStock(state, query),
            "tim" or "vat_tu" => SearchItems(state, query),
            "lichsu" => GetHistory(state, query),
            "yeucau" or "taoyeucau" => _access.IsAllowed(senderId, ZaloKhoPermission.CreateRequest)
                ? "Đã nhận lệnh tạo yêu cầu. Để tránh ghi nhầm dữ liệu, hãy hoàn tất phiếu trong Kho-VT trên máy tính. Bot chưa tạo hoặc duyệt phiếu."
                : "Bạn chưa được cấp quyền tạo yêu cầu vật tư.",
            "duyet" => _access.IsAllowed(senderId, ZaloKhoPermission.ApproveRequest)
                ? "Tài khoản có quyền duyệt. Tuy nhiên bot không tự duyệt qua tin nhắn; hãy mở phiếu trong Kho-VT và xác nhận trực tiếp."
                : "Bạn chưa được cấp quyền duyệt yêu cầu.",
            "nhap" => _access.IsAllowed(senderId, ZaloKhoPermission.ReceiveStock)
                ? "Tài khoản có quyền nhập kho. Bot không tự ghi nhận nhập kho; cần mở phiếu trên Kho-VT và xác nhận trực tiếp."
                : "Bạn chưa được cấp quyền nhập kho.",
            "xuat" => _access.IsAllowed(senderId, ZaloKhoPermission.IssueStock)
                ? "Tài khoản có quyền xuất kho. Bot không tự ghi nhận xuất kho; cần mở phiếu trên Kho-VT và xác nhận trực tiếp."
                : "Bạn chưa được cấp quyền xuất kho.",
            _ => Help()
        };
    }

    private static string GetStock(InventoryState state, string sku)
    {
        if (string.IsNullOrWhiteSpace(sku)) return "Cú pháp: TON <SKU>";
        var item = state.Products.FirstOrDefault(x => x.Active && x.Sku.Equals(sku, StringComparison.OrdinalIgnoreCase));
        if (item is null) return $"Không tìm thấy mã vật tư {sku}.";
        var lines = item.WarehouseStocks.OrderBy(x => x.Key, StringComparer.CurrentCultureIgnoreCase)
            .Select(x => $"• {x.Key}: {Format(x.Value)} {item.Unit}").ToArray();
        return $"TỒN KHO · {item.Sku} — {item.Name}\n{(lines.Length == 0 ? "Chưa có số dư theo kho." : string.Join("\n", lines))}\nTổng tồn: {Format(item.TotalStock)} {item.Unit}";
    }

    private static string SearchItems(InventoryState state, string query)
    {
        if (query.Length < 2) return "Cú pháp: TIM <tên hoặc SKU>";
        var matches = state.Products.Where(x => x.Active &&
            (x.Sku.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
             x.Name.Contains(query, StringComparison.CurrentCultureIgnoreCase) ||
             x.Barcode.Contains(query, StringComparison.OrdinalIgnoreCase)))
            .Take(10).ToArray();
        if (matches.Length == 0) return "Không tìm thấy vật tư phù hợp.";
        return "KẾT QUẢ VẬT TƯ\n" + string.Join("\n", matches.Select(x =>
            $"• {x.Sku} — {x.Name} · {Format(x.TotalStock)} {x.Unit}"));
    }

    private static string GetHistory(InventoryState state, string sku)
    {
        if (string.IsNullOrWhiteSpace(sku)) return "Cú pháp: LICHSU <SKU>";
        var rows = state.Transactions.Where(x => x.Sku.Equals(sku, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(x => x.Date).Take(10).ToArray();
        if (rows.Length == 0) return "Không có lịch sử đã nạp cho mã này.";
        return $"LỊCH SỬ · {sku}\n" + string.Join("\n", rows.Select(x =>
            $"{x.Date?.ToString("dd/MM/yyyy", CultureInfo.GetCultureInfo("vi-VN")) ?? "—"} · {x.Type} · {Format(x.Quantity ?? 0)} {x.Unit} · {x.Warehouse} · {x.DocNo}"));
    }

    private static string Format(double value) => InventoryRow.FormatQuantity(value);

    private static string Help() =>
        "KHO-VT · ZALO BOT\n" +
        "TON <SKU> — Tra cứu tồn theo kho\n" +
        "TIM <tên/SKU> — Tìm vật tư\n" +
        "LICHSU <SKU> — 10 giao dịch gần nhất\n" +
        "YEUCAU — Hướng dẫn tạo yêu cầu (không tự ghi phiếu)\n" +
        "DUYET <mã phiếu> — Yêu cầu xác nhận trên ứng dụng\n" +
        "NHAP / XUAT — Không tự ghi nhận giao dịch.";
}
