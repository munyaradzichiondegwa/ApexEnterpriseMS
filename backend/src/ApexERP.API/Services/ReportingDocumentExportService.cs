using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace ApexERP.API.Services;

public sealed record ReportingExportSheet(string Name, IReadOnlyList<(string Field, string Value, bool IsNumber)> Rows);

/// <summary>Creates genuine Office Open XML workbooks and PDF documents without external runtime dependencies.</summary>
public static class ReportingDocumentExportService
{
    public static byte[] CreateXlsx(IReadOnlyList<ReportingExportSheet> sheets)
    {
        if (sheets.Count == 0) throw new ArgumentException("At least one worksheet is required.", nameof(sheets));
        using var output = new MemoryStream();
        using (var archive = new ZipArchive(output, ZipArchiveMode.Create, true, Encoding.UTF8))
        {
            AddXml(archive, "[Content_Types].xml", new XDocument(
                new XElement("Types", new XAttribute("xmlns", "http://schemas.openxmlformats.org/package/2006/content-types"),
                    new XElement("Default", new XAttribute("Extension", "rels"), new XAttribute("ContentType", "application/vnd.openxmlformats-package.relationships+xml")),
                    new XElement("Default", new XAttribute("Extension", "xml"), new XAttribute("ContentType", "application/xml")),
                    new XElement("Override", new XAttribute("PartName", "/xl/workbook.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml")),
                    sheets.Select((_, i) => new XElement("Override", new XAttribute("PartName", $"/xl/worksheets/sheet{i + 1}.xml"), new XAttribute("ContentType", "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"))))));
            AddXml(archive, "_rels/.rels", new XDocument(new XElement("Relationships",
                new XAttribute("xmlns", "http://schemas.openxmlformats.org/package/2006/relationships"),
                new XElement("Relationship", new XAttribute("Id", "rId1"), new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument"), new XAttribute("Target", "xl/workbook.xml")))));
            XNamespace rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
            AddXml(archive, "xl/workbook.xml", new XDocument(new XElement("workbook",
                new XAttribute("xmlns", "http://schemas.openxmlformats.org/spreadsheetml/2006/main"),
                new XAttribute(XNamespace.Xmlns + "r", rel),
                new XElement("sheets", sheets.Select((s, i) => new XElement("sheet",
                    new XAttribute("name", SafeSheetName(s.Name)), new XAttribute("sheetId", i + 1), new XAttribute(rel + "id", $"rId{i + 1}")))))));
            AddXml(archive, "xl/_rels/workbook.xml.rels", new XDocument(new XElement("Relationships",
                new XAttribute("xmlns", "http://schemas.openxmlformats.org/package/2006/relationships"),
                sheets.Select((_, i) => new XElement("Relationship", new XAttribute("Id", $"rId{i + 1}"),
                    new XAttribute("Type", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet"), new XAttribute("Target", $"worksheets/sheet{i + 1}.xml"))))));
            for (var i = 0; i < sheets.Count; i++)
            {
                var rows = new List<XElement>
                {
                    new("row", new XAttribute("r", 1),
                        Cell("A1", "Field"), Cell("B1", "Value"))
                };
                for (var n = 0; n < sheets[i].Rows.Count; n++)
                {
                    var item = sheets[i].Rows[n];
                    var rowNumber = n + 2;
                    rows.Add(new XElement("row", new XAttribute("r", rowNumber),
                        Cell($"A{rowNumber}", item.Field),
                        item.IsNumber && double.TryParse(item.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
                            ? new XElement("c", new XAttribute("r", $"B{rowNumber}"), new XElement("v", number.ToString("R", CultureInfo.InvariantCulture)))
                            : Cell($"B{rowNumber}", item.Value)));
                }
                AddXml(archive, $"xl/worksheets/sheet{i + 1}.xml", new XDocument(new XElement("worksheet",
                    new XAttribute("xmlns", "http://schemas.openxmlformats.org/spreadsheetml/2006/main"),
                    new XElement("sheetData", rows))));
            }
        }
        return output.ToArray();
    }

    public static byte[] CreatePdf(string title, IReadOnlyList<(string Field, string Value)> lines, DateTime? generatedAtUtc = null)
    {
        var pageLines = new List<List<string>>();
        var generatedAt = generatedAtUtc ?? DateTime.UtcNow;
        var page = new List<string> { PdfText(title), PdfText($"Generated {generatedAt.ToUniversalTime():yyyy-MM-dd HH:mm} UTC") };
        foreach (var (field, value) in lines)
        {
            var line = $"{field}: {value}";
            foreach (var wrapped in Wrap(AsciiText(line), 105))
            {
                if (page.Count >= 48) { pageLines.Add(page); page = new List<string>(); }
                page.Add(wrapped);
            }
        }
        pageLines.Add(page);
        var objects = new List<byte[]>();
        objects.Add(Ascii("<< /Type /Catalog /Pages 2 0 R >>"));
        var pageObjectIds = Enumerable.Range(0, pageLines.Count).Select(i => 3 + i * 2).ToArray();
        objects.Add(Ascii($"<< /Type /Pages /Kids [{string.Join(" ", pageObjectIds.Select(id => $"{id} 0 R"))}] /Count {pageLines.Count} >>"));
        for (var i = 0; i < pageLines.Count; i++)
        {
            var pageId = 3 + i * 2;
            var contentId = pageId + 1;
            var stream = new StringBuilder("BT /F1 9 Tf 48 790 Td 12 TL ");
            foreach (var line in pageLines[i])
                stream.Append('(').Append(EscapePdf(line)).Append(") Tj T* ");
            stream.Append("ET");
            var bytes = Ascii(stream.ToString());
            objects.Add(Ascii($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 612 842] /Resources << /Font << /F1 {3 + pageLines.Count * 2} 0 R >> >> /Contents {contentId} 0 R >>"));
            objects.Add(Combine(Ascii($"<< /Length {bytes.Length} >>\nstream\n"), bytes, Ascii("\nendstream")));
        }
        objects.Add(Ascii("<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>"));
        using var output = new MemoryStream();
        Write(output, Ascii("%PDF-1.4\n%APEXERP\n"));
        var offsets = new List<long> { 0 };
        for (var i = 0; i < objects.Count; i++)
        {
            offsets.Add(output.Position);
            Write(output, Ascii($"{i + 1} 0 obj\n")); Write(output, objects[i]); Write(output, Ascii("\nendobj\n"));
        }
        var xref = output.Position;
        Write(output, Ascii($"xref\n0 {objects.Count + 1}\n0000000000 65535 f \n"));
        foreach (var offset in offsets.Skip(1)) Write(output, Ascii($"{offset:0000000000} 00000 n \n"));
        Write(output, Ascii($"trailer\n<< /Size {objects.Count + 1} /Root 1 0 R >>\nstartxref\n{xref}\n%%EOF"));
        return output.ToArray();
    }

    public static IReadOnlyList<(string Field, string Value, bool IsNumber)> Flatten(JsonElement element)
    {
        var rows = new List<(string, string, bool)>();
        Visit(element, "", rows);
        return rows;
    }

    private static void Visit(JsonElement element, string path, List<(string, string, bool)> rows)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var property in element.EnumerateObject())
                    Visit(property.Value, string.IsNullOrEmpty(path) ? property.Name : $"{path}.{property.Name}", rows);
                break;
            case JsonValueKind.Array:
                var index = 1;
                foreach (var item in element.EnumerateArray()) Visit(item, $"{path}[{index++}]", rows);
                if (index == 1) rows.Add((path, "(no records)", false));
                break;
            case JsonValueKind.Number:
                rows.Add((path, element.GetRawText(), true));
                break;
            case JsonValueKind.String:
                rows.Add((path, element.GetString() ?? "", false));
                break;
            case JsonValueKind.True: rows.Add((path, "true", false)); break;
            case JsonValueKind.False: rows.Add((path, "false", false)); break;
            case JsonValueKind.Null: rows.Add((path, "", false)); break;
        }
    }

    private static XElement Cell(string reference, string value) =>
        new("c", new XAttribute("r", reference), new XAttribute("t", "inlineStr"),
            new XElement("is", new XElement("t", new XAttribute(XNamespace.Xml + "space", "preserve"), value ?? "")));
    private static string SafeSheetName(string name)
    {
        var safe = new string(name.Select(c => "[]:*?/\\".Contains(c) ? '_' : c).ToArray());
        return safe.Length > 31 ? safe[..31] : string.IsNullOrWhiteSpace(safe) ? "Report" : safe;
    }
    private static void AddXml(ZipArchive archive, string path, XDocument document)
    {
        // Convert the declared default namespace into the actual XName namespace before
        // serialization. An xmlns attribute on an otherwise unqualified XElement causes
        // XmlWriter to reject the default-namespace redefinition on the root element.
        var root = document.Root ?? throw new InvalidOperationException("XML document has no root element.");
        var namespaceDeclaration = root.Attribute("xmlns");
        if (namespaceDeclaration is not null)
        {
            var defaultNamespace = XNamespace.Get(namespaceDeclaration.Value);
            foreach (var element in root.DescendantsAndSelf().Where(element => element.Name.Namespace == XNamespace.None))
                element.Name = defaultNamespace + element.Name.LocalName;
            namespaceDeclaration.Remove();
        }

        var entry = archive.CreateEntry(path, CompressionLevel.Optimal);
        // ZIP entry timestamps otherwise default to the wall clock, making identical
        // sealed report data produce different XLSX bytes on each export.
        entry.LastWriteTime = new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);
        using var stream = entry.Open();
        document.Save(stream, SaveOptions.DisableFormatting);
    }
    private static IEnumerable<string> Wrap(string value, int width)
    {
        while (value.Length > width)
        {
            var split = value.LastIndexOf(' ', width);
            if (split < 1) split = width;
            yield return value[..split];
            value = value[(split + (split < value.Length && value[split] == ' ' ? 1 : 0))..];
        }
        if (value.Length > 0) yield return value;
    }
    private static byte[] Ascii(string value) => Encoding.ASCII.GetBytes(value);
    private static string AsciiText(string value) => Encoding.ASCII.GetString(Encoding.ASCII.GetBytes(
        value.Replace('—', '-').Replace('–', '-')));
    private static string PdfText(string value) => AsciiText(value);
    private static string EscapePdf(string value) => value.Replace("\\", "\\\\").Replace("(", "\\(").Replace(")", "\\)");
    private static byte[] Combine(params byte[][] parts) { using var ms = new MemoryStream(); foreach (var part in parts) ms.Write(part); return ms.ToArray(); }
    private static void Write(Stream stream, byte[] bytes) => stream.Write(bytes, 0, bytes.Length);
}
