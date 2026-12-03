using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;

namespace ThixSense.Controls;

public enum InfoSeverity
{
    Info,
    Success,
    Warning,
    Error,
}

/// <summary>
/// A message in a tinted box with an icon (results, hints, errors without a field), like MatUi's alert (mat-alert): the
/// tint of the state behind it, the icon in the text colour of the state, the message in the text colour, and optionally one action at the right
/// ("Einrichten …"). Hidden until shown.
/// </summary>
public sealed class InfoBar : Border
{
    private readonly MatIcon _icon = new() { Size = 18, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 10, 0) };
    private readonly SelectableTextBlock _text = new() { TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button _action = new() { IsVisible = false, Margin = new Thickness(14, -4, 0, -4), VerticalAlignment = VerticalAlignment.Center };
    private Action? _run;

    public InfoBar()
    {
        IsVisible = false;
        this.Use(CornerRadiusProperty, "Mat.Radius");
        Padding = new Thickness(MatTokens.Size.Space4, MatTokens.Size.Space3);
        Margin = new Thickness(0, 0, 0, 12);
        _text.Use(SelectableTextBlock.ForegroundProperty, "Mat.Text");
        _action.Click += (_, _) => _run?.Invoke();
        var dock = new DockPanel();
        DockPanel.SetDock(_icon, Dock.Left);
        DockPanel.SetDock(_action, Dock.Right);
        dock.Children.Add(_icon);
        dock.Children.Add(_action);
        dock.Children.Add(_text);
        Child = dock;
    }

    /// <summary>The message shown (tests).</summary>
    public string? Text => _text.Text;

    /// <summary>The button of the action (hidden without one).</summary>
    public Button ActionButton => _action;

    public InfoSeverity Severity { get; private set; }

    public void Show(string message, InfoSeverity severity) => Show(message, severity, null, null);

    /// <summary>The message with an action at the right (<paramref name="actionText"/>, <paramref name="icon"/>).</summary>
    public void Show(string message, InfoSeverity severity, string? actionText, Action? action, string icon = "arrow-right")
    {
        var (state, iconName) = severity switch
        {
            InfoSeverity.Success => ("Success", "check-circle"),
            InfoSeverity.Warning => ("Warning", "alert"),
            InfoSeverity.Error => ("Danger", "x-circle"),
            _ => ("Info", "info"),
        };
        Severity = severity;
        this.Use(BackgroundProperty, $"Mat.{state}Bg");
        _icon.Use(MatIcon.ForegroundProperty, $"Mat.{state}Text");
        _icon.Icon = iconName;
        _text.Text = message;
        _run = action;
        _action.IsVisible = actionText is not null && action is not null;
        _action.Content = new IconLabel { Icon = icon, Text = actionText ?? "" };
        AutomationProperties.SetName(_action, actionText);
        IsVisible = true;
    }

    public void Hide() => IsVisible = false;
}
