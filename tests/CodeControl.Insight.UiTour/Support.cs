using System.Diagnostics;
using CodeControl.Insight.Application.Abstractions;
using CodeControl.Insight.Desktop.Mvvm;

namespace CodeControl.Insight.UiTour;

public sealed class BindingErrors : TraceListener
{
    private readonly List<string> _messages = [];

    public IReadOnlyList<string> Take()
    {
        var copy = _messages.Distinct().ToList();
        _messages.Clear();
        return copy;
    }

    public override void Write(string? message) { }
    public override void WriteLine(string? message) => _messages.Add(message ?? "");
}

/// <summary>Substitui os diálogos do Windows: tudo é salvo na pasta de saída.</summary>
public sealed class FakeDesktop(string folder) : IDesktop
{
    public string? NextFile { get; set; }
    public List<string> Restarts { get; } = [];

    public string? AskSave(string title, string fileName, string filter) => NextFile = Path.Combine(folder, fileName.Replace(':', '-'));
    public string? AskOpen(string title, string filter) => NextFile;
    public string? AskFolder(string title) => folder;
    public bool Copy(string text) => true;
    public void OpenFolder(string path) { }
    public void Restart(string arguments) => Restarts.Add(arguments);
}

/// <summary>Somente para o passeio no Wine. Não é usado pelo aplicativo nem no Windows.</summary>
public sealed class WineHasher : IPasswordHasher
{
    public string Hash(string password) => "wine:" + password;
    public bool Verify(string password, string hash) => hash == Hash(password);
}
