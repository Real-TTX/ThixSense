using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using MatDesktop;

namespace ThixSense.Controls;

/// <summary>
/// The toolbar above every list (UI rule: always above it): the search, a filter (and more of them, <see cref="AddFilter"/>), switches of the
/// page (<see cref="AddToggle"/>, <see cref="AddExtra"/>) and the sort order at the end. <see cref="Changed"/> tells the page to show the list
/// again. Several on one page work: nothing is static.
/// </summary>
public sealed class ListToolbar : WrapPanel
{
    private readonly TextBox _search;
    private readonly ComboBox? _filter;
    private readonly ComboBox? _sort;
    private bool _quiet;

    public ListToolbar(string searchWatermark, IReadOnlyList<string>? filters = null, IReadOnlyList<string>? sorts = null)
    {
        Orientation = Orientation.Horizontal;
        Margin = new Thickness(0, 0, 0, 12);
        _search = new TextBox { Width = 260, Watermark = searchWatermark, Theme = Ui.Theme("MatSearchBox") };
        AutomationProperties.SetName(_search, searchWatermark);
        _search.TextChanged += (_, _) => RaiseChanged();
        Add(_search);
        if (filters is { Count: > 0 })
        {
            _filter = Choice("Filter", filters, 170);
            Add(_filter);
        }

        if (sorts is { Count: > 0 })
        {
            _sort = Choice(T("Sortierung", "Sort order"), sorts, 180);
            Add(_sort);
        }
    }

    /// <summary>Search, filter or sort changed.</summary>
    public event EventHandler? Changed;

    public TextBox Search => _search;

    public ComboBox? Filter => _filter;

    public ComboBox? Sort => _sort;

    public string SearchText => (_search.Text ?? "").Trim();

    public int FilterIndex
    {
        get => Math.Max(0, _filter?.SelectedIndex ?? 0);
        set
        {
            if (_filter is not null)
            {
                _filter.SelectedIndex = value;
            }
        }
    }

    public int SortIndex
    {
        get => Math.Max(0, _sort?.SelectedIndex ?? 0);
        set
        {
            if (_sort is not null)
            {
                _sort.SelectedIndex = value;
            }
        }
    }

    /// <summary>True when the text contains the search (any of <paramref name="values"/>, ignoring case).</summary>
    public bool Matches(params string?[] values)
    {
        var search = SearchText;
        return search.Length == 0 || values.Any(value => value?.Contains(search, StringComparison.CurrentCultureIgnoreCase) == true);
    }

    /// <summary>One more filter (before the sort order): its name for screen readers and its choices; the first is "all".</summary>
    public ComboBox AddFilter(string name, IReadOnlyList<string> choices, double minWidth = 170)
    {
        var box = Choice(name, choices, minWidth);
        Insert(box);
        return box;
    }

    /// <summary>A switch of the page ("Nur Favoriten"): before the sort order, or after it (<paramref name="afterSort"/>: a second line of switches).</summary>
    public CheckBox AddToggle(string text, bool afterSort = false)
    {
        var toggle = new CheckBox { Content = text, VerticalAlignment = VerticalAlignment.Center };
        toggle.IsCheckedChanged += (_, _) => RaiseChanged();
        if (afterSort)
        {
            AddExtra(toggle);
        }
        else
        {
            Insert(toggle);
        }

        return toggle;
    }

    /// <summary>
    /// New choices for a filter (the hardware of a new catalog) that keep the chosen one when it is still there (else the first, "all"); raises
    /// <see cref="Changed"/> only when the choice changed.
    /// </summary>
    public void SetChoices(ComboBox box, IReadOnlyList<string> choices)
    {
        var chosen = box.SelectedItem as string;
        if (box.ItemsSource is IReadOnlyList<string> current && current.SequenceEqual(choices))
        {
            return;
        }

        _quiet = true;
        try
        {
            box.ItemsSource = choices;
            var index = chosen is null ? 0 : Math.Max(0, choices.ToList().IndexOf(chosen));
            box.SelectedIndex = index;
        }
        finally
        {
            _quiet = false;
        }

        if (box.SelectedItem as string != chosen)
        {
            RaiseChanged();
        }
    }

    /// <summary>A switch or button of the page's own (a toggle "Nach Stack gruppieren", a refresh button), at the end.</summary>
    public void AddExtra(Control control)
    {
        Add(control);
        control.VerticalAlignment = VerticalAlignment.Center;
    }

    /// <summary>Raises <see cref="Changed"/> (a page's extra switch changed).</summary>
    public void RaiseChanged()
    {
        if (!_quiet)
        {
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    private ComboBox Choice(string name, IReadOnlyList<string> choices, double minWidth)
    {
        var box = new ComboBox { MinWidth = minWidth, MaxWidth = 280, ItemsSource = choices, SelectedIndex = 0 };
        AutomationProperties.SetName(box, name);
        ToolTip.SetTip(box, name);
        box.SelectionChanged += (_, _) => RaiseChanged();
        return box;
    }

    private void Add(Control control)
    {
        control.Margin = new Thickness(0, 0, 10, 6);
        Children.Add(control);
    }

    /// <summary>Before the sort order (it stays last).</summary>
    private void Insert(Control control)
    {
        control.Margin = new Thickness(0, 0, 10, 6);
        var index = _sort is null ? Children.Count : Children.IndexOf(_sort);
        Children.Insert(index < 0 ? Children.Count : index, control);
    }
}
