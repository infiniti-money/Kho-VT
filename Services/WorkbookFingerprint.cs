using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace HisaWarehouse.Services;

/// <summary>
/// Stable optimistic-concurrency fingerprint of workbook business parts.
/// Excludes only the embedded HISA state sheet and the OOXML index metadata
/// that necessarily changes when that hidden sheet is created or updated.
/// </summary>
public static class WorkbookFingerprint
{
    private static readonly XNamespace M = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly XNamespace R = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private static readonly XNamespace P = "http://schemas.openxmlformats.org/package/2006/relationships";
    private static readonly XNamespace C = "http://schemas.openxmlformats.org/package/2006/content-types";

    public static string Compute(string path)
    {
        if (Path.GetExtension(path).Equals(".xlsx", StringComparison.OrdinalIgnoreCase))
        {
            using var snapshot = ExcelReadSnapshot.Capture(path);
            using var zip = new ZipArchive(snapshot, ZipArchiveMode.Read);
            return Compute(zip);
        }
        // Staged temporary packages use a .tmp suffix but are valid ZIP/OOXML.
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var stagedZip = new ZipArchive(stream, ZipArchiveMode.Read);
        return Compute(stagedZip);
    }

    public static string Compute(ZipArchive zip)
    {
        var stateSheetPath = ResolveStateSheet(zip);
        var workbook = ReadXml(zip, "xl/workbook.xml");
        var stateSheet = workbook.Descendants(M + "sheet")
            .SingleOrDefault(x => (string?)x.Attribute("name") == "_HISA_STATE");
        var stateRelationshipId = (string?)stateSheet?.Attribute(R + "id");
        stateSheet?.Remove();
        // HISA and the transaction writers request Excel recalculation by
        // changing calcPr. It is runtime metadata, not a business-data change.
        workbook.Descendants(M + "calcPr").FirstOrDefault()?.Remove();

        var relationships = ReadXml(zip, "xl/_rels/workbook.xml.rels");
        if (!string.IsNullOrWhiteSpace(stateRelationshipId))
            relationships.Descendants(P + "Relationship")
                .SingleOrDefault(x => (string?)x.Attribute("Id") == stateRelationshipId)?.Remove();

        var contentTypes = ReadXml(zip, "[Content_Types].xml");
        if (stateSheetPath is not null)
            contentTypes.Descendants(C + "Override")
                .SingleOrDefault(x => (string?)x.Attribute("PartName") == "/" + stateSheetPath)?.Remove();

        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var entry in zip.Entries.Where(x => x.FullName != stateSheetPath)
                     .OrderBy(x => x.FullName, StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(entry.FullName));
            hash.AppendData(new byte[] { 0 });
            byte[] content;
            if (entry.FullName == "xl/workbook.xml") content = XmlBytes(workbook);
            else if (entry.FullName == "xl/_rels/workbook.xml.rels") content = XmlBytes(relationships);
            else if (entry.FullName == "[Content_Types].xml") content = XmlBytes(contentTypes);
            else
            {
                using var input = entry.Open();
                using var buffer = new MemoryStream();
                input.CopyTo(buffer);
                content = buffer.ToArray();
            }
            hash.AppendData(content);
            hash.AppendData(new byte[] { 0 });
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    private static byte[] XmlBytes(XDocument document)
    {
        using var stream = new MemoryStream();
        document.Save(stream, SaveOptions.DisableFormatting);
        return stream.ToArray();
    }

    private static string? ResolveStateSheet(ZipArchive zip)
    {
        var workbook = ReadXml(zip, "xl/workbook.xml");
        var sheet = workbook.Descendants(M + "sheet")
            .SingleOrDefault(x => (string?)x.Attribute("name") == "_HISA_STATE");
        if (sheet is null) return null;
        var id = (string?)sheet.Attribute(R + "id")
            ?? throw new InvalidDataException("Sheet HISA thiếu relationship.");
        var rels = ReadXml(zip, "xl/_rels/workbook.xml.rels");
        var rel = rels.Descendants(P + "Relationship")
            .SingleOrDefault(x => (string?)x.Attribute("Id") == id)
            ?? throw new InvalidDataException("Không tìm thấy relationship của sheet HISA.");
        var target = (string?)rel.Attribute("Target") ?? "";
        var path = new System.Uri(new System.Uri("https://internal/xl/workbook.xml"), target)
            .AbsolutePath.TrimStart('/');
        if (!path.StartsWith("xl/worksheets/", StringComparison.OrdinalIgnoreCase) ||
            zip.GetEntry(path) is null)
            throw new InvalidDataException("Đường dẫn sheet HISA không hợp lệ.");
        return path;
    }

    private static XDocument ReadXml(ZipArchive zip, string path)
    {
        using var stream = (zip.GetEntry(path) ?? throw new InvalidDataException("Thiếu " + path)).Open();
        return XDocument.Load(stream, LoadOptions.PreserveWhitespace);
    }
}
