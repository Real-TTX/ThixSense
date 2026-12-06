using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using MatDesktop;
using ThixSense.Controls;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;
using ThixSense.Core.Models;
using ThixSense.Dialogs;

namespace ThixSense.Pages;

/// <summary>
/// The tabs of the settings that belong to the sensors: the interval, the history and the compact view at the start (Allgemein), the compact
/// view, the tray / menu bar, the logs and the source with the sensor service of Windows. Every change goes through the business layer
/// (SettingsService, SensorPreferenceService, SensorServiceManager).
/// </summary>
public partial class SettingsPage
{
    /// <summary>What the sensor service shows now (tests).</summary>
    public SensorServiceStatus? ServiceStatus { get; private set; }

    /// <summary>The source facts of the tab Sensoren (tests).</summary>
    public MatFacts SourceFactsView => SourceFacts;

    private void WireSensorSettings()
    {
        PollingChoice.SelectionChanged += (_, _) => Apply(() =>
            SettingsService.Update(settings => settings with { PollingIntervalMs = ValueOf(PollingChoice, settings.PollingIntervalMs) }));
        HistoryChoice.SelectionChanged += (_, _) => Apply(() =>
            SettingsService.Update(settings => settings with { HistoryMinutes = ValueOf(HistoryChoice, settings.HistoryMinutes) }));
        CompactAtStartSwitch.IsCheckedChanged += (_, _) => Apply(() =>
            SettingsService.Update(settings => settings with { OpenCompactAtStart = CompactAtStartSwitch.IsChecked == true }));

        CompactTopSwitch.IsCheckedChanged += (_, _) => Apply(() =>
            SettingsService.Update(settings => settings with { Compact = settings.Compact with { AlwaysOnTop = CompactTopSwitch.IsChecked == true } }));
        CompactOpacitySlider.ValueChanged += (_, _) =>
        {
            CompactOpacityText.Text = $"{CompactOpacitySlider.Value:0} %";
            if (!_isLoading)
            {
                _opacityTimer.Stop();
                _opacityTimer.Start();
            }
        };
        _opacityTimer.Tick += (_, _) =>
        {
            _opacityTimer.Stop();
            Apply(() => SettingsService.Update(settings => settings with { Compact = settings.Compact with { Opacity = CompactOpacitySlider.Value / 100 } }));
        };
        CompactSizeChoice.SelectionChanged += (_, _) => Apply(() =>
            SettingsService.Update(settings => settings with { Compact = settings.Compact with { Size = (CompactSize)Math.Max(0, CompactSizeChoice.SelectedIndex) } }));
        CompactGraphsSwitch.IsCheckedChanged += (_, _) => Apply(() =>
            SettingsService.Update(settings => settings with { Compact = settings.Compact with { ShowGraphs = CompactGraphsSwitch.IsChecked == true } }));
        CompactColumnsChoice.SelectionChanged += (_, _) => Apply(() =>
            SensorPreferenceService.SetCompact(SensorPreferenceService.Get().Compact with { Columns = Math.Max(0, CompactColumnsChoice.SelectedIndex) + 1 }));
        CompactMinMaxSwitch.IsCheckedChanged += (_, _) => Apply(() =>
            SensorPreferenceService.SetCompact(SensorPreferenceService.Get().Compact with { ShowMinMax = CompactMinMaxSwitch.IsChecked == true }));
        CompactHardwareSwitch.IsCheckedChanged += (_, _) => Apply(() =>
            SensorPreferenceService.SetCompact(SensorPreferenceService.Get().Compact with { ShowHardwareName = CompactHardwareSwitch.IsChecked == true }));

        TrayIconsSwitch.IsCheckedChanged += (_, _) => Apply(() =>
            SettingsService.Update(settings => settings with { Tray = settings.Tray with { ShowValueIcons = TrayIconsSwitch.IsChecked == true } }));

        LogIntervalChoice.SelectionChanged += (_, _) => Apply(() =>
            SettingsService.Update(settings => settings with { Logging = settings.Logging with { IntervalMs = ValueOf(LogIntervalChoice, settings.Logging.IntervalMs) } }));
        DecimalCommaSwitch.IsCheckedChanged += (_, _) => Apply(() =>
            SettingsService.Update(settings => settings with { Logging = settings.Logging with { DecimalComma = DecimalCommaSwitch.IsChecked == true } }));
        LogLimitChoice.SelectionChanged += (_, _) => Apply(() =>
            SettingsService.Update(settings => settings with { Logging = settings.Logging with { MaxFileMegabytes = ValueOf(LogLimitChoice, settings.Logging.MaxFileMegabytes) } }));
        LogAtStartSwitch.IsCheckedChanged += (_, _) => Apply(() =>
            SettingsService.Update(settings => settings with { Logging = settings.Logging with { StartAtLaunch = LogAtStartSwitch.IsChecked == true } }));

        ShareStatusChoice.SelectionChanged += (_, _) => Apply(() =>
            SettingsService.Update(settings => settings with { ShareStatusMinutes = ValueOf(ShareStatusChoice, settings.ShareStatusMinutes) }));

        if (OperatingSystem.IsMacOS())
        {
            TrayTabItem.Header = "Menüleiste";
        }

        ServicePanel.IsVisible = SensorServiceManager.IsSupported;
        MacServiceNote.IsVisible = OperatingSystem.IsMacOS();
        HubFollower.Attach(SourceFacts, ShowSource);
        DataEvents.Changed += (_, change) =>
        {
            if (change.Kind == EntityKind.Preferences)
            {
                Ui.Post(() =>
                {
                    var wasLoading = _isLoading;
                    _isLoading = true;
                    try
                    {
                        LoadPreferences(AccessPolicy.IsConfigurationLocked);
                    }
                    finally
                    {
                        _isLoading = wasLoading;
                    }
                });
            }
        };
    }

