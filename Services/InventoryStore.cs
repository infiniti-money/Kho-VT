using System.IO;
using System.Text.Json;
using System.Threading;
using Microsoft.Web.WebView2.Core;

namespace HisaWarehouse.Services;

public static class InventoryStore
{
    private const string StorageKey = "hisa.warehouse.state.v1";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };

    public static async Task<string?> GetLegacyWorkbookPathAsync(CoreWebView2 storageCore)
    {
        var encoded = await storageCore.ExecuteScriptAsync($"localStorage.getItem({JsonSerializer.Serialize(StorageKey)});");
        var json = JsonSerializer.Deserialize<string>(encoded);
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            var legacy = JsonSerializer.Deserialize<InventoryState>(json, JsonOptions);
            return string.IsNullOrWhiteSpace(legacy?.PrimaryExcelPath) ? null : legacy.PrimaryExcelPath;
        }
        catch (JsonException) { return null; }
    }

    public static async Task<InventoryState> LoadOrSeedAsync(CoreWebView2 storageCore, string workbookPath)
    {
        if (string.IsNullOrWhiteSpace(workbookPath) || !File.Exists(workbookPath))
            throw new FileNotFoundException("Hãy chọn file kho.xlsx chính đang tồn tại.", workbookPath);
        workbookPath = Path.GetFullPath(workbookPath);
        var storedJson = WorkbookStateStore.Read(workbookPath);
        InventoryState state;
        if (!string.IsNullOrWhiteSpace(storedJson))
        {
            state = JsonSerializer.Deserialize<InventoryState>(storedJson, JsonOptions)
                ?? throw new InvalidDataException("Trạng thái HISA trong kho.xlsx không đọc được.");
        }
        else
        {
            var encoded = await storageCore.ExecuteScriptAsync($"localStorage.getItem({JsonSerializer.Serialize(StorageKey)});");
            var legacyJson = JsonSerializer.Deserialize<string>(encoded);
            if (!string.IsNullOrWhiteSpace(legacyJson))
                state = JsonSerializer.Deserialize<InventoryState>(legacyJson, JsonOptions)
                    ?? throw new InvalidDataException("Dữ liệu HISA cũ không đọc được; không tự ghi đè.");
            else
            {
                var seedPath = Path.Combine(AppContext.BaseDirectory, "data", "initial_data.json");
                if (!File.Exists(seedPath))
                    throw new FileNotFoundException("Không tìm thấy dữ liệu khởi tạo để nhập lần đầu.", seedPath);
                state = JsonSerializer.Deserialize<InventoryState>(await File.ReadAllTextAsync(seedPath), JsonOptions)
                    ?? throw new InvalidDataException("Tệp dữ liệu khởi tạo không đọc được.");
            }
            if (string.IsNullOrWhiteSpace(state.PrimaryExcelPath) ||
                !Path.GetFullPath(state.PrimaryExcelPath).Equals(workbookPath, StringComparison.OrdinalIgnoreCase))
            {
                var preview = PrimaryWorkbookReconciler.Prepare(workbookPath, state);
                PrimaryWorkbookReconciler.Apply(preview, state);
            }
        }
        state.PrimaryExcelPath = workbookPath;
        Normalize(state);
        WorkbookStateStore.Write(workbookPath, JsonSerializer.Serialize(state, JsonOptions));
        await storageCore.ExecuteScriptAsync($"localStorage.removeItem({JsonSerializer.Serialize(StorageKey)});");
        return state;
    }

    public static Task SaveAsync(CoreWebView2 storageCore, InventoryState state)
    {
        _ = storageCore; // Kept for call-site compatibility; WebView2 is no longer a business-data store.
        if (string.IsNullOrWhiteSpace(state.PrimaryExcelPath))
            throw new InvalidOperationException("Chưa chọn kho.xlsx làm nguồn dữ liệu duy nhất.");
        Normalize(state);
        WorkbookStateStore.Write(state.PrimaryExcelPath, JsonSerializer.Serialize(state, JsonOptions));
        return Task.CompletedTask;
    }

    public static InventoryState? ReadBackup(string path)
    {
        var state = JsonSerializer.Deserialize<InventoryState>(File.ReadAllText(path), JsonOptions);
        if (state is null) return null;
        if (state.AppVersion < 3) MigrateCatalogs(state);
        Normalize(state);
        return state;
    }

    public static string SerializeBackup(InventoryState state) => JsonSerializer.Serialize(state, new JsonSerializerOptions(JsonOptions) { WriteIndented = true });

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
        state.ReferencePath ??= "";
        state.SourceAudit ??= new SourceAudit();
        foreach (var item in state.Products)
        {
            item.WarehouseStocks ??= new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var warehouse in state.Warehouses)
                item.WarehouseStocks.TryAdd(warehouse, 0);
            if (string.IsNullOrWhiteSpace(item.Barcode)) item.Barcode = item.Sku;
        }
        state.Recipients = state.Recipients.Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase).ToList();
        state.Departments = state.Departments.Concat(state.Products.Select(p => p.Department))
            .Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase).ToList();
        PrintTemplateService.EnsureDefaults(state);
        state.AppVersion = 4;
    }

    private static void MigrateCatalogs(InventoryState state)
    {
        state.Products ??= [];
        state.Transactions ??= [];
        state.Departments ??= [];
        state.Recipients ??= [];
        var seedPath = Path.Combine(AppContext.BaseDirectory, "data", "initial_data.json");
        if (!File.Exists(seedPath)) return;
        try
        {
            var seed = JsonSerializer.Deserialize<InventoryState>(File.ReadAllText(seedPath), JsonOptions);
            if (seed is null) return;
            var seedBySku = seed.Products.ToDictionary(p => p.Sku, StringComparer.OrdinalIgnoreCase);
            foreach (var item in state.Products)
                if (string.IsNullOrWhiteSpace(item.Department) && seedBySku.TryGetValue(item.Sku, out var source)) item.Department = source.Department;
            if (state.Departments.Count == 0) state.Departments = [.. seed.Departments];
        }
        catch { /* Keep the user's saved inventory if optional migration data is unavailable. */ }
        state.Departments ??= [];
        state.Recipients ??= [];
        state.Recipients = state.Recipients.Concat(state.Transactions.Select(t => t.Partner))
            .Where(value => !string.IsNullOrWhiteSpace(value)).Select(value => value.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        state.AppVersion = 3;
    }
}
