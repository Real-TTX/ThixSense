using Avalonia.Controls;
using MatDesktop;
using ThixSense.Controls;

namespace ThixSense.Pages;

/// <summary>
/// The overview (DESIGN: tiles for CPU, GPU, memory, drives, network and battery with the role values and a sparkline, the favourites below, a hint when the source is limited).
/// In work: today the page shows its title and what comes.
/// </summary>
public sealed class OverviewPage : UserControl, ISensePage
{
    public OverviewPage()
    {
        Message.Show("In Arbeit – hier erscheinen Kacheln für Prozessor, Grafikkarte, Arbeitsspeicher, Laufwerke, Netzwerk und Akku mit ihren Verläufen und darunter deine Favoriten.", InfoSeverity.Info);
        var surface = new Border { Child = PageLayout.Page("Übersicht", "Die wichtigsten Werte dieses Computers auf einen Blick.", Message) };
        surface.Use(Border.BackgroundProperty, "Mat.Surface");
        Content = surface;
    }

    /// <summary>The message of the page (tests).</summary>
    public InfoBar Message { get; } = new();

    public void Refresh()
    {
    }
}
