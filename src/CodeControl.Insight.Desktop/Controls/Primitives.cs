using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace CodeControl.Insight.Desktop.Controls;

public sealed class Icon : Control
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(nameof(Data), typeof(Geometry), typeof(Icon));

    public Geometry? Data
    {
        get => (Geometry?)GetValue(DataProperty);
        set => SetValue(DataProperty, value);
    }
}

/// <summary>Ícone opcional de botões e menus.</summary>
public static class Glyph
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.RegisterAttached("Data", typeof(Geometry), typeof(Glyph));
    public static Geometry? GetData(DependencyObject o) => (Geometry?)o.GetValue(DataProperty);
    public static void SetData(DependencyObject o, Geometry? value) => o.SetValue(DataProperty, value);
}

/// <summary>Texto de exemplo em campos vazios e ligação de senha com o ViewModel.</summary>
public static class Input
{
    public static readonly DependencyProperty PlaceholderProperty = DependencyProperty.RegisterAttached("Placeholder", typeof(string), typeof(Input));
    public static string? GetPlaceholder(DependencyObject o) => (string?)o.GetValue(PlaceholderProperty);
    public static void SetPlaceholder(DependencyObject o, string? value) => o.SetValue(PlaceholderProperty, value);

    public static readonly DependencyProperty IsEmptyProperty = DependencyProperty.RegisterAttached("IsEmpty", typeof(bool), typeof(Input), new PropertyMetadata(true));
    public static bool GetIsEmpty(DependencyObject o) => (bool)o.GetValue(IsEmptyProperty);
    public static void SetIsEmpty(DependencyObject o, bool value) => o.SetValue(IsEmptyProperty, value);

    public static readonly DependencyProperty TrackProperty = DependencyProperty.RegisterAttached("Track", typeof(bool), typeof(Input), new PropertyMetadata(OnTrackChanged));
    public static bool GetTrack(DependencyObject o) => (bool)o.GetValue(TrackProperty);
    public static void SetTrack(DependencyObject o, bool value) => o.SetValue(TrackProperty, value);

    public static readonly DependencyProperty PasswordProperty = DependencyProperty.RegisterAttached("Password", typeof(string), typeof(Input),
        new FrameworkPropertyMetadata("", FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, OnPasswordChanged));
    public static string GetPassword(DependencyObject o) => (string)o.GetValue(PasswordProperty);
    public static void SetPassword(DependencyObject o, string value) => o.SetValue(PasswordProperty, value);

    private static void OnTrackChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        switch (d)
        {
            case TextBox text:
                text.TextChanged += (_, _) => SetIsEmpty(text, text.Text.Length == 0);
                break;
            case PasswordBox password:
                password.PasswordChanged += (_, _) =>
                {
                    SetIsEmpty(password, password.Password.Length == 0);
                    if (GetPassword(password) != password.Password) SetPassword(password, password.Password);
                };
                break;
        }
    }

    private static void OnPasswordChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is PasswordBox box && box.Password != (string?)e.NewValue) box.Password = (string?)e.NewValue ?? "";
    }
}

public sealed class FormField : ContentControl
{
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(nameof(Label), typeof(string), typeof(FormField), new PropertyMetadata("", OnLabelChanged));
    public static readonly DependencyProperty HelpProperty = DependencyProperty.Register(nameof(Help), typeof(string), typeof(FormField));
    public static readonly DependencyProperty ErrorProperty = DependencyProperty.Register(nameof(Error), typeof(string), typeof(FormField));
    public static readonly DependencyProperty IsRequiredProperty = DependencyProperty.Register(nameof(IsRequired), typeof(bool), typeof(FormField));

    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public string? Help { get => (string?)GetValue(HelpProperty); set => SetValue(HelpProperty, value); }
    public string? Error { get => (string?)GetValue(ErrorProperty); set => SetValue(ErrorProperty, value); }
    public bool IsRequired { get => (bool)GetValue(IsRequiredProperty); set => SetValue(IsRequiredProperty, value); }

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        Describe();
    }

    private static void OnLabelChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((FormField)d).Describe();

    // O leitor de tela anuncia o rótulo ao focar o campo.
    private void Describe()
    {
        if (Content is DependencyObject content && content.ReadLocalValue(System.Windows.Automation.AutomationProperties.NameProperty) == DependencyProperty.UnsetValue)
            System.Windows.Automation.AutomationProperties.SetName(content, Label);
    }
}

public sealed class EmptyState : ContentControl
{
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(nameof(Glyph), typeof(Geometry), typeof(EmptyState));
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(string), typeof(EmptyState));
    public static readonly DependencyProperty MessageProperty = DependencyProperty.Register(nameof(Message), typeof(string), typeof(EmptyState));

    public Geometry? Glyph { get => (Geometry?)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public string? Title { get => (string?)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string? Message { get => (string?)GetValue(MessageProperty); set => SetValue(MessageProperty, value); }
}

public enum StatusKind
{
    Neutral,
    Good,
    Warning,
    Danger
}

public sealed class StatusPill : Control
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(nameof(Text), typeof(string), typeof(StatusPill));
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(StatusKind), typeof(StatusPill));

    public string? Text { get => (string?)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public StatusKind Kind { get => (StatusKind)GetValue(KindProperty); set => SetValue(KindProperty, value); }
}

/// <summary>Cartão clicável de variável. O DataContext é um VariableItem.</summary>
public sealed class VariableCard : Button;
