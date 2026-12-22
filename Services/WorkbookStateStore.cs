using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace HisaWarehouse.Services;

/// <summary>
/// Stores the complete HISA application state inside a hidden worksheet in the
/// user's primary workbook. The workbook remains the only durable business store.
/// Existing workbook parts are copied byte-for-byte; only workbook metadata,
/// relationships, content types and the HISA-owned hidden worksheet are changed.
/// </summary>
public static class WorkbookStateStore
{
    private static readonly XNamespace M = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace C = "http://schemas.openxmlformats.org/package/2006/content-types";
    private const string SheetName = "HISA_State";
    private const string Header = "HISA_STATE_V1";
    private const int ChunkLength = 30000;

    public static string? Read(string path)
    {
        using var zip = new ZipArchive(ExcelReadSnapshot.Capture(path), ZipArchiveMode.Read);
        var workbook = Load(zip, "xl/workbook.xml");
        var sheet = workbook.Descendants(M + "sheet").SingleOrDefault(x =>
            string.Equals((string?)x.Attribute("name"), SheetName, StringComparison.Ordinal));
        if (sheet is null) return null;
        var relationId = (string?)sheet.Attribute(R + "id")
            ?? throw new InvalidDataException("Sheet trạng thái HISA thiếu quan hệ.");
        var relations = Load(zip, "xl/_rels/workbook.xml.rels");
        var relation = relations.Descendants(P + "Relationship").SingleOrDefault(x =>
            (string?)x.Attribute("Id") == relationId)
            ?? throw new InvalidDataException("Không tìm thấy sheet trạng thái HISA.");
        var target = (string?)relation.Attribute("Target")
            ?? throw new InvalidDataException("Sheet trạng thái HISA thiếu đường dẫn.");
        var part = NormalizeSheetPart(target);
        if (!part.StartsWith("xl/worksheets/", StringComparison.Ordinal) || part.Contains("..", StringComparison.Ordinal))
            throw new InvalidDataException("Đường dẫn sheet trạng thái HISA không hợp lệ.");
        var xml = Load(zip, part);
        var rows = xml.Descendants(M + "row").OrderBy(x => (int?)x.Attribute("r") ?? 0).ToArray();
        if (CellText(rows.FirstOrDefault(), 1) != Header)
            throw new InvalidDataException("Phiên bản dữ liệu HISA trong workbook không được hỗ trợ.");
        var encoded = string.Concat(rows.Skip(1).Select(row => CellText(row, 1)));
        if (encoded.Length == 0) return null;
        try { return Encoding.UTF8.GetString(Convert.FromBase64String(encoded)); }
        catch (FormatException ex) { throw new InvalidDataException("Dữ liệu HISA trong kho.xlsx bị hỏng.", ex); }
    }

