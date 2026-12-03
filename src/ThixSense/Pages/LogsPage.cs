using Avalonia.Controls;
using MatDesktop;
using ThixSense.Controls;

namespace ThixSense.Pages;

/// <summary>
/// The logs (DESIGN: list with toolbar, the running log on top, Protokoll starten, Ordner öffnen; LogForm with tabs Diagramm, Statistik, Allgemein).
/// In work: today the page shows its title and what comes.
/// </summary>
public sealed class LogsPage : UserControl, ISensePage
{
    public LogsPage()
    {
        Message.Show("In Arbeit – hier erscheinen deine Protokolle mit Diagramm und Statistik; starten, exportieren und löschen.", InfoSeverity.Info);
        var surface = new Border { Child = PageLayout.Page("Protokolle", "Sensorwerte über die Zeit als CSV – mit Diagramm und Statistik.", Message) };
        surface.Use(Border.BackgroundProperty, "Mat.Surface");
        Content = surface;
    }

    /// <summary>The message of the page (tests).</summary>
    public InfoBar Message { get; } = new();

    public void Refresh()
    {
    }
}
