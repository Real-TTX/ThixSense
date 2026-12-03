using Avalonia.Controls;
using MatDesktop;
using ThixSense.Controls;

namespace ThixSense.Pages;

/// <summary>
/// The sensor table (DESIGN: toolbar with search, filters and sort, grouped by hardware, Aktuell / Minimum / Maximum / Durchschnitt with a sparkline, the sensor detail with Verlauf, Einstellungen and Warnung).
/// In work: today the page shows its title and what comes.
/// </summary>
public sealed class SensorsPage : UserControl, ISensePage
{
    public SensorsPage()
    {
        Message.Show("In Arbeit – hier erscheint die Tabelle aller Sensoren, gruppiert nach Hardware, mit Suche, Filtern, Statistik zurücksetzen und der Kompaktansicht.", InfoSeverity.Info);
        var surface = new Border { Child = PageLayout.Page("Sensoren", "Jeder Sensor mit aktuellem Wert, Minimum, Maximum und Durchschnitt.", Message) };
        surface.Use(Border.BackgroundProperty, "Mat.Surface");
        Content = surface;
    }

    /// <summary>The message of the page (tests).</summary>
    public InfoBar Message { get; } = new();

    public void Refresh()
    {
    }
}
