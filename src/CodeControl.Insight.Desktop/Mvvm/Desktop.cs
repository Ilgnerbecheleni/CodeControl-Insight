using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Win32;

namespace CodeControl.Insight.Desktop.Mvvm;

/// <summary>Diálogos e área de transferência do Windows, isolados para que os ViewModels não dependam deles.</summary>
public interface IDesktop
{
    string? AskSave(string title, string fileName, string filter);
    string? AskOpen(string title, string filter);
    string? AskFolder(string title);
    bool Copy(string text);
    void OpenFolder(string path);
    void Restart(string arguments);
}

public sealed class WindowsDesktop : IDesktop
{
    public string? AskSave(string title, string fileName, string filter)
    {
        var dialog = new SaveFileDialog { Title = title, FileName = fileName, Filter = filter, AddExtension = true };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public string? AskOpen(string title, string filter)
    {
        var dialog = new OpenFileDialog { Title = title, Filter = filter };
        return dialog.ShowDialog() == true ? dialog.FileName : null;
    }

    public string? AskFolder(string title)
    {
        var dialog = new OpenFolderDialog { Title = title };
        return dialog.ShowDialog() == true ? dialog.FolderName : null;
    }

    public bool Copy(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (ExternalException)
        {
            return false; // outro programa está usando a área de transferência
        }
    }

    public void OpenFolder(string path)
    {
        System.IO.Directory.CreateDirectory(path);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true });
    }

    public void Restart(string arguments) => ((App)WpfApplication.Current).Restart(arguments);
}
