using System.Globalization;
using System.Text;
using ClosedXML.Excel;
using CodeControl.Insight.Application.History;
using CodeControl.Insight.Domain;
using MigraDoc.DocumentObjectModel;
using MigraDoc.DocumentObjectModel.Tables;
using MigraDoc.Rendering;
using PdfSharp.Fonts;

namespace CodeControl.Insight.Infrastructure.Reports;

/// <summary>Grava relatórios em CSV, Excel e PDF. O arquivo final só aparece quando está completo.</summary>
public sealed class ReportExporter : IReportExporter
{
    private const int MaxExcelRows = 200_000;
    private const int MaxPdfRows = 3_000;
    private static readonly Color Petrol = new(15, 118, 110);
    private static readonly Color Line = new(217, 226, 230);
    private static readonly Color Muted = new(100, 116, 139);

    static ReportExporter() => GlobalFontSettings.FontResolver ??= new SystemFontResolver();

    public Task ExportAsync(ReportDocument report, ExportFormat format, string path, CancellationToken cancellationToken) => Task.Run(async () =>
    {
        var partial = path + ".parcial";
        try
        {
            await (format switch
            {
                ExportFormat.Csv => WriteCsvAsync(report, partial, cancellationToken),
                ExportFormat.Excel => WriteExcelAsync(report, partial, cancellationToken),
                _ => WritePdfAsync(report, partial, cancellationToken)
            });
            File.Move(partial, path, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new DomainException("Não foi possível gravar o arquivo. Verifique se ele está aberto em outro programa e se a pasta permite gravação.");
        }
        finally
        {
            File.Delete(partial);
        }
    }, cancellationToken);

    private static async Task WriteCsvAsync(ReportDocument report, string path, CancellationToken ct)
    {
        // BOM e ponto e vírgula fazem o Excel em português abrir o arquivo com acentos e colunas corretos.
        await using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        await writer.WriteLineAsync(string.Join(';', report.Columns.Select(EscapeCsv)));
        await foreach (var row in report.Rows.WithCancellation(ct))
            await writer.WriteLineAsync(string.Join(';', row.Select(v => v is string s ? EscapeCsv(s) : EscapeCsv(Format(v), false))));
    }

    private static string EscapeCsv(string text) => EscapeCsv(text, true);

    private static string EscapeCsv(string text, bool userText)
    {
        // Um nome começando com estes sinais seria executado como fórmula pela planilha.
        if (userText && text.Length > 0 && text[0] is '=' or '+' or '-' or '@') text = "'" + text;
        return text.AsSpan().IndexOfAny(";\"\r\n") >= 0 ? $"\"{text.Replace("\"", "\"\"")}\"" : text;
    }

    private static async Task WriteExcelAsync(ReportDocument report, string path, CancellationToken ct)
    {
        using var workbook = new XLWorkbook();
        var sheet = workbook.AddWorksheet("Relatório");
        sheet.Cell(1, 1).SetValue(report.Title).Style.Font.SetBold().Font.SetFontSize(14);
        sheet.Cell(2, 1).SetValue($"Período: {report.Period}");
        sheet.Cell(3, 1).SetValue($"Gerado por {report.GeneratedBy} em {report.GeneratedAt:dd/MM/yyyy HH:mm}");
        var line = 5;
        foreach (var item in report.Summary)
        {
            sheet.Cell(line, 1).SetValue(item.Label);
            sheet.Cell(line++, 2).SetValue(item.Value);
        }
        if (report.Summary.Count > 0) line++;

        var header = line;
        for (var c = 0; c < report.Columns.Count; c++) sheet.Cell(line, c + 1).SetValue(report.Columns[c]);
        sheet.Range(line, 1, line, report.Columns.Count).Style.Font.SetBold().Font.SetFontColor(XLColor.White).Fill.SetBackgroundColor(XLColor.FromHtml("#0F766E"));
        await foreach (var row in report.Rows.WithCancellation(ct))
        {
            if (++line - header > MaxExcelRows) throw new DomainException($"O período tem mais de {MaxExcelRows:N0} registros. Exporte em CSV ou reduza o período.");
            for (var c = 0; c < row.Length; c++)
            {
                var cell = sheet.Cell(line, c + 1);
                switch (row[c])
                {
                    case null: break;
                    case DateTime time: cell.SetValue(time).Style.DateFormat.SetFormat("dd/mm/yyyy hh:mm:ss"); break;
                    case TimeSpan span: cell.SetValue(span).Style.DateFormat.SetFormat("[h]:mm:ss"); break;
                    case string text: cell.SetValue(text); break;
                    default: cell.SetValue(Convert.ToDouble(row[c], CultureInfo.InvariantCulture)); break;
                }
            }
        }
        sheet.SheetView.FreezeRows(header);
        sheet.Range(header, 1, line, report.Columns.Count).SetAutoFilter();
        sheet.Columns().AdjustToContents(header, Math.Min(line, header + 200), 10, 48);
        await using var stream = File.Create(path);
        workbook.SaveAs(stream);
    }

    private static async Task WritePdfAsync(ReportDocument report, string path, CancellationToken ct)
    {
        var document = new Document { Info = { Title = report.Title, Author = "CodeControl Insight" } };
        var normal = document.Styles[StyleNames.Normal]!;
        normal.Font.Name = SystemFontResolver.Family;
        normal.Font.Size = 9;

        var section = document.AddSection();
        section.PageSetup = document.DefaultPageSetup.Clone();
        section.PageSetup.PageFormat = PageFormat.A4;
        section.PageSetup.LeftMargin = section.PageSetup.RightMargin = Unit.FromCentimeter(1.8);
        section.PageSetup.TopMargin = section.PageSetup.BottomMargin = Unit.FromCentimeter(1.8);
        const double contentWidth = 21 - 3.6;

        var footer = section.Footers.Primary.AddParagraph($"CodeControl Insight · {report.GeneratedAt:dd/MM/yyyy HH:mm} · Página ");
        footer.AddPageField();
        footer.AddText(" de ");
        footer.AddNumPagesField();
        footer.Format.Font.Size = 7.5;
        footer.Format.Font.Color = Muted;

        var title = section.AddParagraph(report.Title);
        title.Format.Font.Size = 18;
        title.Format.Font.Bold = true;
        title.Format.Font.Color = Petrol;
        var subtitle = section.AddParagraph($"Período: {report.Period}\nGerado por {report.GeneratedBy}");
        subtitle.Format.Font.Color = Muted;
        subtitle.Format.SpaceAfter = 12;

        if (report.Summary.Count > 0)
        {
            var summary = NewTable(section, [contentWidth * 0.45, contentWidth * 0.55]);
            foreach (var item in report.Summary)
            {
                var row = summary.AddRow();
                row.Cells[0].AddParagraph(item.Label).Format.Font.Color = Muted;
                row.Cells[1].AddParagraph(item.Value).Format.Font.Bold = true;
            }
            section.AddParagraph().Format.SpaceAfter = 4;
        }

        if (report.ChartPng is { } png)
        {
            var image = section.AddImage("base64:" + Convert.ToBase64String(png));
            image.Width = Unit.FromCentimeter(contentWidth);
            image.LockAspectRatio = true;
            section.AddParagraph().Format.SpaceAfter = 4;
        }

        var table = NewTable(section, [.. Enumerable.Repeat(contentWidth / report.Columns.Count, report.Columns.Count)]);
        var head = table.AddRow();
        head.HeadingFormat = true;
        head.Shading.Color = Petrol;
        for (var c = 0; c < report.Columns.Count; c++)
        {
            var text = head.Cells[c].AddParagraph(report.Columns[c]);
            text.Format.Font.Bold = true;
            text.Format.Font.Color = Colors.White;
        }

        var count = 0;
        await foreach (var values in report.Rows.WithCancellation(ct))
        {
            if (++count > MaxPdfRows) throw new DomainException($"O relatório tem mais de {MaxPdfRows:N0} linhas e não cabe em um PDF legível. Reduza o período ou exporte em Excel ou CSV.");
            var row = table.AddRow();
            for (var c = 0; c < values.Length; c++)
            {
                var text = row.Cells[c].AddParagraph(Format(values[c]));
                if (values[c] is not (null or string or DateTime)) text.Format.Alignment = ParagraphAlignment.Right;
            }
        }
        if (count == 0) section.AddParagraph("Não há registros no período escolhido.").Format.Font.Color = Muted;

        var renderer = new PdfDocumentRenderer { Document = document };
        renderer.RenderDocument();
        renderer.PdfDocument.Save(path);
    }

    private static Table NewTable(Section section, double[] widths)
    {
        var table = section.AddTable();
        table.Format.Font.Size = 8.5;
        table.TopPadding = table.BottomPadding = 2.5;
        table.Borders.Bottom.Width = 0.5;
        table.Borders.Bottom.Color = Line;
        foreach (var width in widths) table.AddColumn(Unit.FromCentimeter(width));
        return table;
    }

    private static string Format(object? value) => value switch
    {
        null => "",
        string text => text,
        DateTime time => time.ToString("dd/MM/yyyy HH:mm:ss", CultureInfo.CurrentCulture),
        TimeSpan span => $"{(long)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}",
        double number => number.ToString("0.######", CultureInfo.CurrentCulture),
        IFormattable other => other.ToString(null, CultureInfo.CurrentCulture),
        _ => value.ToString() ?? ""
    };

    /// <summary>Usa a fonte do sistema: Segoe UI no Windows, com alternativas para o ambiente de testes em Linux.</summary>
    private sealed class SystemFontResolver : IFontResolver
    {
        public const string Family = "Segoe UI";

        private static readonly (string Regular, string Bold)[] Candidates =
        [
            (Fonts("segoeui.ttf"), Fonts("segoeuib.ttf")),
            (Fonts("arial.ttf"), Fonts("arialbd.ttf")),
            ("/usr/share/fonts/truetype/dejavu/DejaVuSans.ttf", "/usr/share/fonts/truetype/dejavu/DejaVuSans-Bold.ttf"),
            ("/usr/share/fonts/truetype/liberation/LiberationSans-Regular.ttf", "/usr/share/fonts/truetype/liberation/LiberationSans-Bold.ttf")
        ];

        public FontResolverInfo ResolveTypeface(string familyName, bool isBold, bool isItalic) => new(isBold ? "bold" : "regular", false, isItalic);

        public byte[] GetFont(string faceName)
        {
            var found = Candidates.FirstOrDefault(c => File.Exists(c.Regular) && File.Exists(c.Bold));
            if (found.Regular is null) throw new DomainException("Nenhuma fonte compatível foi encontrada para gerar o PDF.");
            return File.ReadAllBytes(faceName == "bold" ? found.Bold : found.Regular);
        }

        private static string Fonts(string file) => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), file);
    }
}
