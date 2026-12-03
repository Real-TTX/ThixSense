using Avalonia.Controls;
using Avalonia.Platform.Storage;
using MatDesktop;
using ThixSense.Controls;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;

namespace ThixSense.Pages;

/// <summary>
/// "System": what this computer is made of (HWiNFO's summary) in the tabs of <see cref="SummaryView"/> – only those with data –, and the actions
/// "Bericht kopieren", "Bericht speichern …" (a text report) and "Neu einlesen" (a drive or screen added; the readers run off the UI thread).
/// </summary>
public sealed class SystemPage : UserControl, ISensePage
{
    private readonly TextBlock _title = new() { Text = "System" };
    private readonly TextBlock _subtitle = new();
    private readonly InfoBar _message = new();
    private readonly SummaryView _summary = new();
    private readonly Button _copyButton = PageLayout.Primary("copy", "Bericht kopieren");
    private readonly Button _saveButton = PageLayout.Button("save", "Bericht speichern …");
    private readonly Button _refreshButton = PageLayout.Button("refresh", "Neu einlesen");


    public SystemPage()
    {
        this.Use(BackgroundProperty, "Mat.Surface");
        _copyButton.Click += async (_, _) => await CopyAsync();
        _saveButton.Click += async (_, _) => await SaveAsync();
        _refreshButton.Click += async (_, _) => await RefreshSummaryAsync();
        Content = PageLayout.Form(PageLayout.Header(_title, _subtitle), _message, _summary, new ActionBar { Children = { _copyButton, _saveButton, _refreshButton } });
    }

    public SummaryView Summary => _summary;

    public InfoBar Message => _message;

    public Button CopyButton => _copyButton;

    public Button SaveButton => _saveButton;

    public Button RefreshButton => _refreshButton;

    public void Refresh() => Show();

    /// <summary>Writes the report to a path (the save dialog's answer; tests).</summary>
    public bool SaveTo(string path)
    {
        try
        {
            ReportService.SaveSystemReport(SystemInfoService.Get(), path);
            _message.Show($"Der Bericht ist gespeichert: {path}", InfoSeverity.Success);
            return true;
        }
        catch (BusinessException exception)
        {
            _message.Show(exception.Message, InfoSeverity.Error);
            return false;
        }
    }

    private void Show()
    {
        var summary = SystemInfoService.Get();
        _subtitle.Text = string.Join(" · ", new[]
        {
            summary.Computer?.Name ?? AppInfo.MachineName,
            string.Join(" ", new[] { summary.Computer?.Manufacturer, summary.Computer?.Model }.Where(part => !string.IsNullOrWhiteSpace(part))),
        }.Where(part => part.Length > 0));
        _summary.Show(summary);
    }

    private async Task CopyAsync()
    {
        await Ui.CopyTextAsync(this, SystemInfoService.Report(SystemInfoService.Get()));
        _message.Show("Der Bericht ist in der Zwischenablage.", InfoSeverity.Success);
    }

    private async Task SaveAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Bericht speichern",
            SuggestedFileName = $"ThixSense-Bericht {AppInfo.MachineName} {AppClock.Now:yyyy-MM-dd}.txt",
            DefaultExtension = "txt",
            FileTypeChoices = [new FilePickerFileType("Textdatei") { Patterns = ["*.txt"] }],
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
            _message.Show("Neu eingelesen.", InfoSeverity.Success);
        }
        finally
        {
            _refreshButton.IsEnabled = true;
        }
    }
}
