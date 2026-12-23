using System.Security.Cryptography;
using System.Text.Json;
using ClosedXML.Excel;

namespace HisaWarehouse.Services;

/// <summary>
/// Read-only Bravo Excel snapshots. Bravo rows are isolated from operational
/// stock and are only compared with an in-memory Kho-VT stock snapshot.
/// </summary>
public static class BravoExcelReconciliationService
{
    public sealed record BravoRow(string ItemCode, string ItemName, string WarehouseCode, string Unit, double Quantity, int SourceRow);
    public sealed record ComparisonRow(string ItemCode, string ItemName, string WarehouseCode, string Unit,
        double? KhoVtQuantity, double? BravoQuantity)
    {
        public double? Difference => KhoVtQuantity.HasValue && BravoQuantity.HasValue
            ? KhoVtQuantity.Value - BravoQuantity.Value : null;
        public string Status => !KhoVtQuantity.HasValue ? "Chỉ có Bravo"
            : !BravoQuantity.HasValue ? "Chỉ có Kho-VT"
            : Math.Abs(Difference!.Value) < 0.000001 ? "Khớp" : "Chênh lệch";
    }
    public sealed record Snapshot(string Id, string FileName, string FilePath, string Sha256,
        DateTime ImportedAtLocal, DateTime? SourceDate, int SourceRows,
        int MatchCount, int DifferenceCount, int OnlyKhoCount, int OnlyBravoCount,
        List<ComparisonRow> Rows);
    public sealed record ScanResult(string Folder, List<string> NewFiles, List<string> PreviouslyImportedFiles);
    private sealed record HistoryDocument(string Folder, List<Snapshot> Snapshots);

    private static string DataDirectory => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HISA", "KhoVT", "BravoReconciliation");
    private static string HistoryPath => Path.Combine(DataDirectory, "history.json");

    public static string? LoadFolder()
    {
        try
        {
            if (!File.Exists(HistoryPath)) return null;
            return JsonSerializer.Deserialize<HistoryDocument>(File.ReadAllText(HistoryPath))?.Folder;
        }
        catch { return null; }
    }

    public static void SetFolder(string folder)
    {
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("Thư mục Bravo không tồn tại.");
        var history = LoadHistory();
        SaveHistory(history with { Folder = Path.GetFullPath(folder) });
    }

    public static ScanResult Scan(string folder)
    {
        if (!Directory.Exists(folder)) throw new DirectoryNotFoundException("Chưa chọn thư mục Bravo hợp lệ.");
        var imported = LoadHistory().Snapshots.Select(x => x.Sha256).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var files = Directory.EnumerateFiles(folder, "*.*", SearchOption.TopDirectoryOnly)
            .Where(x => Path.GetExtension(x).Equals(".xlsx", StringComparison.OrdinalIgnoreCase) ||
                        Path.GetExtension(x).Equals(".xlsm", StringComparison.OrdinalIgnoreCase))
            .Where(x => !Path.GetFileName(x).StartsWith("~$", StringComparison.Ordinal))
            .OrderByDescending(File.GetLastWriteTimeUtc).ToList();
        var fresh = new List<string>();
        var old = new List<string>();
        foreach (var file in files)
        {
            var hash = HashFile(file);
            if (imported.Contains(hash)) old.Add(file); else fresh.Add(file);
        }
        return new ScanResult(Path.GetFullPath(folder), fresh, old);
    }