    /// <summary>
    /// The words above the settings of the tray / menu bar; with "Anwendung ins Tray minimieren" off they first say that nothing shows there
    /// (TrayBehavior: no icon at all, also no value icons).
    /// </summary>
    internal static string TrayIntroText(bool minimizeToTray)
    {
        var text = OperatingSystem.IsMacOS()
            ? "Im Menü des Symbols in der Menüleiste stehen die Werte deiner ersten sechs Favoriten. Bis zu vier Sensoren stehen außerdem mit ihrem Wert als eigene Symbole in der Menüleiste – wenn „Werte als Symbole“ an ist."
            : "Im Menü des Symbols stehen die Werte deiner ersten sechs Favoriten. Bis zu vier Sensoren stehen außerdem mit ihrem Wert als eigene Symbole neben dem Symbol von ThixSense – wenn „Werte als Symbole“ an ist.";
        if (minimizeToTray)
        {
            return text;
        }

        var place = OperatingSystem.IsMacOS() ? "in der Menüleiste" : "im Infobereich";
        return $"„{TrayBehavior.Title}“ ist aus (Allgemein): ThixSense zeigt {place} kein Symbol. {text}";
    }

    /// <summary>The settings of the sensors as they are stored (called by Load while it fills the page).</summary>
    private void LoadSensorSettings(AppSettings settings, bool locked)
    {
        FillChoice(PollingChoice, PollingChoices, settings.PollingIntervalMs, Texts.Interval);
        FillChoice(HistoryChoice, HistoryChoices, settings.HistoryMinutes, minutes => minutes switch
        {
            60 => "1 Stunde",
            >= 120 when minutes % 60 == 0 => $"{minutes / 60} Stunden",
            _ => $"{minutes} Minuten",
        });
        CompactAtStartSwitch.IsChecked = settings.OpenCompactAtStart;

        CompactTopSwitch.IsChecked = settings.Compact.AlwaysOnTop;
        CompactOpacitySlider.Value = Math.Round(settings.Compact.Opacity * 100);
        CompactOpacityText.Text = $"{CompactOpacitySlider.Value:0} %";
        CompactSizeChoice.SelectedIndex = (int)settings.Compact.Size;
        CompactGraphsSwitch.IsChecked = settings.Compact.ShowGraphs;
        TrayIconsSwitch.IsChecked = settings.Tray.ShowValueIcons;
        TrayIntro.Text = TrayIntroText(settings.MinimizeToTray);

        LogFolderBox.Text = SettingsService.SensorLogFolder();
        LogFolderResetButton.IsVisible = settings.Logging.Folder.Length > 0;
        FillChoice(LogIntervalChoice, LogStartForm.Intervals, settings.Logging.IntervalMs, Texts.Interval);
        DecimalCommaSwitch.IsChecked = settings.Logging.DecimalComma;
        FillChoice(LogLimitChoice, LogLimitChoices, settings.Logging.MaxFileMegabytes, megabytes => $"{Ui.FormatCount(megabytes)} MB");
        LogAtStartSwitch.IsChecked = settings.Logging.StartAtLaunch;

        foreach (var control in new Control[]
                 {
                     PollingChoice, HistoryChoice, CompactAtStartSwitch, CompactTopSwitch, CompactOpacitySlider, CompactSizeChoice, CompactGraphsSwitch,
                     TrayIconsSwitch, LogFolderField, LogIntervalChoice, DecimalCommaSwitch, LogLimitChoice, LogAtStartSwitch,
                 })
        {
            control.IsEnabled = !locked;
        }

        LoadPreferences(locked);
        ShowSource(SensorHub.Current);
        _ = LoadServiceAsync();
    }

