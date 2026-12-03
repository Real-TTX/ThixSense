using Avalonia.Controls;
using MatDesktop;
using ThixSense.Controls;

namespace ThixSense.Pages;

/// <summary>
/// The alerts (DESIGN: list with toolbar and AlertForm: sensor by role or of this computer, comparison, threshold in the shown unit, duration, pause, actions).
/// In work: today the page shows its title and what comes.
/// </summary>
public sealed class AlertsPage : UserControl, ISensePage
{
    public AlertsPage()
    {
        Message.Show("In Arbeit – hier legst du Warnungen an: ein Sensor, ein Schwellwert, eine Dauer – ThixSense meldet sich, wenn es so weit ist.", InfoSeverity.Info);
        var surface = new Border { Child = PageLayout.Page("Warnungen", "Regeln, die melden, wenn ein Wert zu hoch oder zu niedrig ist.", Message) };
        surface.Use(Border.BackgroundProperty, "Mat.Surface");
        Content = surface;
    }

    /// <summary>The message of the page (tests).</summary>
    public InfoBar Message { get; } = new();

    public void Refresh()
    {
    }
}
