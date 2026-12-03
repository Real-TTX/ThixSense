using Avalonia.Controls;
using MatDesktop;
using ThixSense.Controls;

namespace ThixSense.Pages;

/// <summary>
/// The system summary (DESIGN: tabs Übersicht, Prozessor, Grafik, Speicher, Mainboard, Laufwerke, Netzwerk, Betriebssystem; Bericht kopieren / speichern).
/// In work: today the page shows its title and what comes.
/// </summary>
public sealed class SystemPage : UserControl, ISensePage
{
    public SystemPage()
    {
        Message.Show("In Arbeit – hier erscheint die Systemübersicht mit Prozessor, Grafik, Speicher, Mainboard, Laufwerken, Netzwerk und Betriebssystem – und der Bericht zum Kopieren.", InfoSeverity.Info);
        var surface = new Border { Child = PageLayout.Page("System", "Woraus dieser Computer besteht.", Message) };
        surface.Use(Border.BackgroundProperty, "Mat.Surface");
        Content = surface;
    }

    /// <summary>The message of the page (tests).</summary>
    public InfoBar Message { get; } = new();

    public void Refresh()
    {
    }
}
