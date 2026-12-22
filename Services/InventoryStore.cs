using System.IO;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace HisaWarehouse.Services;

/// <summary>
/// One-time migration bridge from the retired WebView localStorage cache.
/// All ongoing business state is stored in the selected kho.xlsx workbook.
/// </summary>
public static class InventoryStore
{
    private const string StorageKey = "hisa.warehouse.state.v1";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    public static async Task<InventoryState?> TryLoadLegacyAsync(CoreWebView2 storageCore)
    {
        var encoded = await storageCore.ExecuteScriptAsync($"localStorage.getItem({JsonSerializer.Serialize(StorageKey)});");
        var json = JsonSerializer.Deserialize<string>(encoded);
        if (string.IsNullOrWhiteSpace(json)) return null;
        var saved = JsonSerializer.Deserialize<InventoryState>(json, JsonOptions)
            ?? throw new InvalidDataException("Dữ liệu HISA cũ không đọc được để di chuyển sang kho.xlsx.");
        Normalize(saved);
        return saved;
    }

    public static async Task ClearLegacyAsync(CoreWebView2 storageCore)
    {
        var key = JsonSerializer.Serialize(StorageKey);
        var result = await storageCore.ExecuteScriptAsync($"localStorage.removeItem({key}); localStorage.getItem({key}) === null;");
        if (!string.Equals(result, "true", StringComparison.Ordinal))
            throw new IOException("Không xóa được bản dữ liệu localStorage cũ sau khi di chuyển.");
    }

    private static void Normalize(InventoryState state)
    {
        state.Warehouses ??= [];
        state.Categories ??= [];
        state.Units ??= [];
        state.Departments ??= [];
        state.Recipients ??= [];
        state.SelectedWarehouses ??= [];
        state.Products ??= [];
        state.Transactions ??= [];
        state.PendingMovements ??= [];
        state.MaterialRequests ??= [];
        state.PrintTemplates ??= [];
        state.SourceAudit ??= new SourceAudit();
        foreach (var item in state.Products)
        {
            item.WarehouseStocks ??= new Dictionary<string, double>(StringComparer.Ordinal);
            if (string.IsNullOrWhiteSpace(item.Barcode)) item.Barcode = item.Sku;
        }
        state.Departments = state.Departments.Concat(state.Products.Select(p => p.Department))
            .Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase).ToList();
        state.Recipients = state.Recipients.Concat(state.Transactions.Select(t => t.Partner))
            .Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase).ToList();
        PrintTemplateService.EnsureDefaults(state);
        state.AppVersion = 3;
    }
}
