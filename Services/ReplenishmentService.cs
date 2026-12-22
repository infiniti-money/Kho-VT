namespace HisaWarehouse.Services;

/// <summary>Một dòng gợi ý nhập theo tồn hiện tại, lịch sử xuất 90 ngày và yêu cầu đang chờ.</summary>
public sealed class ReplenishmentSuggestion
{
    public string Sku { get; init; } = "";
    public string Name { get; init; } = "";
    public string Unit { get; init; } = "";
    public double CurrentStock { get; init; }
    public double MinimumStock { get; init; }
    public double PendingQuantity { get; init; }
    public double IssuedQuantity90Days { get; init; }
    public int IssueCount90Days { get; init; }
    public double AverageDailyUsage { get; init; }
    public double SuggestedQuantity { get; init; }
    public bool Selected { get; set; } = true;
    public double RequestedQuantity { get; set; }
    public string CurrentText => InventoryRow.FormatQuantity(CurrentStock);
    public string MinimumText => InventoryRow.FormatQuantity(MinimumStock);
    public string PendingText => InventoryRow.FormatQuantity(PendingQuantity);
    public string IssuedText => InventoryRow.FormatQuantity(IssuedQuantity90Days);
    public string AverageDailyText => InventoryRow.FormatQuantity(AverageDailyUsage);
}

public static class ReplenishmentService
{
    public const int HistoryDays = 90;
    public const int ForecastCoverDays = 30;

    public static List<ReplenishmentSuggestion> Generate(InventoryState state, string warehouse)
    {
        if (!state.Warehouses.Contains(warehouse, StringComparer.Ordinal)) return [];

        var today = DateOnly.FromDateTime(DateTime.Today);
        var historyStart = today.AddDays(-(HistoryDays - 1));
        var usageBySku = state.Transactions
            .Where(transaction => transaction.Type == "Xuất" &&
                                  transaction.Date is DateOnly date && date >= historyStart && date <= today &&
                                  string.Equals(transaction.Warehouse, warehouse, StringComparison.Ordinal) &&
                                  transaction.Quantity is double quantity && double.IsFinite(quantity) && quantity > 0)
            .GroupBy(transaction => transaction.Sku, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(
                group => group.Key,
                group => new
                {
                    Quantity = group.Sum(transaction => transaction.Quantity!.Value),
                    Count = group.Count()
                },
                StringComparer.OrdinalIgnoreCase);

        // Trừ các yêu cầu nhập còn hiệu lực cho đúng kho; yêu cầu cũ không có kho
        // không bị gán nhầm và vẫn cần được người quản lý kiểm tra thủ công.
        var pendingBySku = state.MaterialRequests
            .Where(request => request.Type == "Yêu cầu nhập vật tư" &&
                              (request.Status is "Chờ xử lý" or "Chờ duyệt" or "Đã duyệt") &&
                              string.Equals(request.Warehouse, warehouse, StringComparison.Ordinal))
            .SelectMany(request => request.Lines)
            .Where(line => double.IsFinite(line.Quantity) && line.Quantity > 0)
            .GroupBy(line => line.Sku, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Sum(line => line.Quantity), StringComparer.OrdinalIgnoreCase);

        return state.Products
            .Where(item => item.Active && item.MinStockDefined &&
                           double.IsFinite(item.MinStock) && item.MinStock > 0)
            .Select(item =>
            {
                var current = item.WarehouseStocks.GetValueOrDefault(warehouse);
                var pending = pendingBySku.GetValueOrDefault(item.Sku);
                var usage = usageBySku.GetValueOrDefault(item.Sku);
                var issued = usage?.Quantity ?? 0;
                var issueCount = usage?.Count ?? 0;
                var averageDaily = issued / HistoryDays;
                // Không để lịch sử xuất thấp làm giảm ngưỡng tồn tối thiểu đã cấu hình.
                // Mục tiêu bổ sung là mức lớn hơn giữa tồn tối thiểu và nhu cầu dự báo 30 ngày.
                var target = Math.Max(item.MinStock, averageDaily * ForecastCoverDays);
                var shortage = target - current - pending;
                return new ReplenishmentSuggestion
                {
                    Sku = item.Sku, Name = item.Name, Unit = item.Unit,
                    CurrentStock = current, MinimumStock = item.MinStock,
                    PendingQuantity = pending,
                    IssuedQuantity90Days = issued,
                    IssueCount90Days = issueCount,
                    AverageDailyUsage = averageDaily,
                    SuggestedQuantity = shortage,
                    RequestedQuantity = shortage
                };
            })
            .Where(suggestion => double.IsFinite(suggestion.CurrentStock) &&
                                 double.IsFinite(suggestion.SuggestedQuantity) &&
                                 suggestion.SuggestedQuantity > 0)
            .OrderBy(suggestion => suggestion.CurrentStock <= 0 ? 0 : 1)
            .ThenByDescending(suggestion => suggestion.IssueCount90Days)
            .ThenBy(suggestion => suggestion.CurrentStock / suggestion.MinimumStock)
            .ThenBy(suggestion => suggestion.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }
}