    /// <summary>What the compact view shows and the sensors in the tray (the preferences of this computer, synced).</summary>
    private void LoadPreferences(bool locked)
    {
        var compact = SensorPreferenceService.Get().Compact;
        CompactColumnsChoice.SelectedIndex = Math.Clamp(compact.Columns, 1, 3) - 1;
        CompactMinMaxSwitch.IsChecked = compact.ShowMinMax;
        CompactHardwareSwitch.IsChecked = compact.ShowHardwareName;

        var catalog = SensorHub.Current.Catalog;
        var inTray = SensorPreferenceService.TraySensors(catalog);
        TraySensorList.Children.Clear();
        foreach (var sensor in inTray)
        {
            TraySensorList.Children.Add(TraySensorRow(sensor, catalog));
        }

        TrayEmptyText.IsVisible = inTray.Count == 0;
        _trayChoices = catalog.Sensors.Where(sensor => !SensorPreferenceService.Of(sensor.Key).ShowInTray && !SensorPreferenceService.Of(sensor.Key).IsHidden).ToList();
        TrayAddChoice.ItemsSource = _trayChoices.Select(sensor => Texts.SensorPath(sensor, catalog)).ToList();
        TrayAddChoice.SelectedIndex = -1;
        var full = inTray.Count >= SensorPreferenceService.MaxTraySensors;
        TrayAddRow.IsEnabled = !full && _trayChoices.Count > 0;
        TrayLimitText.Text = full
            ? $"Es stehen schon {SensorPreferenceService.MaxTraySensors} Sensoren im Infobereich – entferne einen, um einen anderen zu wählen."
            : $"{inTray.Count} von höchstens {SensorPreferenceService.MaxTraySensors} Sensoren.";
    }

