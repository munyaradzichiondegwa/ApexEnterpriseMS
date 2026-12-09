using System.IO.Compression;
using System.Text;
using System.Text.Json;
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
        using var reader = new StreamReader(archive.GetEntry("xl/workbook.xml")!.Open());
        var workbook = reader.ReadToEnd();
        Assert.Contains("Financial Position", workbook);
        Assert.Contains("Profit or Loss", workbook);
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
    public void Flatten_PreservesNestedFieldsAndNumericValues()
    {
        using var document = JsonDocument.Parse("""{"balanceSheet":{"totalAssets":1250.50,"currency":"USD"},"lines":[{"code":"1000","debit":25}]}""");

        var rows = ReportingDocumentExportService.Flatten(document.RootElement);

        Assert.Contains(rows, row => row.Field == "balanceSheet.totalAssets" && row.Value == "1250.50" && row.IsNumber);
        Assert.Contains(rows, row => row.Field == "balanceSheet.currency" && row.Value == "USD" && !row.IsNumber);
        Assert.Contains(rows, row => row.Field == "lines[1].debit" && row.Value == "25" && row.IsNumber);
    }
}
