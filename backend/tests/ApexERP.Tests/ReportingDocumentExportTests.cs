using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using ApexERP.API.Services;
using Xunit;

namespace ApexERP.Tests;

public sealed class ReportingDocumentExportTests
{
    [Fact]
    public void XlsxExport_IsAValidMultiSheetOpenXmlPackage()
    {
        var sheets = new[]
        {
            new ReportingExportSheet("Financial Position", new[] { ("totalAssets", "1250.50", true), ("currency", "USD", false) }),
            new ReportingExportSheet("Profit or Loss", new[] { ("netProfit", "250.25", true) })
        };

        var bytes = ReportingDocumentExportService.CreateXlsx(sheets);

        Assert.StartsWith("PK", Encoding.ASCII.GetString(bytes, 0, 2));
        using var archive = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        Assert.NotNull(archive.GetEntry("[Content_Types].xml"));
        Assert.NotNull(archive.GetEntry("xl/workbook.xml"));
        Assert.NotNull(archive.GetEntry("xl/worksheets/sheet1.xml"));
        Assert.NotNull(archive.GetEntry("xl/worksheets/sheet2.xml"));
        XNamespace spreadsheet = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        XNamespace contentTypes = "http://schemas.openxmlformats.org/package/2006/content-types";
        XNamespace packageRelationships = "http://schemas.openxmlformats.org/package/2006/relationships";
        XNamespace officeRelationships = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";

        using var contentTypesReader = new StreamReader(archive.GetEntry("[Content_Types].xml")!.Open());
        var contentTypeDocument = System.Xml.Linq.XDocument.Parse(contentTypesReader.ReadToEnd());
        Assert.Equal(contentTypes + "Types", contentTypeDocument.Root!.Name);
        Assert.NotEmpty(contentTypeDocument.Root.Elements(contentTypes + "Override"));

        using var workbookReader = new StreamReader(archive.GetEntry("xl/workbook.xml")!.Open());
        var workbook = System.Xml.Linq.XDocument.Parse(workbookReader.ReadToEnd());
        Assert.Equal(spreadsheet + "workbook", workbook.Root!.Name);
        var sheetNames = workbook.Root.Element(spreadsheet + "sheets")!.Elements(spreadsheet + "sheet")
            .Select(sheet => (string?)sheet.Attribute("name")).ToArray();
        Assert.Contains("Financial Position", sheetNames);
        Assert.Contains("Profit or Loss", sheetNames);
        Assert.All(workbook.Root.Element(spreadsheet + "sheets")!.Elements(spreadsheet + "sheet"),
            sheet => Assert.NotNull(sheet.Attribute(officeRelationships + "id")));

        using var relationshipsReader = new StreamReader(archive.GetEntry("xl/_rels/workbook.xml.rels")!.Open());
        var relationships = System.Xml.Linq.XDocument.Parse(relationshipsReader.ReadToEnd());
        Assert.Equal(packageRelationships + "Relationships", relationships.Root!.Name);
        Assert.Equal(2, relationships.Root.Elements(packageRelationships + "Relationship").Count());

        foreach (var worksheetPath in new[] { "xl/worksheets/sheet1.xml", "xl/worksheets/sheet2.xml" })
        {
            using var worksheetReader = new StreamReader(archive.GetEntry(worksheetPath)!.Open());
            var worksheet = System.Xml.Linq.XDocument.Parse(worksheetReader.ReadToEnd());
            Assert.Equal(spreadsheet + "worksheet", worksheet.Root!.Name);
            Assert.NotEmpty(worksheet.Root.Element(spreadsheet + "sheetData")!.Elements(spreadsheet + "row"));
        }
    }

    [Fact]
    public void PdfExport_HasPdfHeaderAndCrossReferenceTrailer()
    {
        var bytes = ReportingDocumentExportService.CreatePdf("Financial Statements", new[]
        {
            ("Reporting entity", "Example Limited"),
            ("Total assets", "1250.50")
        });
        var pdf = Encoding.ASCII.GetString(bytes);

        Assert.StartsWith("%PDF-1.4", pdf);
        Assert.Contains("/Type /Page", pdf);
        Assert.Contains("xref", pdf);
        Assert.EndsWith("%%EOF", pdf);
    }