    private Control TraySensorRow(SensorInfo sensor, SensorCatalog catalog)
    {
        var remove = new Button { Content = new IconLabel { Icon = "x", Text = "Entfernen" } }.Themed("MatButton.Ghost");
        Avalonia.Automation.AutomationProperties.SetName(remove, $"{SensorPreferenceService.DisplayName(sensor)} aus dem Infobereich nehmen");
        remove.Click += (_, _) => Apply(() => SensorPreferenceService.Set(sensor.Key, SensorPreferenceService.Of(sensor.Key) with { ShowInTray = false }));
        var value = SensorHub.Current.ValueOf(sensor.Key) is { } number ? SensorFormat.Value(sensor, number) : "–";
        var name = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock { Text = SensorPreferenceService.DisplayName(sensor), FontWeight = FontWeight.SemiBold },
                new TextBlock { Text = $"{catalog.FindHardware(sensor.HardwareKey)?.Name} · gerade {value}" }.Themed("MatText.Muted"),
            },
        };
        // the icon as the tray shows it, with the value now
        var shortText = SensorHub.Current.ValueOf(sensor.Key) is { } current ? Tray.TrayValueIcon.ShortText(sensor.Kind, current) : "–";
        var icon = new Image
        {
            Width = 26,
            Height = 26,
            Margin = new Thickness(0, 0, 14, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Source = Tray.TrayValueIcon.Draw(shortText, Texts.ColorOf(sensor.Kind), 52),
        };
        RenderOptions.SetBitmapInterpolationMode(icon, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
        var row = new DockPanel { Children = { Docked(remove, Dock.Right), Docked(icon, Dock.Left), name } };
        return new Border { Child = row, Padding = new Thickness(14, 8), MaxWidth = 620, HorizontalAlignment = HorizontalAlignment.Left, Width = 620 }.Themed("MatCard");
    }

    private void OnTrayAddClick(object? sender, RoutedEventArgs e)
    {
        if (TrayAddChoice.SelectedIndex < 0 || TrayAddChoice.SelectedIndex >= _trayChoices.Count)
        {
            PageMessage.Show("Bitte einen Sensor wählen.", InfoSeverity.Info);
            return;
        }

        var sensor = _trayChoices[TrayAddChoice.SelectedIndex];
        Apply(() => SensorPreferenceService.Set(sensor.Key, SensorPreferenceService.Of(sensor.Key) with { ShowInTray = true }));
    }

    private void OnOpenCompactClick(object? sender, RoutedEventArgs e) => Compact.CompactWindow.Open();

    private void OnManageFavoritesClick(object? sender, RoutedEventArgs e) => (Ui.WindowOf(this) as MainWindow)?.ShowSensors(onlyFavorites: true);

    private async void OnChangeLogFolderClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions { Title = "Ordner der Protokolle", AllowMultiple = false });
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path)
        {
            ChangeLogFolder(path);
        }
    }

    /// <summary>The folder of the logs (the folder dialog's answer; tests). An error shows at the field.</summary>
    public void ChangeLogFolder(string path) =>
        Apply(() => SettingsService.Update(settings => settings with { Logging = settings.Logging with { Folder = path } }));

    private void OnOpenLogFolderSettingClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            Ui.OpenExternal(LogService.EnsureFolder());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            ShowError($"Der Ordner lässt sich nicht anlegen: {exception.Message}", "LogFolder");
        }
    }

    private void OnResetLogFolderClick(object? sender, RoutedEventArgs e) => ChangeLogFolder("");

    // ---- The source and the sensor service ----------------------------------------------------------------------------------

    private void ShowSource(SensorSnapshot snapshot)
    {
        var status = snapshot.Status;
        var facts = new List<MatFact>
        {
            new("Quelle", status.SourceName.Length > 0 ? status.SourceName : "–"),
            new("Zustand", Texts.SourceStateName(status.State)),
            new("Sensoren", snapshot.Catalog.Sensors.Count > 0
                ? $"{Ui.FormatCount(snapshot.Catalog.Sensors.Count)} an {Texts.Count(snapshot.Catalog.Hardware.Count, "Hardware", "Hardware-Teilen")}"
                : "keine"),
            new("Meldung", status.Message),
        };
        if (status.Hint is { Length: > 0 } hint)
        {
            facts.Add(new MatFact("Was hilft", hint));
        }

        facts.Add(new MatFact("Abfrage", $"alle {Texts.Interval((int)SensorHub.Interval.TotalMilliseconds)}"));
        if (SourceFacts.Facts.Select(fact => fact.Value).SequenceEqual(facts.Select(fact => fact.Value)))
        {
            return;
        }

        SourceFacts.Facts = facts;
    }

    /// <summary>The state of the sensor service (asked off the UI thread: it may ask the service manager of Windows).</summary>
    public async Task LoadServiceAsync()
    {
        if (!SensorServiceManager.IsSupported)
        {
            return;
        }

        var status = await Task.Run(SensorServiceManager.GetStatus);
        ShowService(status);
    }

    private void ShowService(SensorServiceStatus status)
    {
        ServiceStatus = status;
        var facts = new List<MatFact>
        {
            new("Sensordienst", status.Service switch
            {
                SensorServiceState.Running => "Läuft",
                SensorServiceState.Stopped => "Eingerichtet, angehalten",
                SensorServiceState.Outdated => "Eingerichtet, veraltet – bitte aktualisieren",
                SensorServiceState.Newer => "Eingerichtet, neuer als dieses ThixSense",
                SensorServiceState.NotSupported => "Nicht nötig",
                _ => "Nicht eingerichtet",
            }),
            new("Treiber PawnIO", DriverText(status)),
        };
        if (status.Version is { Length: > 0 } version)
        {
            facts.Add(new MatFact("Version", version == AppInfo.Version ? version : $"{version} – dieses ThixSense {AppInfo.Version}", IsMono: true));
        }

        facts.Add(new MatFact("Ordner", SensorServiceManager.ServiceFolder, IsMono: true));
        if (status.Message.Length > 0)
        {
            facts.Add(new MatFact("Hinweis", status.Message));
        }

        ServiceFacts.Facts = facts;
        ServiceInstallButton.IsVisible = status.CanInstall;
        ServiceUpdateButton.IsVisible = status.CanUpdate;
        DriverInstallButton.IsVisible = status.CanInstallDriver;
        ServiceRemoveButton.IsVisible = status.CanRemove;
        DriverRemoveButton.IsVisible = status.CanRemoveDriver;

        // the policy forbids installing; removing stays possible
        var allowed = !AccessPolicy.IsSensorServiceDisabled;
        foreach (var button in new[] { ServiceInstallButton, ServiceUpdateButton, DriverInstallButton })
        {
            button.IsEnabled = allowed;
        }

        foreach (var button in new[] { ServiceRemoveButton, DriverRemoveButton })
        {
            button.IsEnabled = true;
        }

        if (!allowed)
        {
            ServiceMessage.Show("Von deiner Organisation festgelegt: der Sensordienst ist ausgeschaltet (Richtlinie DisableSensorService).", InfoSeverity.Warning);
        }
    }

    /// <summary>PawnIO in words: its version, and – while the service runs – whether the service has it loaded.</summary>
    private static string DriverText(SensorServiceStatus status)
    {
        if (!status.IsDriverInstalled)
        {
            return "Nicht installiert";
        }

        var installed = status.DriverVersion is { } version ? $"Version {version}" : "Installiert";
        if (status.Service != SensorServiceState.Running)
        {
            return installed;
        }

        return status.IsDriverLoaded ? $"{installed}, geladen" : $"{installed}, nicht geladen – ein Neustart von Windows hilft meist";
    }

    private async void OnServiceInstallClick(object? sender, RoutedEventArgs e) =>
        await RunServiceAsync(() => SensorServiceManager.InstallAsync(App.ExecutablePath));

    private async void OnServiceUpdateClick(object? sender, RoutedEventArgs e) =>
        await RunServiceAsync(() => SensorServiceManager.UpdateAsync(App.ExecutablePath));

    private async void OnDriverInstallClick(object? sender, RoutedEventArgs e) =>
        await RunServiceAsync(() => SensorServiceManager.InstallDriverAsync(App.ExecutablePath));

    private async void OnServiceRemoveClick(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), "Sensordienst entfernen?",
                "Ohne den Sensordienst fehlen Temperaturen und Spannungen des Prozessors, die Lüfter des Mainboards und die Werte der Laufwerke. Windows fragt nach Administratorrechten.",
                "Entfernen", isDestructive: true))
        {
            return;
        }

        await RunServiceAsync(() => SensorServiceManager.RemoveAsync(App.ExecutablePath));
    }

    private async void OnDriverRemoveClick(object? sender, RoutedEventArgs e)
    {
        if (!await ConfirmDialog.AskAsync(Ui.WindowOf(this), "PawnIO entfernen?",
                "Der Treiber PawnIO wird entfernt. Andere Programme, die ihn nutzen, lesen dann ebenfalls keine Sensoren mehr. Windows fragt nach Administratorrechten.",
                "Entfernen", isDestructive: true))
        {
            return;
        }

        await RunServiceAsync(() => SensorServiceManager.RemoveDriverAsync(App.ExecutablePath));
    }

    /// <summary>
    /// A job of the sensor service (it asks for administrator rights): the buttons wait, then the job's own words show above them – a warning when
    /// they say something to do (a restart, PawnIO missing), an error when it failed.
    /// </summary>
    internal async Task RunServiceAsync(Func<Task<ElevatedResult>> job)
    {
        var buttons = new[] { ServiceInstallButton, ServiceUpdateButton, DriverInstallButton, ServiceRemoveButton, DriverRemoveButton };
        foreach (var button in buttons)
        {
            button.IsEnabled = false;
        }

        ServiceMessage.Show("Windows fragt nach Administratorrechten …", InfoSeverity.Info);
        try
        {
            var result = await job();
            var severity = !result.Success ? InfoSeverity.Error : result.NeedsAttention ? InfoSeverity.Warning : InfoSeverity.Success;
            ServiceMessage.Show(result.Message.Length > 0 ? result.Message : "Erledigt.", severity);
        }
        catch (BusinessException exception)
        {
            ServiceMessage.Show(exception.Message, InfoSeverity.Error);
        }
        finally
        {
            await LoadServiceAsync();
        }
    }

    // ---- Pieces -------------------------------------------------------------------------------------------------------------

    /// <summary>Fills a choice with values (the stored value is added when it is none of them) and selects the stored one.</summary>
    private static void FillChoice(ComboBox box, int[] values, int current, Func<int, string> label)
    {
        var all = values.Contains(current) ? values : [.. values.Append(current).Order()];
        if (box.Tag is not int[] shown || !shown.SequenceEqual(all))
        {
            box.Tag = all;
            box.ItemsSource = all.Select(label).ToList();
        }

        box.SelectedIndex = Array.IndexOf(all, current);
    }

    private static int ValueOf(ComboBox box, int fallback) =>
        box.Tag is int[] values && box.SelectedIndex >= 0 && box.SelectedIndex < values.Length ? values[box.SelectedIndex] : fallback;

    private static Control Docked(Control control, Dock dock)
    {
        DockPanel.SetDock(control, dock);
        return control;
    }
}
