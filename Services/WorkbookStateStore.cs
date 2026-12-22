using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace HisaWarehouse.Services;

/// <summary>
/// Stores the complete HISA application state inside a very-hidden worksheet
/// in the selected kho.xlsx workbook. The workbook remains the only active
/// business-data file; no JSON sidecar or WebView localStorage is used.
/// </summary>
public static class WorkbookStateStore
{
    private const string StateSheetName = "_HISA_STATE";
    private const string StateMarker = "HISA-WORKBOOK-STATE-V1";
    private const int ChunkLength = 30000;
    private static readonly XNamespace M = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace C = "http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false
    };
    private static readonly SemaphoreSlim Gate = new(1, 1);

    public sealed record Snapshot(InventoryState State, string WorkbookHash, bool Created);

    public static Snapshot? Read(string workbookPath)
    {
        var path = Path.GetFullPath(workbookPath);
        using var stream = ExcelReadSnapshot.Capture(path);
        using var zip = new ZipArchive(stream, ZipArchiveMode.Read);
        var sheet = ResolveStateSheet(zip);
        if (sheet is null) return null;
        var document = LoadXml(zip, sheet);
        var rows = document.Descendants(M + "sheetData").Single().Elements(M + "row")
            .OrderBy(row => (int?)row.Attribute("r") ?? 0).ToList();
        if (rows.Count == 0 || ReadCell(rows[0], "A1") != StateMarker)
            throw new InvalidDataException("Sheet dữ liệu HISA trong kho.xlsx không đúng định dạng.");
        var json = string.Concat(rows.Skip(1).Select(row =>
            ReadCell(row, "A" + (int?)row.Attribute("r"))));
        var state = JsonSerializer.Deserialize<InventoryState>(json, JsonOptions)
            ?? throw new InvalidDataException("Không thể đọc dữ liệu HISA trong kho.xlsx.");
        Normalize(state);
        return new Snapshot(state, ComputeFingerprint(zip), false);
    }

    public static async Task<Snapshot> LoadOrCreateAsync(string workbookPath,
        InventoryState? legacyState = null, CancellationToken cancellationToken = default)
    {
        var existing = Read(workbookPath);
        if (existing is not null) return existing;
        var state = legacyState ?? CreateFromWorkbook(workbookPath);
        await SaveAsync(workbookPath, state, null, cancellationToken);
        var saved = Read(workbookPath) ?? throw new InvalidDataException("Không xác minh được dữ liệu vừa ghi vào kho.xlsx.");
        return saved with { Created = true };
    }

    public static async Task<string> SaveAsync(string workbookPath, InventoryState state,
        string? expectedWorkbookHash, CancellationToken cancellationToken = default)
    {
        await Gate.WaitAsync(cancellationToken);
        try
        {
            var path = Path.GetFullPath(workbookPath);
            var inspection = WorkbookWriteSafety.Inspect(path);
            if (!inspection.CanAttemptWrite) throw new IOException(inspection.Message);
            Normalize(state);
            var json = JsonSerializer.Serialize(state, JsonOptions);
            var staged = Path.Combine(Path.GetDirectoryName(path)!,
                "." + Path.GetFileName(path) + ".HISA-" + Guid.NewGuid().ToString("N") + ".tmp");
            var backup = path + ".HISA-backup-" + DateTime.UtcNow.ToString("yyyyMMddHHmmssfff") + ".bak";
            try
            {
                byte[] originalHash;
                using (var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
                {
                    originalHash = SHA256.HashData(source);
                    source.Position = 0;
                    using var originalZip = new ZipArchive(source, ZipArchiveMode.Read, true);
                    var fingerprint = ComputeFingerprint(originalZip);
                    if (expectedWorkbookHash is not null &&
                        !fingerprint.Equals(expectedWorkbookHash, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("kho.xlsx đã thay đổi kể từ lần đọc gần nhất. Hãy đồng bộ lại trước khi lưu.");
                    var parts = PrepareParts(originalZip, json);
                    using (var output = new FileStream(staged, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        using (var resultZip = new ZipArchive(output, ZipArchiveMode.Create, true))
                        {
                            foreach (var entry in originalZip.Entries)
                            {
                                if (parts.Remove(entry.FullName, out var replacement))
                                {
                                    WriteEntry(resultZip, entry, replacement);
                                }
                                else
                                {
                                    var copy = resultZip.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                                    copy.LastWriteTime = entry.LastWriteTime;
                                    copy.ExternalAttributes = entry.ExternalAttributes;
                                    using var target = copy.Open();
                                    using var input = entry.Open();
                                    input.CopyTo(target);
                                }
                            }
                            foreach (var part in parts)
                            {
                                var entry = resultZip.CreateEntry(part.Key, CompressionLevel.Optimal);
                                using var target = entry.Open();
                                part.Value.Save(target, SaveOptions.DisableFormatting);
                            }
                        }
                        output.Flush(true);
                    }
                }

                // Verify the staged state and byte-preservation of every original
                // business/resource part outside the HISA state and OOXML indexes.
                using (var originalCheck = ZipFile.OpenRead(path))
                using (var verify = ZipFile.OpenRead(staged))
                {
                    var saved = ResolveStateSheet(verify)
                        ?? throw new InvalidDataException("Thiếu sheet dữ liệu HISA sau khi ghi.");
                    var savedJson = ReadStateJson(LoadXml(verify, saved));
                    if (!string.Equals(savedJson, json, StringComparison.Ordinal))
                        throw new InvalidDataException("Kiểm tra đọc lại dữ liệu HISA không khớp.");
                    var mutable = new HashSet<string>(StringComparer.Ordinal)
                    {
                        "xl/workbook.xml", "xl/_rels/workbook.xml.rels", "[Content_Types].xml"
                    };
                    var originalStatePart = ResolveStateSheet(originalCheck);
                    if (originalStatePart is not null) mutable.Add(originalStatePart);
                    foreach (var entry in originalCheck.Entries.Where(x => !mutable.Contains(x.FullName)))
                    {
                        var counterpart = verify.GetEntry(entry.FullName)
                            ?? throw new InvalidDataException("Workbook tạm thiếu thành phần " + entry.FullName);
                        using var before = entry.Open();
                        using var after = counterpart.Open();
                        if (!SHA256.HashData(before).SequenceEqual(SHA256.HashData(after)))
                            throw new InvalidDataException("Workbook tạm đã thay đổi thành phần ngoài phạm vi: " + entry.FullName);
                    }
                }

                using (var finalSource = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
                    if (!SHA256.HashData(finalSource).SequenceEqual(originalHash))
                        throw new IOException("kho.xlsx bị thay đổi trong khi chuẩn bị ghi. Đã hủy để tránh mất dữ liệu.");
                File.Replace(staged, path, backup, ignoreMetadataErrors: false);
                PruneBackups(path, keep: 10);
                return ComputeFingerprint(path);
            }
            finally
            {
                if (File.Exists(staged)) File.Delete(staged);
            }
        }
        finally { Gate.Release(); }
    }

    private static void PruneBackups(string workbookPath, int keep)
    {
        var directory = Path.GetDirectoryName(workbookPath)!;
        var prefix = Path.GetFileName(workbookPath) + ".HISA-backup-";
        foreach (var old in Directory.EnumerateFiles(directory, prefix + "*.bak")
                     .OrderByDescending(File.GetLastWriteTimeUtc).Skip(keep))
        {
            try { File.Delete(old); }
            catch (IOException) { /* A retained backup may be open; leave it untouched. */ }
            catch (UnauthorizedAccessException) { }
        }
    }

    private static InventoryState CreateFromWorkbook(string path)
    {
        var stocks = PrimaryWorkbookReader.ReadStocks(path);
        var state = new InventoryState
        {
            SourceFile = Path.GetFileName(path),
            PrimaryExcelPath = Path.GetFullPath(path),
            Warehouses = ["Kho tổng"],
            SelectedWarehouses = ["Kho tổng"]
        };
        foreach (var stock in stocks.Values.OrderBy(item => item.Sku, StringComparer.OrdinalIgnoreCase))
        {
            var item = new InventoryItem
            {
                Sku = stock.Sku,
                Barcode = stock.Sku,
                Name = stock.Name,
                Unit = string.IsNullOrWhiteSpace(stock.Unit) ? "Cái" : stock.Unit,
                MinStock = stock.Minimum,
                MinStockDefined = stock.Minimum > 0,
                Department = stock.Department,
                SourceRow = stock.Row,
                SourceCurrentStock = stock.Current,
                SourceOpeningStock = stock.Opening
            };
            item.WarehouseStocks["Kho tổng"] = stock.Current;
            state.Products.Add(item);
            if (!string.IsNullOrWhiteSpace(item.Unit) && !state.Units.Contains(item.Unit, StringComparer.OrdinalIgnoreCase))
                state.Units.Add(item.Unit);
        }
        state.SourceAudit.CatalogCount = stocks.Count;
        var profile = PrimaryWorkbookInspector.Inspect(path);
        state.SourceAudit.HistoryRowsWithMissingQuantity = profile.MissingTransactionQuantities;
        state.SourceAudit.HistoryRowsWithMissingType = profile.IncompleteTransactions;
        state.SourceAudit.ExternalWorkbookLinks = profile.ExternalLinkParts;
        state.SourceAudit.FormulaCount = profile.MinimumFormulaCells + profile.QuantityFormulaCells;
        foreach (var tx in PrimaryWorkbookReader.ReadTransactions(path))
        {
            state.Transactions.Add(new InventoryTransaction
            {
                Date = tx.Date is DateTime date ? DateOnly.FromDateTime(date) : null,
                Type = tx.Type,
                Sku = tx.Sku,
                Quantity = tx.Quantity,
                SourceRow = tx.Row,
                Partner = tx.Partner,
                Note = tx.Note,
                Legacy = true,
                AffectsStock = false
            });
        }
        state.SourceAudit.TypedTransactionCount = state.Transactions.Count;
        return state;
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
        if (state.Warehouses.Count == 0) state.Warehouses.Add("Kho tổng");
        if (state.SelectedWarehouses.Count == 0) state.SelectedWarehouses = [.. state.Warehouses];
        foreach (var item in state.Products)
        {
            item.WarehouseStocks ??= new Dictionary<string, double>(StringComparer.Ordinal);
            foreach (var warehouse in state.Warehouses) item.WarehouseStocks.TryAdd(warehouse, 0);
            if (string.IsNullOrWhiteSpace(item.Barcode)) item.Barcode = item.Sku;
        }
        static List<string> Merge(IEnumerable<string> existing, IEnumerable<string?> discovered) =>
            existing.Concat(discovered).Where(value => !string.IsNullOrWhiteSpace(value))
                .Select(value => value!.Trim()).Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(value => value, StringComparer.CurrentCultureIgnoreCase).ToList();
        state.Categories = Merge(state.Categories, state.Products.Select(item => item.Category));
        state.Units = Merge(state.Units, state.Products.Select(item => item.Unit));
        state.Departments = Merge(state.Departments, state.Products.Select(item => item.Department));
        state.Recipients = Merge(state.Recipients, state.Transactions.Select(item => item.Partner));
        PrintTemplateService.EnsureDefaults(state);
        state.AppVersion = Math.Max(state.AppVersion, 3);
    }

    private static Dictionary<string, XDocument> PrepareParts(ZipArchive zip, string json)
    {
        var workbook = LoadXml(zip, "xl/workbook.xml");
        var rels = LoadXml(zip, "xl/_rels/workbook.xml.rels");
        var types = LoadXml(zip, "[Content_Types].xml");
        var existing = ResolveStateSheet(zip);
        string sheetPath;
        if (existing is not null)
        {
            sheetPath = existing;
            var sheet = workbook.Descendants(M + "sheet")
                .Single(x => (string?)x.Attribute("name") == StateSheetName);
            sheet.SetAttributeValue("state", "veryHidden");
        }
        else
        {
            var ids = workbook.Descendants(M + "sheet")
                .Select(x => (int?)x.Attribute("sheetId") ?? 0).ToList();
            var sheetId = ids.DefaultIfEmpty(0).Max() + 1;
            var relationshipIds = rels.Descendants(P + "Relationship")
                .Select(x => (string?)x.Attribute("Id") ?? "").ToHashSet(StringComparer.Ordinal);
            var n = 1;
            string relId;
            do { relId = "rIdHisaState" + n++; } while (relationshipIds.Contains(relId));
            var sheetNumbers = rels.Descendants(P + "Relationship")
                .Select(x => (string?)x.Attribute("Target") ?? "")
                .Select(x => System.Text.RegularExpressions.Regex.Match(x, @"sheet(\d+)\.xml$"))
                .Where(m => m.Success).Select(m => int.Parse(m.Groups[1].Value)).ToList();
            var sheetNumber = sheetNumbers.DefaultIfEmpty(0).Max() + 1;
            sheetPath = "xl/worksheets/sheet" + sheetNumber + ".xml";
            var sheets = workbook.Root?.Element(M + "sheets")
                ?? throw new InvalidDataException("Workbook thiếu danh sách sheet.");
            sheets.Add(new XElement(M + "sheet", new XAttribute("name", StateSheetName),
                new XAttribute("sheetId", sheetId), new XAttribute("state", "veryHidden"),
                new XAttribute(R + "id", relId)));
            rels.Root!.Add(new XElement(P + "Relationship",
                new XAttribute("Id", relId),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"),
                new XAttribute("Target", "worksheets/sheet" + sheetNumber + ".xml")));
            var overrideName = "/" + sheetPath;
            if (!types.Descendants(C + "Override").Any(x => (string?)x.Attribute("PartName") == overrideName))
                types.Root!.Add(new XElement(C + "Override", new XAttribute("PartName", overrideName),
                    new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")));
        }

        var document = BuildStateSheet(json);
        var parts = new Dictionary<string, XDocument>(StringComparer.Ordinal)
        {
            ["xl/workbook.xml"] = workbook,
            ["xl/_rels/workbook.xml.rels"] = rels,
            ["[Content_Types].xml"] = types,
            [sheetPath] = document
        };
        return parts;
    }

    private static XDocument BuildStateSheet(string json)
    {
        var sheetData = new XElement(M + "sheetData");
        var markerRow = new XElement(M + "row", new XAttribute("r", 1));
        markerRow.Add(InlineCell("A1", StateMarker));
        sheetData.Add(markerRow);
        var rowNumber = 2;
        for (var offset = 0; offset < json.Length; offset += ChunkLength)
        {
            var chunk = json.Substring(offset, Math.Min(ChunkLength, json.Length - offset));
            var row = new XElement(M + "row", new XAttribute("r", rowNumber));
            row.Add(InlineCell("A" + rowNumber, chunk));
            sheetData.Add(row);
            rowNumber++;
        }
        return new XDocument(new XElement(M + "worksheet", new XElement(M + "sheetViews",
            new XElement(M + "sheetView", new XAttribute("workbookViewId", 0))),
            sheetData, new XElement(M + "pageMargins", new XAttribute("left", 0.7),
                new XAttribute("right", 0.7), new XAttribute("top", 0.75),
                new XAttribute("bottom", 0.75), new XAttribute("header", 0.3),
                new XAttribute("footer", 0.3))));
    }

    private static XElement InlineCell(string address, string value) =>
        new(M + "c", new XAttribute("r", address), new XAttribute("t", "inlineStr"),
            new XElement(M + "is", new XElement(M + "t",
                new XAttribute(XNamespace.Xml + "space", "preserve"), value)));

    private static string? ResolveStateSheet(ZipArchive zip)
    {
        var workbook = LoadXml(zip, "xl/workbook.xml");
        var sheet = workbook.Descendants(M + "sheet")
            .SingleOrDefault(x => (string?)x.Attribute("name") == StateSheetName);
        if (sheet is null) return null;
        var id = (string?)sheet.Attribute(R + "id")
            ?? throw new InvalidDataException("Sheet dữ liệu HISA thiếu relationship.");
        var rels = LoadXml(zip, "xl/_rels/workbook.xml.rels");
        var rel = rels.Descendants(P + "Relationship")
            .SingleOrDefault(x => (string?)x.Attribute("Id") == id)
            ?? throw new InvalidDataException("Không tìm thấy relationship của sheet dữ liệu HISA.");
        var target = (string?)rel.Attribute("Target") ?? "";
        var path = new System.Uri(new System.Uri("https://internal/xl/workbook.xml"), target)
            .AbsolutePath.TrimStart('/');
        if (!path.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase) ||
            zip.GetEntry(path) is null)
            throw new InvalidDataException("Đường dẫn sheet dữ liệu HISA không hợp lệ.");
        return path;
    }

    private static string ReadStateJson(XDocument document)
    {
        var rows = document.Descendants(M + "sheetData").Single().Elements(M + "row")
            .OrderBy(row => (int?)row.Attribute("r") ?? 0).ToList();
        if (rows.Count == 0 || ReadCell(rows[0], "A1") != StateMarker)
            throw new InvalidDataException("Dấu nhận diện dữ liệu HISA không hợp lệ.");
        return string.Concat(rows.Skip(1).Select(row =>
            ReadCell(row, "A" + (int?)row.Attribute("r"))));
    }

    private static string? ReadCell(XElement row, string? address)
    {
        if (address is null) return null;
        var cell = row.Elements(M + "c").FirstOrDefault(x => (string?)x.Attribute("r") == address);
        return string.Concat(cell?.Descendants(M + "t").Select(x => x.Value) ?? []);
    }

    private static XDocument LoadXml(ZipArchive zip, string name)
    {
        using var stream = (zip.GetEntry(name) ?? throw new InvalidDataException("Thiếu thành phần Excel: " + name)).Open();
        return XDocument.Load(stream, LoadOptions.PreserveWhitespace);
    }

    private static void WriteEntry(ZipArchive zip, ZipArchiveEntry original, XDocument document)
    {
        var entry = zip.CreateEntry(original.FullName, CompressionLevel.Optimal);
        entry.LastWriteTime = original.LastWriteTime;
        entry.ExternalAttributes = original.ExternalAttributes;
        using var target = entry.Open();
        document.Save(target, SaveOptions.DisableFormatting);
    }

    public static string ComputeFingerprint(string path) => WorkbookFingerprint.Compute(path);

    public static string ComputeFingerprint(ZipArchive zip) => WorkbookFingerprint.Compute(zip);

}