    [Fact]
    public void Comparative_exports_preserve_the_same_ifrs18_reclassification_values_and_snapshot_provenance()
    {
        var disclosure = new
        {
            complete = true,
            status = "Comparative reclassification complete.",
            sourceFingerprint = new string('a', 64),
            originallyReported = new { basis = "Function", presentationLines = new[] { new { line = "Administrative expenses", amount = 20m } } },
            restatedUnderCurrentPolicy = new { basis = "Nature", presentationLines = new[] { new { line = "EmployeeBenefits", amount = 20m } } },
            lineAdjustments = new[]
            {
                new { line = "Administrative expenses", originallyReported = 20m, restated = 0m, movement = -20m },
                new { line = "EmployeeBenefits", originallyReported = 0m, restated = 20m, movement = 20m }
            }
        };
        var profitOrLossBridge = new
        {
            complete = true,
            status = "Profit-or-loss category comparative reclassification complete.",
            sourceFingerprint = new string('b', 64),
            originallyReported = new { operatingProfitOrLoss = -30m, categories = new[] { new { category = "Investing", amount = 100m } } },
            restatedUnderCurrentPolicy = new { operatingProfitOrLoss = 70m, categories = new[] { new { category = "Operating", amount = 70m } } },
            categoryAdjustments = new[]
            {
                new { category = "Operating", originallyReported = -30m, restated = 70m, movement = 100m },
                new { category = "Investing", originallyReported = 100m, restated = 0m, movement = -100m }
            },
            accountLineAdjustments = new[]
            {
                new { accountId = Guid.NewGuid(), accountCode = "4100", accountName = "Investment income",
                    originallyReportedCategory = "Investing", restatedCategory = "Operating",
                    originallyReported = 100m, restated = 100m, movement = 0m }
            }
        };
        var rows = ReportingDocumentExportService.Flatten(JsonSerializer.SerializeToElement(new
        {
            OperatingExpenseDisclosure = disclosure,
            ProfitOrLossCategoryBridge = profitOrLossBridge
        }));
        var xlsx = ReportingDocumentExportService.CreateXlsx(new[]
        {
            new ReportingExportSheet("IFRS18 Reclassification", rows)
        });
        var pdfLines = rows.Select(x => (x.Field, x.Value)).ToArray();
        var pdf = ReportingDocumentExportService.CreatePdf("Comparative Financial Statements", pdfLines);

        using var archive = new ZipArchive(new MemoryStream(xlsx), ZipArchiveMode.Read);
        using var sheetReader = new StreamReader(archive.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        var sheetXml = sheetReader.ReadToEnd();
        var pdfText = Encoding.ASCII.GetString(pdf);

        foreach (var required in new[]
        {
            "Administrative expenses", "EmployeeBenefits", "-20", "20",
            new string('a', 64), new string('b', 64), "sourceFingerprint", "originallyReported",
            "restatedUnderCurrentPolicy", "Operating", "Investing", "100", "-100",
            "Investment income", "originallyReportedCategory", "restatedCategory"
        })
        {
            Assert.Contains(required, sheetXml);
            Assert.Contains(required, pdfText);
        }
    }

    [Fact]
    public void Sealed_snapshot_pdf_and_xlsx_exports_are_byte_for_byte_reproducible()
    {
        var generatedAt = new DateTime(2026, 12, 18, 10, 15, 0, DateTimeKind.Utc);
        var sheets = new[]
        {
            new ReportingExportSheet("Financial Position", new[]
            {
                ("totalAssets", "1250.50", true),
                ("snapshotHash", new string('d', 64), false)
            })
        };
        var pdfLines = new[] { ("Total assets", "1250.50"), ("Snapshot hash", new string('d', 64)) };

        var firstXlsx = ReportingDocumentExportService.CreateXlsx(sheets);
        var secondXlsx = ReportingDocumentExportService.CreateXlsx(sheets);
        var firstPdf = ReportingDocumentExportService.CreatePdf("Financial Statements", pdfLines, generatedAt);
        var secondPdf = ReportingDocumentExportService.CreatePdf("Financial Statements", pdfLines, generatedAt);

        Assert.Equal(firstXlsx, secondXlsx);
        Assert.Equal(firstPdf, secondPdf);
        using var archive = new ZipArchive(new MemoryStream(firstXlsx), ZipArchiveMode.Read);
        Assert.All(archive.Entries, entry =>
            Assert.Equal(new DateTimeOffset(1980, 1, 1, 0, 0, 0, TimeSpan.Zero), entry.LastWriteTime));
        Assert.Contains("Generated 2026-12-18 10:15 UTC", Encoding.ASCII.GetString(firstPdf));
    }

    [Fact]
    public void Flatten_PreservesNestedFieldsAndNumericValues()
    {
        using var document = JsonDocument.Parse("""{"balanceSheet":{"totalAssets":1250.50,"currency":"USD"},"lines":[{"code":"1000","debit":25}]}""");

        var rows = ReportingDocumentExportService.Flatten(document.RootElement);

        Assert.Contains(rows, row => row.Field == "balanceSheet.totalAssets" && row.Value == "1250.50" && row.IsNumber);
        Assert.Contains(rows, row => row.Field == "balanceSheet.currency" && row.Value == "USD" && !row.IsNumber);
        Assert.Contains(rows, row => row.Field == "lines[1].debit" && row.Value == "25" && row.IsNumber);
    }
}