    public static Snapshot ImportAndCompare(string filePath, InventoryState state)
    {
        if (!File.Exists(filePath)) throw new FileNotFoundException("Không tìm thấy file Bravo.", filePath);
        var fullPath = Path.GetFullPath(filePath);
        var hash = HashFile(fullPath);
        var history = LoadHistory();
        var duplicate = history.Snapshots.FirstOrDefault(x => x.Sha256.Equals(hash, StringComparison.OrdinalIgnoreCase));
        if (duplicate is not null) return duplicate;

        var sourceRows = ReadBravoRows(fullPath);
        if (sourceRows.Count == 0) throw new InvalidDataException("File Bravo không có dòng tồn kho hợp lệ.");
        var khoRows = state.Products.Where(x => x.Active)
            .SelectMany(item => item.WarehouseStocks.Select(stock => new
            {
                Item = item, Warehouse = stock.Key, Quantity = stock.Value
            }))
            .ToDictionary(x => Key(x.Item.Sku, x.Warehouse),
                x => (x.Item, x.Warehouse, x.Quantity), StringComparer.OrdinalIgnoreCase);

        var bravoRows = sourceRows.ToDictionary(x => Key(x.ItemCode, x.WarehouseCode), StringComparer.OrdinalIgnoreCase);
        var keys = khoRows.Keys.Concat(bravoRows.Keys).Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x, StringComparer.OrdinalIgnoreCase);
        var rows = new List<ComparisonRow>();
        foreach (var key in keys)
        {
            khoRows.TryGetValue(key, out var kho);
            bravoRows.TryGetValue(key, out var bravo);
            rows.Add(new ComparisonRow(
                kho?.Item?.Sku ?? bravo?.ItemCode ?? "",
                kho?.Item?.Name ?? bravo?.ItemName ?? "",
                kho?.Warehouse ?? bravo?.WarehouseCode ?? "",
                kho?.Item?.Unit ?? bravo?.Unit ?? "",
                kho?.Item is null ? null : kho.Quantity,
                bravo?.Quantity));
        }
        var snapshot = new Snapshot(Guid.NewGuid().ToString("N"), Path.GetFileName(fullPath), fullPath,
            hash, DateTime.Now, File.GetLastWriteTime(fullPath), sourceRows.Count,
            rows.Count(x => x.Status == "Khớp"), rows.Count(x => x.Status == "Chênh lệch"),
            rows.Count(x => x.Status == "Chỉ có Kho-VT"), rows.Count(x => x.Status == "Chỉ có Bravo"), rows);
        SaveHistory(history with { Snapshots = history.Snapshots.Append(snapshot).ToList() });
        return snapshot;
    }

    public static IReadOnlyList<Snapshot> GetHistory() =>
        LoadHistory().Snapshots.OrderByDescending(x => x.ImportedAtLocal).ToList();

    private static List<BravoRow> ReadBravoRows(string path)
    {
        using var workbook = new XLWorkbook(path);
        foreach (var sheet in workbook.Worksheets)
        {
            var first = sheet.FirstRowUsed()?.RowNumber() ?? 0;
            var last = sheet.LastRowUsed()?.RowNumber() ?? 0;
            if (first == 0 || last <= first) continue;
            for (var headerRow = first; headerRow <= Math.Min(last, first + 25); headerRow++)
            {
                var lastColumn = sheet.Row(headerRow).LastCellUsed()?.Address.ColumnNumber ?? 0;
                var headers = Enumerable.Range(1, lastColumn)
                    .ToDictionary(c => Normalize(sheet.Cell(headerRow, c).GetString()), c => c);
                int Find(params string[] aliases) => aliases.Select(Normalize)
                    .Select(x => headers.GetValueOrDefault(x)).FirstOrDefault(x => x > 0);
                var skuCol = Find("Mã vật tư", "Mã hàng", "Mã SKU", "SKU");
                var nameCol = Find("Tên vật tư", "Tên hàng", "Tên sản phẩm");
                var warehouseCol = Find("Mã kho", "Mã kho hàng", "Kho");
                var unitCol = Find("Đơn vị tính", "Đơn vị", "ĐVT");
                var quantityCol = Find("Số lượng tồn", "Tồn kho", "Tồn cuối", "Tồn hiện tại", "Số lượng");
                if (skuCol == 0 || warehouseCol == 0 || quantityCol == 0) continue;
                var result = new List<BravoRow>();
                var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (var row = headerRow + 1; row <= last; row++)
                {
                    var sku = sheet.Cell(row, skuCol).GetString().Trim();
                    var warehouse = sheet.Cell(row, warehouseCol).GetString().Trim();
                    if (sku.Length == 0 && warehouse.Length == 0) continue;
                    if (sku.Length == 0 || warehouse.Length == 0)
                        throw new InvalidDataException($"Trang {sheet.Name}, dòng {row}: thiếu mã vật tư hoặc mã kho.");
                    if (!TryQuantity(sheet.Cell(row, quantityCol), out var quantity))
                        throw new InvalidDataException($"Trang {sheet.Name}, dòng {row}: số lượng tồn không hợp lệ.");
                    var key = Key(sku, warehouse);
                    if (!seen.Add(key)) throw new InvalidDataException($"Mã vật tư {sku} / kho {warehouse} bị trùng tại dòng {row}.");
                    result.Add(new BravoRow(sku, nameCol > 0 ? sheet.Cell(row, nameCol).GetString().Trim() : "",
                        warehouse, unitCol > 0 ? sheet.Cell(row, unitCol).GetString().Trim() : "", quantity, row));
                }
                if (result.Count > 0) return result;
            }
        }
        throw new InvalidDataException("Không tìm thấy bảng có các cột Mã vật tư, Mã kho và Số lượng tồn. Hãy kiểm tra hàng tiêu đề Excel.");
    }

    private static bool TryQuantity(IXLCell cell, out double value)
    {
        value = 0;
        if (cell.TryGetValue<double>(out var numeric) && double.IsFinite(numeric)) { value = numeric; return true; }
        var text = cell.GetString().Trim().Replace(" ", "").Replace("\u00A0", "");
        if (text.Length == 0) return false;
        if (text.StartsWith('(') && text.EndsWith(')')) text = "-" + text[1..^1];
        var normalized = text.Contains(',') ? text.Replace(".", "").Replace(',', '.') : text;
        return double.TryParse(normalized, System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    }

    private static string Normalize(string value)
    {
        var plain = new string(value.Trim().ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray())
            .Replace('đ', 'd');
        return string.Join(" ", plain.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
    private static string Key(string sku, string warehouse) => sku.Trim() + "\u001f" + warehouse.Trim();
    private static string HashFile(string path)
    {
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
    private static HistoryDocument LoadHistory()
    {
        Directory.CreateDirectory(DataDirectory);
        if (!File.Exists(HistoryPath)) return new HistoryDocument("", []);
        try { return JsonSerializer.Deserialize<HistoryDocument>(File.ReadAllText(HistoryPath)) ?? new HistoryDocument("", []); }
        catch (JsonException ex) { throw new InvalidDataException("Tệp lịch sử Bravo bị lỗi; dữ liệu gốc được giữ nguyên.", ex); }
    }
    private static void SaveHistory(HistoryDocument history)
    {
        Directory.CreateDirectory(DataDirectory);
        var temp = HistoryPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(history, new JsonSerializerOptions { WriteIndented = true }));
        if (File.Exists(HistoryPath)) File.Replace(temp, HistoryPath, null); else File.Move(temp, HistoryPath);
    }
}