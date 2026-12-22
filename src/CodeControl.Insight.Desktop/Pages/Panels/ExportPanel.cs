using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Application.History;
using CodeControl.Insight.Desktop.Mvvm;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace CodeControl.Insight.Desktop.Pages.Panels;

public sealed partial class ExportPanel : PanelViewModel
{
    private static readonly Option<ReportKind>[] AllKinds =
    [
        new(ReportKind.Records, "Registros do período"), new(ReportKind.Production, "Relatório de produção"), new(ReportKind.Counting, "Relatório de contagem"),
        new(ReportKind.Temperature, "Relatório de temperatura"), new(ReportKind.Level, "Relatório de nível"), new(ReportKind.Operation, "Relatório de funcionamento")
    ];

    private readonly ReportService _reports;
    private readonly IDesktop _desktop;
    private readonly IReadOnlyList<ReportSource> _sources;
    private readonly DateTime _from, _to;
    private readonly QualityFilter _quality;
    private readonly Func<byte[]?> _chart;

    public ExportPanel(IShell shell, ReportService reports, IDesktop desktop, IReadOnlyList<ReportSource> sources, DateTime from, DateTime to, QualityFilter quality, Func<byte[]?> chart) : base(shell)
    {
        (_reports, _desktop, _sources, _from, _to, _quality, _chart) = (reports, desktop, sources, from, to, quality, chart);
        // Só oferece relatórios que fazem sentido para as variáveis escolhidas.
        Kinds = [.. AllKinds.Where(k => sources.Any(s => ReportService.Accepts(k.Value, s.Variable)))];
    }

    public override string Title => "Exportar";
    public override string Subtitle => $"{_from.ToLocalTime():dd/MM/yyyy HH:mm} a {_to.ToLocalTime():dd/MM/yyyy HH:mm}";
    public IReadOnlyList<Option<ReportKind>> Kinds { get; }
    public string Variables => string.Join(Environment.NewLine, _sources.Where(s => ReportService.Accepts(Kind, s.Variable)).Select(s => s.Label));

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Variables))]
    public partial ReportKind Kind { get; set; }

    [ObservableProperty] public partial ExportFormat Format { get; set; } = ExportFormat.Excel;

    [RelayCommand]
    private async Task SaveAsync()
    {
        var (extension, filter) = Format switch
        {
            ExportFormat.Csv => ("csv", "Arquivo CSV (*.csv)|*.csv"),
            ExportFormat.Pdf => ("pdf", "Documento PDF (*.pdf)|*.pdf"),
            _ => ("xlsx", "Planilha do Excel (*.xlsx)|*.xlsx")
        };
        var name = $"{Kinds.First(k => k.Value == Kind).Label} {_from.ToLocalTime():yyyy-MM-dd} a {_to.ToLocalTime():yyyy-MM-dd}.{extension}";
        if (_desktop.AskSave("Salvar arquivo", name, filter) is not { } path) return;
        // A imagem usa recursos da interface, por isso é gerada antes de ir para segundo plano.
        var chart = Format == ExportFormat.Pdf ? _chart() : null;
        var ok = await RunAsync(async () =>
        {
            try
            {
                await _reports.ExportAsync(Kind, _sources, _from, _to, _quality, Format, path, chart);
            }
            catch (System.IO.IOException)
            {
                throw new Domain.DomainException("Não foi possível gravar o arquivo. Se ele estiver aberto em outro programa, feche-o e tente novamente.");
            }
        }, "Arquivo exportado.");
        if (ok) Shell.ClosePanel();
    }
}
