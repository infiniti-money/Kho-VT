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
        var stateSheet = ResolveStateSheet(zip);
        var excluded = new HashSet<string>(StringComparer.Ordinal)
        {
            "xl/workbook.xml", "xl/_rels/workbook.xml.rels", "[Content_Types].xml"
        };
        if (stateSheet is not null) excluded.Add(stateSheet);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[81920];
        foreach (var entry in zip.Entries.Where(x => !excluded.Contains(x.FullName))
                     .OrderBy(x => x.FullName, StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(entry.FullName));
            hash.AppendData(new byte[] { 0 });
            using var input = entry.Open();
            int read;
            while ((read = input.Read(buffer, 0, buffer.Length)) > 0)
                hash.AppendData(buffer, 0, read);
            hash.AppendData(new byte[] { 0 });
        }
        return Convert.ToHexString(hash.GetHashAndReset());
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
