using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HisaWarehouse.Services;

/// <summary>
/// Safe, repeatable workbook-to-Supabase migration. Preview never writes business
/// rows. Import preserves source IDs and uses PostgREST upsert semantics.
/// </summary>
public sealed class WorkbookSupabaseMigrator
{
    private readonly SupabaseWarehouseClient _client;
    private const int BatchSize = 100;

    public WorkbookSupabaseMigrator(SupabaseWarehouseClient client) => _client = client;

    public sealed record MigrationPreview(
        string SourceFile, string Sha256, long ByteLength, int Items, int Balances,
        int Transactions, int PendingMovements, int MaterialRequests, IReadOnlyList<string> Errors);

    public sealed record MigrationResult(string Sha256, IReadOnlyDictionary<string, int> Imported,
        IReadOnlyDictionary<string, int> ReadBack, bool CountsMatch);

    public static async Task<(string BackupPath, string Sha256, long Length)> CreateImmutableBackupAsync(
        string workbookPath, string backupDirectory, CancellationToken cancellationToken = default)
    {
        var source = Path.GetFullPath(workbookPath);
        if (!File.Exists(source)) throw new FileNotFoundException("Không tìm thấy workbook nguồn.", source);
        Directory.CreateDirectory(backupDirectory);
        var info = new FileInfo(source);
        var destination = Path.Combine(backupDirectory,
            Path.GetFileNameWithoutExtension(source) + "." +
            DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffZ") + "." + Guid.NewGuid().ToString("N") + ".xlsx");
        await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read,
                         81920, FileOptions.Asynchronous | FileOptions.SequentialScan))
        await using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                         81920, FileOptions.Asynchronous | FileOptions.WriteThrough))
        {
            await input.CopyToAsync(output, cancellationToken);
            await output.FlushAsync(cancellationToken);
        }
        await using var backup = File.OpenRead(destination);
        var hash = Convert.ToHexString(await SHA256.HashDataAsync(backup, cancellationToken));
        if (new FileInfo(destination).Length != info.Length)
            throw new IOException("Bản backup không có cùng kích thước với workbook nguồn.");
        return (destination, hash, info.Length);
    }

    public static MigrationPreview Preview(string workbookPath, InventoryState state)
    {
        var path = Path.GetFullPath(workbookPath);
        if (!File.Exists(path)) throw new FileNotFoundException("Không tìm thấy workbook nguồn.", path);
        var errors = new List<string>();
        var persisted = WorkbookStateStore.Read(path);
        if (persisted is null)
            errors.Add("Workbook chưa có snapshot HISA đã lưu.");
        else
        {
            var persistedJson = JsonSerializer.Serialize(persisted.State);
            var suppliedJson = JsonSerializer.Serialize(state);
            if (!string.Equals(persistedJson, suppliedJson, StringComparison.Ordinal))
                errors.Add("Dữ liệu trong bộ nhớ chưa khớp snapshot đã lưu trên workbook. Hãy lưu/đồng bộ trước khi preview.");
        }
        var duplicateIds = state.Products.GroupBy(x => x.Id, StringComparer.Ordinal).Where(x => x.Count() > 1);
        errors.AddRange(duplicateIds.Select(x => $"Trùng ID vật tư: {x.Key}"));
        var duplicateSkus = state.Products.GroupBy(x => x.Sku.Trim(), StringComparer.OrdinalIgnoreCase).Where(x => x.Count() > 1);
        errors.AddRange(duplicateSkus.Select(x => $"Trùng SKU: {x.Key}"));
        if (state.Products.Any(x => string.IsNullOrWhiteSpace(x.Id) || string.IsNullOrWhiteSpace(x.Sku) || string.IsNullOrWhiteSpace(x.Name)))
            errors.Add("Có vật tư thiếu ID, SKU hoặc tên.");
        if (state.Products.Any(x => x.WarehouseStocks.Any(s => !double.IsFinite(s.Value))))
            errors.Add("Có số dư kho không hữu hạn.");
        if (state.Transactions.Any(x => string.IsNullOrWhiteSpace(x.Id) || string.IsNullOrWhiteSpace(x.Sku)))
            errors.Add("Có giao dịch thiếu ID hoặc SKU.");
        var duplicateTransactionIds = state.Transactions.GroupBy(x => x.Id, StringComparer.Ordinal).Where(x => x.Count() > 1);
        errors.AddRange(duplicateTransactionIds.Select(x => $"Trùng ID giao dịch: {x.Key}"));
        var duplicatePendingIds = state.PendingMovements.GroupBy(x => x.Id, StringComparer.Ordinal).Where(x => x.Count() > 1);
        errors.AddRange(duplicatePendingIds.Select(x => $"Trùng ID phiếu chờ: {x.Key}"));
        var duplicateRequestIds = state.MaterialRequests.GroupBy(x => x.Id, StringComparer.Ordinal).Where(x => x.Count() > 1);
        errors.AddRange(duplicateRequestIds.Select(x => $"Trùng ID phiếu yêu cầu: {x.Key}"));
        if (state.Products.Any(x => !double.IsFinite(x.MinStock) ||
            (x.SourceCurrentStock.HasValue && !double.IsFinite(x.SourceCurrentStock.Value)) ||
            (x.SourceOpeningStock.HasValue && !double.IsFinite(x.SourceOpeningStock.Value))))
            errors.Add("Có định mức hoặc số dư nguồn không hữu hạn.");
        if (state.Transactions.Any(x => x.Quantity.HasValue && !double.IsFinite(x.Quantity.Value) ||
            x.SourceBefore.HasValue && !double.IsFinite(x.SourceBefore.Value) ||
            x.SourceAfter.HasValue && !double.IsFinite(x.SourceAfter.Value)))
            errors.Add("Có số lượng giao dịch hoặc số dư nguồn không hữu hạn.");
        if (state.PendingMovements.Any(x => x.Lines.Any(line =>
            !double.IsFinite(line.Quantity) || line.Quantity <= 0)))
            errors.Add("Có phiếu chờ chứa số lượng dòng không hợp lệ.");
        if (state.MaterialRequests.Any(x => x.Lines.Any(line =>
            !double.IsFinite(line.Quantity) || line.Quantity <= 0)))
            errors.Add("Có phiếu yêu cầu chứa số lượng dòng không hợp lệ.");
        var balances = state.Products.Sum(x => x.WarehouseStocks.Count);
        var bytes = File.ReadAllBytes(path);
        return new MigrationPreview(Path.GetFileName(path), Convert.ToHexString(SHA256.HashData(bytes)),
            bytes.LongLength, state.Products.Count, balances, state.Transactions.Count,
            state.PendingMovements.Count, state.MaterialRequests.Count, errors);
    }

    public async Task<MigrationResult> ImportAsync(string workbookPath, InventoryState state,
        MigrationPreview approvedPreview, CancellationToken cancellationToken = default)
    {
        var current = Preview(workbookPath, state);
        if (current.Errors.Count != 0) throw new InvalidDataException(string.Join(Environment.NewLine, current.Errors));
        if (current.Sha256 != approvedPreview.Sha256 || current.ByteLength != approvedPreview.ByteLength)
            throw new IOException("Workbook đã thay đổi sau preview. Hãy tạo preview mới; không tiếp tục import.");

        var membership = await _client.GetMembershipAsync(cancellationToken);
        var role = membership?["role"]?.GetValue<string>() ?? "";
        if (membership?["active"]?.GetValue<bool>() != true || role is not ("owner" or "manager"))
            throw new UnauthorizedAccessException("Chỉ owner/manager Kho-VT được phép chạy migration.");

        var runId = new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(current.Sha256)).AsSpan(0, 16)).ToString();
        var existingRuns = await _client.SelectAsync("warehouse_migration_runs",
            "select=id,status&source_fingerprint=eq." + Uri.EscapeDataString(current.Sha256) + "&limit=1",
            cancellationToken);
        if (existingRuns.Count == 0)
        {
            foreach (var table in new[] { "inventory_items", "stock_balances", "inventory_transactions",
                         "pending_movements", "material_requests", "warehouse_settings" })
            {
                var existingRows = await _client.SelectAsync(table, "select=*&limit=1", cancellationToken);
                if (existingRows.Count != 0)
                    throw new InvalidOperationException(
                        $"Bảng {table} đã có dữ liệu. Từ chối import để tránh ghi đè; chỉ tiếp tục với migration run cùng fingerprint đã được ghi nhận.");
            }
            var startAudit = new JsonArray
            {
                new JsonObject
                {
                    ["id"] = runId,
                    ["source_fingerprint"] = current.Sha256,
                    ["source_file_name"] = current.SourceFile,
                    ["source_byte_length"] = current.ByteLength,
                    ["status"] = "importing",
                    ["counts"] = JsonSerializer.SerializeToNode(new
                    {
                        current.Items, current.Balances, current.Transactions,
                        current.PendingMovements, current.MaterialRequests
                    })
                }
            };
            await _client.UpsertAsync("warehouse_migration_runs", startAudit, "id", cancellationToken);
        }
        else
        {
            var status = existingRuns[0]?["status"]?.GetValue<string>();
            if (status == "verified")
                throw new InvalidOperationException("Fingerprint này đã được import và xác minh thành công. Từ chối chạy lại để tránh ghi đè dữ liệu PostgreSQL đã phát sinh sau migration.");
            if (status != "importing")
                throw new InvalidOperationException("Migration run cùng fingerprint đang ở trạng thái không thể tiếp tục: " + status);
        }

        var backup = await CreateImmutableBackupAsync(workbookPath,
            Path.Combine(Path.GetDirectoryName(Path.GetFullPath(workbookPath))!, "Supabase-Migration-Backups"),
            cancellationToken);
        if (!string.Equals(backup.Sha256, current.Sha256, StringComparison.Ordinal))
            throw new IOException("SHA-256 backup không trùng preview. Đã dừng trước khi ghi lên Supabase.");

        var payload = BuildPayload(state);
        var imported = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var table in payload)
        {
            var rows = (JsonArray)table.Value;
            for (var offset = 0; offset < rows.Count; offset += BatchSize)
            {
                var batch = new JsonArray(rows.Skip(offset).Take(BatchSize).Select(x => x?.DeepClone()).ToArray());
                await _client.UpsertAsync(table.Key, batch, table.Key switch
                {
                    "stock_balances" => "item_id,warehouse",
                    "warehouse_settings" => "setting_key",
                    _ => "id"
                }, cancellationToken);
            }
            imported[table.Key] = rows.Count;
        }

        var readBack = new Dictionary<string, int>(StringComparer.Ordinal);
        var actualItems = await _client.SelectAllAsync("inventory_items", "id,sku", "id.asc", cancellationToken: cancellationToken);
        var actualBalances = await _client.SelectAllAsync("stock_balances", "item_id,warehouse,quantity", "item_id.asc,warehouse.asc", cancellationToken: cancellationToken);
        var actualTransactions = await _client.SelectAllAsync("inventory_transactions", "id", "id.asc", cancellationToken: cancellationToken);
        var actualPending = await _client.SelectAllAsync("pending_movements", "id", "id.asc", cancellationToken: cancellationToken);
        var actualRequests = await _client.SelectAllAsync("material_requests", "id", "id.asc", cancellationToken: cancellationToken);
        var actualSettings = await _client.SelectAllAsync("warehouse_settings", "setting_key", "setting_key.asc", cancellationToken: cancellationToken);
        readBack["inventory_items"] = actualItems.Count;
        readBack["stock_balances"] = actualBalances.Count;
        readBack["inventory_transactions"] = actualTransactions.Count;
        readBack["pending_movements"] = actualPending.Count;
        readBack["material_requests"] = actualRequests.Count;
        readBack["warehouse_settings"] = actualSettings.Count;

        static HashSet<string> Keys(JsonArray rows, string key) =>
            rows.Select(x => x?[key]?.GetValue<string>() ?? "").ToHashSet(StringComparer.Ordinal);
        static HashSet<string> BalanceKeys(JsonArray rows) =>
            rows.Select(x => (x?["item_id"]?.GetValue<string>() ?? "") + "\\u001F" +
                             (x?["warehouse"]?.GetValue<string>() ?? "")).ToHashSet(StringComparer.Ordinal);

        var expectedSkus = state.Products.ToDictionary(x => x.Id, x => x.Sku, StringComparer.Ordinal);
        var actualSkus = actualItems.ToDictionary(
            x => x?["id"]?.GetValue<string>() ?? "",
            x => x?["sku"]?.GetValue<string>() ?? "", StringComparer.Ordinal);
        var expectedBalances = state.Products.SelectMany(x => x.WarehouseStocks.Select(w =>
            new { Key = x.Id + "\\0" + w.Key, Quantity = w.Value }))
            .ToDictionary(x => x.Key, x => x.Quantity, StringComparer.Ordinal);
        var actualQuantities = actualBalances.ToDictionary(
            x => (x?["item_id"]?.GetValue<string>() ?? "") + "\\0" +
                 (x?["warehouse"]?.GetValue<string>() ?? ""),
            x => x?["quantity"]?.GetValue<double>() ?? double.NaN, StringComparer.Ordinal);
        var exact = Keys(actualItems, "id").SetEquals(state.Products.Select(x => x.Id)) &&
            expectedSkus.Count == actualSkus.Count && expectedSkus.All(x => actualSkus.TryGetValue(x.Key, out var sku) &&
                string.Equals(x.Value, sku, StringComparison.Ordinal)) &&
            expectedBalances.Count == actualQuantities.Count && expectedBalances.All(x =>
                actualQuantities.TryGetValue(x.Key, out var quantity) &&
                Math.Abs(x.Value - quantity) <= 0.0000001d) &&
            BalanceKeys(actualBalances).SetEquals(expectedBalances.Keys) &&
            Keys(actualTransactions, "id").SetEquals(state.Transactions.Select(x => x.Id)) &&
            Keys(actualPending, "id").SetEquals(state.PendingMovements.Select(x => x.Id)) &&
            Keys(actualRequests, "id").SetEquals(state.MaterialRequests.Select(x => x.Id)) &&
            Keys(actualSettings, "setting_key").SetEquals(["application_state"]);
        if (!exact)
            throw new InvalidDataException("Read-back IDs/SKU keys không khớp nguồn. Giữ nguyên workbook; không cutover.");

        var audit = new JsonArray
        {
            new JsonObject
            {
                ["id"] = runId,
                ["source_fingerprint"] = current.Sha256,
                ["source_file_name"] = current.SourceFile,
                ["source_byte_length"] = current.ByteLength,
                ["status"] = "verified",
                ["counts"] = JsonSerializer.SerializeToNode(imported),
                ["reconciliation"] = JsonSerializer.SerializeToNode(new { exactKeys = true, readBack })
            }
        };
        await _client.UpsertAsync("warehouse_migration_runs", audit, "id", cancellationToken);
        return new MigrationResult(current.Sha256, imported, readBack, true);
    }

    private static Dictionary<string, JsonArray> BuildPayload(InventoryState state)
    {
        var result = new Dictionary<string, JsonArray>(StringComparer.Ordinal);
        var items = new JsonArray();
        var balances = new JsonArray();
        foreach (var item in state.Products)
        {
            items.Add(new JsonObject
            {
                ["id"] = item.Id, ["sku"] = item.Sku, ["barcode"] = item.Barcode, ["name"] = item.Name,
                ["category"] = item.Category, ["unit"] = item.Unit, ["department"] = item.Department,
                ["min_stock"] = item.MinStock, ["min_stock_defined"] = item.MinStockDefined,
                ["active"] = item.Active, ["legacy"] = item.Legacy, ["image_data_url"] = item.ImageDataUrl,
                ["source_row"] = item.SourceRow, ["source_current_stock"] = item.SourceCurrentStock,
                ["source_opening_stock"] = item.SourceOpeningStock, ["source_status"] = item.SourceStatus
            });
            foreach (var stock in item.WarehouseStocks)
                balances.Add(new JsonObject { ["item_id"] = item.Id, ["warehouse"] = stock.Key, ["quantity"] = stock.Value });
        }
        result["inventory_items"] = items;
        result["stock_balances"] = balances;

        var transactions = new JsonArray();
        foreach (var tx in state.Transactions)
            transactions.Add(new JsonObject
            {
                ["id"] = tx.Id, ["doc_no"] = tx.DocNo, ["reference_no"] = tx.ReferenceNo,
                ["transaction_date"] = tx.Date?.ToString("yyyy-MM-dd"), ["transaction_type"] = tx.Type,
                ["sku"] = tx.Sku, ["item_name"] = tx.ItemName, ["category"] = tx.Category, ["unit"] = tx.Unit,
                ["quantity"] = tx.Quantity, ["warehouse"] = tx.Warehouse, ["from_warehouse"] = tx.FromWarehouse,
                ["to_warehouse"] = tx.ToWarehouse, ["partner"] = tx.Partner, ["operator"] = tx.Operator,
                ["note"] = tx.Note, ["source_alert"] = tx.SourceAlert, ["source_before"] = tx.SourceBefore,
                ["source_after"] = tx.SourceAfter, ["source_row"] = tx.SourceRow, ["legacy"] = tx.Legacy,
                ["affects_stock"] = tx.AffectsStock, ["quality_flag"] = tx.QualityFlag
            });
        result["inventory_transactions"] = transactions;

        var pending = new JsonArray();
        foreach (var p in state.PendingMovements)
            pending.Add(new JsonObject
            {
                ["id"] = p.Id, ["doc_no"] = p.DocNo, ["reference_no"] = p.ReferenceNo,
                ["movement_date"] = p.Date.ToString("yyyy-MM-dd"), ["movement_type"] = p.Type,
                ["warehouse"] = p.Warehouse, ["to_warehouse"] = p.ToWarehouse, ["partner"] = p.Partner,
                ["operator"] = p.Operator, ["note"] = p.Note, ["status"] = p.Status,
                ["created_at"] = p.CreatedAt.ToUniversalTime().ToString("O"),
                ["lines"] = JsonSerializer.SerializeToNode(p.Lines)
            });
        result["pending_movements"] = pending;

        var requests = new JsonArray();
        foreach (var r in state.MaterialRequests)
            requests.Add(new JsonObject
            {
                ["id"] = r.Id, ["doc_no"] = r.DocNo, ["request_type"] = r.Type,
                ["request_date"] = r.Date.ToString("yyyy-MM-dd"), ["needed_by"] = r.NeededBy?.ToString("yyyy-MM-dd"),
                ["department"] = r.Department, ["warehouse"] = r.Warehouse, ["requester"] = r.Requester,
                ["recipient"] = r.Recipient, ["note"] = r.Note, ["status"] = r.Status,
                ["lines"] = JsonSerializer.SerializeToNode(r.Lines)
            });
        result["material_requests"] = requests;

        var settings = new JsonArray
        {
            new JsonObject
            {
                ["setting_key"] = "application_state",
                ["setting_value"] = JsonSerializer.SerializeToNode(new
                {
                    state.Warehouses, state.Categories, state.Units, state.Departments, state.Recipients,
                    state.SelectedWarehouses, state.PrintTemplates, state.PrintTemplatesConfigured,
                    state.SourceAudit, state.SourceFile, state.SourceLastModified, state.SourceImportedOn
                })
            }
        };
        result["warehouse_settings"] = settings;
        return result;
    }
}
