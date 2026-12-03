using Avalonia.Controls;
using MatDesktop;
using ThixSense.Controls;

namespace ThixSense.Pages;

/// <summary>
/// The computers of the account (DESIGN: only when connected; each with last seen and role values, detail with the summary tabs, remove a computer).
/// In work: today the page shows its title and what comes.
/// </summary>
public sealed class DevicesPage : UserControl, ISensePage
{
    public DevicesPage()
    {
        Message.Show("In Arbeit – hier erscheinen alle Computer deines ThixCloud-Kontos mit Temperaturen, Last und ihrem System.", InfoSeverity.Info);
        var surface = new Border { Child = PageLayout.Page("Geräte", "Alle Computer deines Kontos mit ihrem letzten Zustand.", Message) };
        surface.Use(Border.BackgroundProperty, "Mat.Surface");
        Content = surface;
    }

    /// <summary>The message of the page (tests).</summary>
    public InfoBar Message { get; } = new();

    public void Refresh()
    {
    }
}
