using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using HisaWarehouse;
using HisaWarehouse.Services;

XNamespace m = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
XNamespace r = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
XNamespace pr = "http://schemas.openxmlformats.org/package/2006/relationships";
XNamespace ct = "http://schemas.openxmlformats.org/package/2006/content-types";
var folder = Path.Combine(Path.GetTempPath(), "hisa-workbook-state-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(folder);
var path = Path.Combine(folder, "kho.xlsx");
var checks = 0;

void Add(ZipArchive zip, string name, XDocument xml)
{
    var entry = zip.CreateEntry(name);
    using var stream = entry.Open();
    xml.Save(stream);
}

try
{
    using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
    {
        Add(zip, "[Content_Types].xml", new XDocument(new XElement(ct + "Types",
            new XElement(ct + "Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
            new XElement(ct + "Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
            new XElement(ct + "Override", new XAttribute("PartName", "/xl/workbook.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")),
            new XElement(ct + "Override", new XAttribute("PartName", "/xl/worksheets/sheet1.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")))));
        Add(zip, "xl/workbook.xml", new XDocument(new XElement(m + "workbook",
            new XAttribute(XNamespace.Xmlns + "r", r.NamespaceName),
            new XElement(m + "sheets", new XElement(m + "sheet",
                new XAttribute("name", "Danh mục"), new XAttribute("sheetId", 1), new XAttribute(r + "id", "rId1"))))));
        Add(zip, "xl/_rels/workbook.xml.rels", new XDocument(new XElement(pr + "Relationships",
            new XElement(pr + "Relationship", new XAttribute("Id", "rId1"),
                new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"),
                new XAttribute("Target", "worksheets/sheet1.xml")))));
        Add(zip, "xl/worksheets/sheet1.xml", new XDocument(new XElement(m + "worksheet",
            new XElement(m + "sheetData", new XElement(m + "row", new XAttribute("r", 1),
                new XElement(m + "c", new XAttribute("r", "A1"), new XElement(m + "v", "UNCHANGED")))))));
    }

    var beforeBusinessFingerprint = WorkbookStateStore.ComputeFingerprint(path);
    var state = new InventoryState
    {
        SourceFile = "kho.xlsx",
        Warehouses = ["Kho tổng", "Kho phụ"],
        SelectedWarehouses = ["Kho tổng"],
        Categories = ["Điện", "Cơ khí"],
        Products = { new InventoryItem { Sku = "VT-001", Name = "Cáp điện", Unit = "m",
            WarehouseStocks = new Dictionary<string, double> { ["Kho tổng"] = 12.5, ["Kho phụ"] = 2 } } },
        PendingMovements = { new PendingMovement { DocNo = "PN-TEST-001", Type = "Nhập",
            Lines = [new MovementLine { Sku = "VT-001", Quantity = 3 }] } }
    };
    var hash = await WorkbookStateStore.SaveAsync(path, state, beforeBusinessFingerprint);
    var loaded = WorkbookStateStore.Read(path) ?? throw new Exception("Embedded state was not found.");
    if (loaded.State.Products.Count != 1 || loaded.State.Products[0].Sku != "VT-001" ||
        loaded.State.Products[0].WarehouseStocks["Kho phụ"] != 2 ||
        loaded.State.PendingMovements.Count != 1 || !loaded.State.Categories.Contains("Điện") || !loaded.State.Categories.Contains("Cơ khí"))
        throw new Exception("State round-trip changed business data.");
    checks++;
    Console.WriteLine("OK complete state round-trip in kho.xlsx");

    if (hash != loaded.WorkbookHash || beforeBusinessFingerprint != loaded.WorkbookHash)
        throw new Exception("Business fingerprint changed when only embedded HISA state changed.");
    checks++;
    Console.WriteLine("OK stable business fingerprint excludes only embedded state");

    using (var zip = ZipFile.OpenRead(path))
    {
        var workbook = zip.GetEntry("xl/workbook.xml")!;
        using var stream = workbook.Open();
        var xml = XDocument.Load(stream);
        if ((string?)xml.Descendants(m + "sheet").Single(x => (string?)x.Attribute("name") == "_HISA_STATE").Attribute("state") != "veryHidden")
            throw new Exception("HISA state worksheet is not veryHidden.");
        using var sheetStream = zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var sheet = XDocument.Load(sheetStream);
        if ((string?)sheet.Descendants(m + "v").Single().Value != "UNCHANGED")
            throw new Exception("Original workbook sheet was modified.");
    }
    checks++;
    Console.WriteLine("OK hidden worksheet and original workbook content preserved");

    state.Products[0].WarehouseStocks["Kho tổng"] = 21;
    hash = await WorkbookStateStore.SaveAsync(path, state, hash);
    loaded = WorkbookStateStore.Read(path) ?? throw new Exception("Second save lost embedded state.");
    if (loaded.State.Products[0].WarehouseStocks["Kho tổng"] != 21 || loaded.WorkbookHash != hash)
        throw new Exception("Second save did not persist updated state.");
    checks++;
    Console.WriteLine("OK repeated atomic state updates");

    using (var zip = ZipFile.Open(path, ZipArchiveMode.Update))
    {
        var entry = zip.CreateEntry("xl/external-change.xml");
        using var writer = new StreamWriter(entry.Open());
        writer.Write("external");
    }
    try
    {
        await WorkbookStateStore.SaveAsync(path, state, hash);
        throw new Exception("Stale workbook fingerprint was accepted.");
    }
    catch (IOException)
    {
        checks++;
        Console.WriteLine("OK rejects external workbook changes");
    }

    Console.WriteLine($"SUCCESS: {checks} workbook-only storage tests.");
}
finally
{
    Directory.Delete(folder, recursive: true);
}