    public static void Write(string path, string json)
    {
        path = Path.GetFullPath(path);
        var safety = WorkbookWriteSafety.Inspect(path);
        if (!safety.CanAttemptWrite) throw new IOException(safety.Message);
        var sourceHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
        var temp = path + ".hisa-state-" + Guid.NewGuid().ToString("N") + ".tmp";
        var backup = path + ".HISA-backup-" + DateTime.Now.ToString("yyyyMMdd-HHmmssfff") + ".bak";
        try
        {
            using (var source = new ZipArchive(ExcelReadSnapshot.Capture(path), ZipArchiveMode.Read))
            {
                var workbook = Load(source, "xl/workbook.xml");
                var relationships = Load(source, "xl/_rels/workbook.xml.rels");
                var types = Load(source, "[Content_Types].xml");
                var existing = workbook.Descendants(M + "sheet").SingleOrDefault(x =>
                    string.Equals((string?)x.Attribute("name"), SheetName, StringComparison.Ordinal));
                string sheetPart;
                string relationId;
                uint sheetId;
                if (existing is not null)
                {
                    relationId = (string?)existing.Attribute(R + "id")
                        ?? throw new InvalidDataException("Sheet HISA_State thiếu quan hệ.");
                    var rel = relationships.Descendants(P + "Relationship").SingleOrDefault(x =>
                        (string?)x.Attribute("Id") == relationId)
                        ?? throw new InvalidDataException("Không tìm thấy quan hệ HISA_State.");
                    var target = (string?)rel.Attribute("Target") ?? "";
                    sheetPart = NormalizeSheetPart(target);
                    sheetId = (uint?)existing.Attribute("sheetId") ?? 0;
                }
                else
                {
                    sheetId = workbook.Descendants(M + "sheet").Select(x => (uint?)x.Attribute("sheetId") ?? 0).DefaultIfEmpty().Max() + 1;
                    var relNumber = relationships.Descendants(P + "Relationship")
                        .Select(x => ((string?)x.Attribute("Id") ?? "").StartsWith("rId", StringComparison.Ordinal) &&
                                     int.TryParse(((string?)x.Attribute("Id"))![3..], out var n) ? n : 0)
                        .DefaultIfEmpty().Max() + 1;
                    relationId = "rId" + relNumber.ToString(System.Globalization.CultureInfo.InvariantCulture);
                    var partNumber = 1;
                    while (source.GetEntry($"xl/worksheets/hisaState{partNumber}.xml") is not null) partNumber++;
                    sheetPart = $"xl/worksheets/hisaState{partNumber}.xml";
                    var target = "worksheets/" + Path.GetFileName(sheetPart);
                    relationships.Root!.Add(new XElement(P + "Relationship",
                        new XAttribute("Id", relationId),
                        new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"),
                        new XAttribute("Target", target)));
                    workbook.Descendants(M + "sheets").Single().Add(
                        new XElement(M + "sheet", new XAttribute("name", SheetName),
                            new XAttribute("sheetId", sheetId), new XAttribute(R + "id", relationId),
                            new XAttribute("state", "veryHidden")));
                    types.Root!.Add(new XElement(C + "Override",
                        new XAttribute("PartName", "/" + sheetPart),
                        new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml")));
                }

                var encodedState = Convert.ToBase64String(Encoding.UTF8.GetBytes(json));
                var chunks = Enumerable.Range(0, (encodedState.Length + ChunkLength - 1) / ChunkLength)
                    .Select(i => encodedState.Substring(i * ChunkLength, Math.Min(ChunkLength, encodedState.Length - i * ChunkLength))).ToArray();
                var sheetData = new XElement(M + "sheetData");
                sheetData.Add(Row(1, Header));
                for (var i = 0; i < chunks.Length; i++) sheetData.Add(Row(i + 2, chunks[i]));
                var stateSheet = new XDocument(new XElement(M + "worksheet",
                    new XAttribute(XNamespace.Xmlns + "r", R.NamespaceName),
                    new XElement(M + "dimension", new XAttribute("ref", $"A1:A{chunks.Length + 1}")),
                    sheetData));
                using var destination = new ZipArchive(new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None),
                    ZipArchiveMode.Create);
                foreach (var entry in source.Entries)
                {
                    if (entry.FullName == sheetPart || entry.FullName == "xl/workbook.xml" ||
                        entry.FullName == "xl/_rels/workbook.xml.rels" || entry.FullName == "[Content_Types].xml") continue;
                    var copy = destination.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                    using var input = entry.Open();
                    using var output = copy.Open();
                    input.CopyTo(output);
                }
                WriteXml(destination, "xl/workbook.xml", workbook);
                WriteXml(destination, "xl/_rels/workbook.xml.rels", relationships);
                WriteXml(destination, "[Content_Types].xml", types);
                WriteXml(destination, sheetPart, stateSheet);
            }

            var currentSafety = WorkbookWriteSafety.Inspect(path);
            if (!currentSafety.CanAttemptWrite) throw new IOException(currentSafety.Message);
            if (!Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).Equals(sourceHash, StringComparison.Ordinal))
                throw new IOException("kho.xlsx đã thay đổi trong lúc lưu trạng thái; hủy ghi để tránh ghi đè dữ liệu Excel.");
            File.Replace(temp, path, backup, ignoreMetadataErrors: false);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    private static string NormalizeSheetPart(string target)
    {
        var value = target.Replace((char)92, '/').TrimStart('/');
        if (!value.StartsWith("xl/", StringComparison.OrdinalIgnoreCase))
            value = "xl/" + value;
        if (!value.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase) ||
            value.Split('/').Any(segment => segment == ".."))
            throw new InvalidDataException("Đường dẫn sheet HISA_State không hợp lệ.");
        return value;
    }

    private static XElement Row(int row, string value) =>
        new(M + "row", new XAttribute("r", row),
            new XElement(M + "c", new XAttribute("r", "A" + row),
                new XAttribute("t", "inlineStr"),
                new XElement(M + "is", new XElement(M + "t",
                    new XAttribute(XNamespace.Xml + "space", "preserve"), value))));

    private static string CellText(XElement? row, int column)
    {
        var address = ((char)('A' + column - 1)).ToString() + ((int?)row?.Attribute("r") ?? 0);
        var cell = row?.Elements(M + "c").SingleOrDefault(x => (string?)x.Attribute("r") == address);
        if ((string?)cell?.Attribute("t") != "inlineStr") return "";
        return string.Concat(cell.Element(M + "is")?.Descendants(M + "t").Select(x => x.Value) ?? []);
    }

    private static XDocument Load(ZipArchive zip, string name)
    {
        using var stream = (zip.GetEntry(name) ?? throw new InvalidDataException("Thiếu thành phần workbook: " + name)).Open();
        return XDocument.Load(stream, LoadOptions.PreserveWhitespace);
    }

    private static void WriteXml(ZipArchive zip, string name, XDocument document)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var stream = entry.Open();
        document.Save(stream, SaveOptions.DisableFormatting);
    }
}
