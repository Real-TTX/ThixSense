using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using MatDesktop;

namespace ThixSense.Controls;

/// <summary>
/// A number as a card (the stat tile of the data-viz method): a label with its icon (and a quiet word at the right of it, <see cref="Aside"/>), the
/// value large – or several values large side by side, each with its caption under it (<see cref="SetFigures"/>) –, a line that explains it
/// (optionally with an icon in a state colour) and room for one more control under it (a progress bar, a sparkline). With a handler of
/// <see cref="Clicked"/> the tile acts like a button (pointer and Enter). Updating the values in place never builds the tile anew.
/// </summary>
public sealed class StatTile : Border
{
    private readonly TextBlock _label = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _aside = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, IsVisible = false };
    private readonly TextBlock _value = new() { FontSize = 24, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis, FontFeatures = Ui.TabularFigures };
    private readonly StackPanel _figures = new() { Orientation = Orientation.Horizontal, Spacing = 28, IsVisible = false };
    // one line, so every tile of a row has the same height (the names of 51 stacks would wrap); the whole line is the tool tip
    private readonly TextBlock _detail = new() { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, FontFeatures = Ui.TabularFigures };
    private readonly MatIcon _detailIcon = new() { Size = 14, IsVisible = false, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 1, 6, 0) };
    private readonly WrapPanel _facts = new() { IsVisible = false, Margin = new Thickness(0, 4, 0, 0) };
    private readonly ContentControl _extra = new() { IsVisible = false, Margin = new Thickness(0, 6, 0, 0) };
    private readonly DockPanel _detailLine;
    private readonly bool _compact;
    private EventHandler? _clicked;

    /// <summary>A tile with its icon and label; <paramref name="compact"/> is a smaller one (for a row of many numbers).</summary>
    public StatTile(string icon, string label, bool compact = false)
    {
        _compact = compact;
        this.Themed("MatCard");
        Padding = compact ? new Thickness(14, 10) : new Thickness(MatTokens.Size.Space4, 14);
        _label.Text = label;
        _label.Themed("MatText.Muted");
        _label.TextWrapping = TextWrapping.NoWrap;
        _aside.Themed("MatText.Faint");
        _aside.TextWrapping = TextWrapping.NoWrap;
        _aside.Margin = new Thickness(12, 0, 0, 0);
        _value.FontSize = compact ? 20 : 24;
        _value.Use(TextBlock.ForegroundProperty, "Mat.Text");
        _detail.Themed("MatText.Muted");
        _detail.TextWrapping = TextWrapping.NoWrap; // after the theme: MatText.Muted wraps
        _detail.FontSize = MatTokens.Type.FsXs;
        var headerIcon = new MatIcon { Icon = icon, Size = 14, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 6, 0) }.Use(MatIcon.ForegroundProperty, "Mat.TextMuted");
        // the label keeps its words; the quiet word at the right is shortened when the tile is narrow
        var header = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*") };
        header.Children.Add(headerIcon);
        Grid.SetColumn(_label, 1);
        header.Children.Add(_label);
        _aside.HorizontalAlignment = HorizontalAlignment.Right;
        Grid.SetColumn(_aside, 2);
        header.Children.Add(_aside);
        _detailLine = new DockPanel { Children = { _detailIcon, _detail } };
        DockPanel.SetDock(_detailIcon, Dock.Left);
        _detailLine.IsVisible = false;
        Child = new StackPanel { Spacing = compact ? 2 : 4, Children = { header, _value, _figures, _detailLine, _facts, _extra } };
    }

    /// <summary>
    /// A click on the tile (or Enter while it has the focus): the tile becomes focusable and shows the hand. Several handlers work like on
    /// any event.
    /// </summary>
    public event EventHandler? Clicked
    {
        add
        {
            _clicked += value;
            Focusable = true;
            Cursor = new Cursor(StandardCursorType.Hand);
        }

        remove => _clicked -= value;
    }

    public string Label => _label.Text ?? "";

    /// <summary>A quiet word at the right of the label (the name of the hardware).</summary>
    public string Aside
    {
        get => _aside.Text ?? "";
        set
        {
            _aside.Text = value;
            _aside.IsVisible = value.Length > 0 && value != Label;
            ToolTip.SetTip(_aside, value.Length > 24 ? value : null);
        }
    }

    public string Value
    {
        get => _value.Text ?? "";
        set
        {
            _value.Text = value;
            UpdateName();
        }
    }

    public string Detail
    {
        get => _detail.Text ?? "";
        set => SetDetail(value);
    }

    /// <summary>The figures shown (value and caption), when <see cref="SetFigures"/> set them.</summary>
    public IReadOnlyList<(string Value, string Caption)> Figures { get; private set; } = [];

    /// <summary>A control under the detail (a progress bar, a sparkline), or null.</summary>
    public Control? Extra
    {
        get => _extra.Content as Control;
        set
        {
            _extra.Content = value;
            _extra.IsVisible = value is not null;
        }
    }

    /// <summary>
    /// Several values large side by side, each with its caption under it ("54 °C" Temperatur, "12 %" Last) instead of the one value. The same count
    /// again only changes the texts (a live tile updates in place).
    /// </summary>
    public void SetFigures(IReadOnlyList<(string Value, string Caption)> figures)
    {
        Figures = figures;
        _value.IsVisible = figures.Count == 0;
        _figures.IsVisible = figures.Count > 0;
        if (_figures.Children.Count != figures.Count)
        {
            _figures.Children.Clear();
            foreach (var _ in figures)
            {
                var number = new TextBlock { FontSize = _compact ? 20 : 26, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis }
                    .Use(TextBlock.ForegroundProperty, "Mat.Text");
                number.FontFeatures = Ui.TabularFigures;
                var caption = new TextBlock { FontSize = MatTokens.Type.FsXs, TextTrimming = TextTrimming.CharacterEllipsis }.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
                _figures.Children.Add(new StackPanel { Spacing = 0, Children = { number, caption } });
            }
        }

        for (var index = 0; index < figures.Count; index++)
        {
            var figure = (StackPanel)_figures.Children[index];
            ((TextBlock)figure.Children[0]).Text = figures[index].Value;
            ((TextBlock)figure.Children[1]).Text = figures[index].Caption;
        }

        UpdateName();
    }

    /// <summary>The small facts under the values ("Leistung 71,9 W", "Takt 4.006 MHz"), as many in a line as fit; the same count again only changes the texts.</summary>
    public IReadOnlyList<(string Label, string Value)> Facts { get; private set; } = [];

    /// <summary>Sets the small facts (label muted, value in the text colour, figures of equal width).</summary>
    public void SetFacts(IReadOnlyList<(string Label, string Value)> facts)
    {
        Facts = facts;
        _facts.IsVisible = facts.Count > 0;
        if (_facts.Children.Count != facts.Count)
        {
            _facts.Children.Clear();
            foreach (var _ in facts)
            {
                var label = new TextBlock { FontSize = MatTokens.Type.FsXs, VerticalAlignment = VerticalAlignment.Center }.Use(TextBlock.ForegroundProperty, "Mat.TextMuted");
                var value = new TextBlock { FontSize = MatTokens.Type.FsXs, FontWeight = FontWeight.SemiBold, FontFeatures = Ui.TabularFigures, VerticalAlignment = VerticalAlignment.Center }
                    .Use(TextBlock.ForegroundProperty, "Mat.Text");
                _facts.Children.Add(new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, Margin = new Thickness(0, 1, 16, 1), Children = { label, value } });
            }
        }

        for (var index = 0; index < facts.Count; index++)
        {
            var fact = (StackPanel)_facts.Children[index];
            ((TextBlock)fact.Children[0]).Text = facts[index].Label;
            ((TextBlock)fact.Children[1]).Text = facts[index].Value;
        }
    }

    /// <summary>The line under the value; with an icon in a theme colour (<c>Mat.SuccessText</c>) when given.</summary>
    public void SetDetail(string text, string? icon = null, string? iconColor = null)
    {
        _detail.Text = text;
        _detail.IsVisible = text.Length > 0;
        _detailLine.IsVisible = text.Length > 0 || icon is not null;
        ToolTip.SetTip(_detail, text.Length > 0 ? text : null);
        _detailIcon.IsVisible = icon is not null;
        _detailIcon.Icon = icon;
        _detailIcon.Use(MatIcon.ForegroundProperty, iconColor ?? "Mat.TextMuted");
        UpdateName();
    }

    /// <summary>Acts like a click (tests, Enter).</summary>
    public void Click() => _clicked?.Invoke(this, EventArgs.Empty);

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_clicked is not null && e.InitialPressMouseButton == MouseButton.Left)
        {
            e.Handled = true;
            Click();
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (_clicked is not null && e.Key is Key.Enter or Key.Space)
        {
            e.Handled = true;
            Click();
        }
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        if (_clicked is not null)
        {
            this.Use(BorderBrushProperty, "Mat.BorderStrong");
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_clicked is not null)
        {
            this.Use(BorderBrushProperty, "Mat.Border");
        }
    }

    private void UpdateName()
    {
        var value = Figures.Count > 0 ? string.Join(", ", Figures.Select(figure => $"{figure.Caption} {figure.Value}")) : Value;
        AutomationProperties.SetName(this, string.Join(" ", new[] { Label, value, Detail }.Where(part => part.Length > 0)));
    }
}
