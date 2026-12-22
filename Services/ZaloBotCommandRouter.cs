using System.Globalization;

namespace HisaWarehouse.Services;

/// <summary>
/// Read-only command router. Business writes are deliberately delegated to a
/// desktop confirmation workflow and are never executed by a chat message.
/// </summary>
public sealed class ZaloBotCommandRouter
{
    private readonly ZaloBotAccessPolicy _access;
    private readonly ZaloBotLearningService? _learning;
    private readonly ZaloAiSupervisor? _supervisor;

    public ZaloBotCommandRouter(ZaloBotAccessPolicy access, ZaloBotLearningService? learning = null,
        ZaloAiSupervisor? supervisor = null)
    {
        _access = access;
        _learning = learning;
        _supervisor = supervisor;
    }

    /// <summary>Asynchronous natural-language entry point; command handling remains unchanged.</summary>
    public async Task<string> HandleAsync(string senderId, string command, InventoryState state,
        string chatType = "PRIVATE", CancellationToken cancellationToken = default)
    {
        if (!string.Equals(chatType, "PRIVATE", StringComparison.OrdinalIgnoreCase))
            return "Kho-VT Bot chỉ xử lý tin nhắn riêng tư; không chấp nhận lệnh từ nhóm.";

        var first = command.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault()?.TrimStart('/').ToLowerInvariant() ?? string.Empty;
        var knownCommands = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "start", "help", "trogiup", "ton", "tonkho", "tim", "vat_tu", "lichsu",
          "yeucau", "taoyeucau", "duyet", "nhap", "xuat" };
        if (knownCommands.Contains(first) || _supervisor is null)
            return Handle(senderId, command, state, chatType);

        if (!_access.IsAllowed(senderId, ZaloKhoPermission.ReadInventory))
            return "Bạn chưa được cấp quyền sử dụng trợ lý Kho-VT.";
        var result = await _supervisor.AskAsync(command, senderId, _access, cancellationToken)
            .ConfigureAwait(false);
        return result.Answer;
    }

    public string Handle(string senderId, string command, InventoryState state, string chatType = "PRIVATE")
    {
        if (!string.Equals(chatType, "PRIVATE", StringComparison.OrdinalIgnoreCase))
            return "Kho-VT Bot chỉ xử lý tin nhắn riêng tư; không chấp nhận lệnh từ nhóm.";

        var parts = command.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return Help();
        var verb = parts[0].TrimStart('/').ToLowerInvariant();
        var query = parts.Length > 1 ? parts[1].Trim() : "";

        if (verb is "start" or "help" or "trogiup") return Help();
        var required = verb switch
        {
            "ton" or "tonkho" or "tim" or "vat_tu" or "lichsu" => ZaloKhoPermission.ReadInventory,
            "yeucau" or "taoyeucau" => ZaloKhoPermission.CreateRequest,
            "duyet" => ZaloKhoPermission.ApproveRequest,
            "nhap" => ZaloKhoPermission.ReceiveStock,
            "xuat" => ZaloKhoPermission.IssueStock,
            _ => ZaloKhoPermission.None
        };
        if (required == ZaloKhoPermission.None)
        {
            if (!_access.IsAllowed(senderId, ZaloKhoPermission.ReadInventory))
                return "Bạn chưa được cấp quyền tra cứu trợ lý Kho-VT.";
            return _learning?.TryAnswer(command) ?? Help();
        }
        if (!_access.IsAllowed(senderId, required)) return "Bạn chưa được cấp quyền cho thao tác này.";

        return verb switch
        {
            "ton" or "tonkho" => GetStock(state, query),
            "tim" or "vat_tu" => SearchItems(state, query),
            "lichsu" => GetHistory(state, query),
            "yeucau" or "taoyeucau" => "Bạn có quyền tạo yêu cầu vật tư. Hãy hoàn tất phiếu trong Kho-VT trên máy tính; bot chưa tạo hoặc ghi phiếu.",
            "duyet" => "Bạn có quyền duyệt yêu cầu. Hãy mở phiếu trong Kho-VT và xác nhận trực tiếp; bot không tự duyệt qua tin nhắn.",
            "nhap" => "Bạn có quyền nhập kho. Hãy mở phiếu trên Kho-VT và xác nhận trực tiếp; bot không tự ghi nhận nhập kho.",
            "xuat" => "Bạn có quyền xuất kho. Hãy mở phiếu trên Kho-VT và xác nhận trực tiếp; bot không tự ghi nhận xuất kho.",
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
