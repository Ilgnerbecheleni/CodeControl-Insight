using System.ComponentModel;
using System.Globalization;
using CodeControl.Insight.Domain;
using CommunityToolkit.Mvvm.ComponentModel;

namespace CodeControl.Insight.Desktop.Mvvm;

public enum ToastKind
{
    Success,
    Error,
    Info
}

public sealed record ConfirmRequest(string Title, string Message, string Action, bool IsDanger = false);

/// <summary>O que uma tela pode pedir à janela principal, sem conhecê-la.</summary>
public interface IShell
{
    void Toast(string message, ToastKind kind = ToastKind.Success);
    Task<bool> ConfirmAsync(ConfirmRequest request);
    void OpenPanel(PanelViewModel panel);
    void ClosePanel();
    void Navigate(string page, object? argument = null);
    void Report(Exception exception);
}

/// <summary>Mensagens de validação por campo, acessíveis no XAML como <c>Errors[Campo]</c>.</summary>
public sealed class FieldErrors : INotifyPropertyChanged
{
    private Dictionary<string, string> _errors = [];

    public event PropertyChangedEventHandler? PropertyChanged;

    public string? this[string field] => _errors.GetValueOrDefault(field);
    public bool Any => _errors.Count > 0;

    public void Set(IEnumerable<FieldError> errors)
    {
        _errors = errors.GroupBy(e => e.Field).ToDictionary(g => g.Key, g => g.First().Message);
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }

    public void Clear()
    {
        if (Any) Set([]);
    }
}

public abstract partial class ViewModel(IShell shell) : ObservableObject
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    public partial bool IsBusy { get; set; }

    public bool IsIdle => !IsBusy;
    public FieldErrors Errors { get; } = new();
    protected IShell Shell { get; } = shell;

    /// <summary>
    /// Executa uma operação fora da thread da interface e converte falhas em retorno visual: erro de campo
    /// ao lado do campo, regra de negócio em aviso e falha inesperada em mensagem genérica com registro no log.
    /// </summary>
    protected async Task<bool> RunAsync(Func<Task> work, string? success = null)
    {
        if (IsBusy) return false;
        IsBusy = true;
        Errors.Clear();
        try
        {
            await Task.Run(work);
            if (success is not null) Shell.Toast(success);
            return true;
        }
        catch (ValidationException ex)
        {
            Errors.Set(ex.Errors);
            return false;
        }
        catch (DomainException ex)
        {
            Shell.Toast(ex.Message, ToastKind.Error);
            return false;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
        catch (Exception ex)
        {
            Shell.Report(ex);
            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }
}

/// <summary>Página do menu principal.</summary>
public abstract class PageViewModel(IShell shell) : ViewModel(shell)
{
    public abstract string Title { get; }
    public virtual string Subtitle => "";
    public virtual Task EnterAsync(object? argument) => Task.CompletedTask;
    public virtual void Leave() { }

    /// <summary>Chamado duas vezes por segundo enquanto a página está visível.</summary>
    public virtual void Tick(DateTime nowUtc) { }
}

/// <summary>Painel lateral de edição ou detalhes.</summary>
public abstract class PanelViewModel(IShell shell) : ViewModel(shell)
{
    public abstract string Title { get; }
    public virtual string Subtitle => "";
    public virtual double Width => 440;
    public virtual void Tick(DateTime nowUtc) { }
    public virtual void Closed() { }
}

/// <summary>Lê campos numéricos digitados em português e acumula os erros por campo.</summary>
public sealed class FormReader
{
    private static readonly CultureInfo Culture = CultureInfo.GetCultureInfo("pt-BR");
    private readonly List<FieldError> _errors = [];

    public double Number(string field, string? text) => Optional(field, text) ?? Missing(field);

    public double? Optional(string field, string? text)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0) return null;
        // Aceita ponto como separador decimal quando não há vírgula, porque é comum em teclados numéricos.
        if (!text.Contains(',') && text.Count(c => c == '.') == 1 && text.Length - text.IndexOf('.') - 1 != 3) text = text.Replace('.', ',');
        if (double.TryParse(text, NumberStyles.Number, Culture, out var value) && double.IsFinite(value)) return value;
        _errors.Add(new(field, "Digite um número válido."));
        return null;
    }

    public int Integer(string field, string? text)
    {
        var value = Number(field, text);
        if (value == Math.Truncate(value) && Math.Abs(value) < int.MaxValue) return (int)value;
        _errors.Add(new(field, "Digite um número inteiro."));
        return 0;
    }

    public void Add(string field, string message) => _errors.Add(new(field, message));

    public void ThrowIfInvalid()
    {
        if (_errors.Count > 0) throw new ValidationException(_errors);
    }

    private double Missing(string field)
    {
        if (_errors.All(e => e.Field != field)) _errors.Add(new(field, "Preencha este campo."));
        return 0;
    }

    public static string Text(double? value) => value?.ToString("0.######", Culture) ?? "";
}
