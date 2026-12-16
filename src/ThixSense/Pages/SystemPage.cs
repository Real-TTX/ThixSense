using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using MatDesktop;
using ThixSense.Controls;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Pages;

/// <summary>
/// "System": what this computer is made of (HWiNFO's summary) in the tabs of <see cref="SummaryView"/> – only those with data –, and the actions
/// "Bericht kopieren", "Bericht speichern …" (a text report) and "Neu einlesen" (a drive or screen added). The readers never run on the UI thread:
/// while the summary is read (at the app's start, system_profiler takes seconds on a Mac) the page says so and the report waits.
/// </summary>
public sealed class SystemPage : UserControl, ISensePage
{
    private readonly TextBlock _title = new() { Text = "System" };
    private readonly TextBlock _subtitle = new();
    private readonly InfoBar _message = new();
    private readonly SummaryView _summary = new();
    private readonly Border _loading = PageLayout.EmptyState("info", T("Systemdaten werden eingelesen …", "Reading system data …"),
        T("ThixSense fragt das System, woraus dieser Computer besteht. Das dauert einen Moment – die Sensoren laufen schon.",
            "ThixSense asks the system what this computer is made of. This takes a moment – the sensors are already running."));
    private readonly Button _copyButton = PageLayout.Primary("copy", T("Bericht kopieren", "Copy report"));
    private readonly Button _saveButton = PageLayout.Button("save", T("Bericht speichern …", "Save report …"));
    private readonly Button _refreshButton = PageLayout.Button("refresh", T("Neu einlesen", "Read again"));
    private SystemSummary? _shown;

    public SystemPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _copyButton.Click += async (_, _) => await CopyAsync();
        _saveButton.Click += async (_, _) => await SaveAsync();
        _refreshButton.Click += async (_, _) => await RefreshSummaryAsync();
        var body = new Panel { Children = { _summary, _loading } };
        Content = PageLayout.Form(PageLayout.Header(_title, _subtitle), _message, body, new ActionBar { Children = { _copyButton, _saveButton, _refreshButton } });
        SystemInfoService.Changed += (_, _) => Ui.Post(() =>
        {
            if (this.GetVisualRoot() is not null)
            {
                Show();
            }
        });
    }

    public SummaryView Summary => _summary;

    public InfoBar Message => _message;

    public Button CopyButton => _copyButton;

    public Button SaveButton => _saveButton;

    public Button RefreshButton => _refreshButton;

    /// <summary>Whether the page waits for the summary (it is still read).</summary>
    public bool IsLoading => _loading.IsVisible;

    public void Refresh() => Show();

    /// <summary>Writes the report to a path (the save dialog's answer; tests).</summary>
    public bool SaveTo(string path)
    {
        if (_shown is not { } summary)
        {
            _message.Show(T("Die Systemdaten werden noch eingelesen – gleich noch einmal versuchen.", "The system data is still being read – try again in a moment."), InfoSeverity.Info);
            return false;
        }

        try
        {
            ReportService.SaveSystemReport(summary, path);
            _message.Show(F("Der Bericht ist gespeichert: {0}", "The report is saved: {0}", path), InfoSeverity.Success);
            return true;
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
            return false;
        }
    }

    /// <summary>The summary when it is there (never waiting for it), else the note that it is read.</summary>
    private void Show()
    {
        var summary = SystemInfoService.TryGet();
        _shown = summary;
        _loading.IsVisible = summary is null;
        _summary.IsVisible = summary is not null;
        _copyButton.IsEnabled = summary is not null;
        _saveButton.IsEnabled = summary is not null;
        _subtitle.Text = string.Join(" · ", new[]
        {
            summary?.Computer?.Name ?? AppInfo.MachineName,
            string.Join(" ", new[] { summary?.Computer?.Manufacturer, summary?.Computer?.Model }.Where(part => !string.IsNullOrWhiteSpace(part))),
        }.Where(part => part.Length > 0));
        if (summary is not null)
        {
            _summary.Show(summary);
        }
    }

    private async Task CopyAsync()
    {
        if (_shown is not { } summary)
        {
            return;
        }

        await Ui.CopyTextAsync(this, SystemInfoService.Report(summary));
        _message.Show(T("Der Bericht ist in der Zwischenablage.", "The report is on the clipboard."), InfoSeverity.Success);
    }

    private async Task SaveAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = T("Bericht speichern", "Save report"),
            SuggestedFileName = $"{T("ThixSense-Bericht", "ThixSense report")} {AppInfo.MachineName} {AppClock.Now:yyyy-MM-dd}.txt",
            DefaultExtension = "txt",
            FileTypeChoices = [new FilePickerFileType(T("Textdatei", "Text file")) { Patterns = ["*.txt"] }],
            ShowOverwritePrompt = true,
        });
        if (file?.TryGetLocalPath() is { } path)
        {
            SaveTo(path);
        }
    }

    private async Task RefreshSummaryAsync()
    {
        _refreshButton.IsEnabled = false;
        try
        {
            await Task.Run(SystemInfoService.Refresh);
            Show();
            _message.Show(T("Neu eingelesen.", "Read again."), InfoSeverity.Success);
        }
        finally
        {
            _refreshButton.IsEnabled = true;
        }
    }
}
