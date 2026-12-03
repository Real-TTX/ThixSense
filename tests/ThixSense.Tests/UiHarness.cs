using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using MatDesktop;
using ThixSense.Controls;
using ThixSense.Core.Business;
using ThixSense.Core.Infrastructure;

namespace ThixSense.Tests;

/// <summary>
/// What the UI tests share: the main window opened at the size of the pictures, the dispatcher and the render timer settled, a screenshot kept
/// when THIXSENSE_SCREENSHOTS names a folder, clicks with the mouse and through the button, typing, the hub ticked a second further on the
/// pinned clock, and the error a form shows at a field.
/// </summary>
internal static class UiHarness
{
    public static readonly string? ShotFolder = Environment.GetEnvironmentVariable("THIXSENSE_SCREENSHOTS");

    /// <summary>The moment the demo starts in the UI tests (30.11.2026 13:00 UTC).</summary>
    public static readonly DateTimeOffset Start = new(2026, 11, 30, 13, 0, 0, TimeSpan.Zero);

    public static RawInputModifiers CommandModifier => OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;

    public static MainWindow Open(double width = 1180, double height = 820)
    {
        SettingsService.Remember(settings => settings with { WindowWidth = width, WindowHeight = height });
        var window = new MainWindow { Width = width, Height = height };
        window.ShowFromTray();
        window.Width = width;
        window.Height = height;
        Settle(window);
        return window;
    }

    public static void Settle(TopLevel window, bool waitLonger = false)
    {
        for (var round = 0; round < (waitLonger ? 30 : 8); round++)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(waitLonger ? 30 : 15);
        }

        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    /// <summary>
    /// Lets the dispatcher run until <paramref name="condition"/> holds – for work the UI does in the background (reading files, the system
    /// summary) and posts back; fails after <paramref name="seconds"/>.
    /// </summary>
    public static void WaitFor(TopLevel? window, Func<bool> condition, double seconds = 15)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (!condition())
        {
            Assert.True(DateTime.UtcNow < until, "The UI did not get there in time");
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(10);
        }

        if (window is not null)
        {
            Settle(window);
        }
    }

    /// <summary>The result of UI work that runs in the background (an export, a start), once it is done.</summary>
    public static T Await<T>(TopLevel? window, Task<T> task)
    {
        WaitFor(window, () => task.IsCompleted);
        return task.GetAwaiter().GetResult();
    }

    public static void Save(TopLevel window, string name)
    {
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        var frame = window.CaptureRenderedFrame();
        Assert.NotNull(frame);
        if (ShotFolder is null)
        {
            return;
        }

        Directory.CreateDirectory(ShotFolder);
        frame.Save(Path.Combine(ShotFolder, $"{name}.png"));
    }

    /// <summary>A click on the button (its Click event, as a click or Enter raises it).</summary>
    public static void Click(Button button)
    {
        Assert.True(button.IsEffectivelyEnabled, $"{AutomationProperties.GetName(button) ?? button.Content?.ToString()} is not enabled");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    /// <summary>A click with the mouse in the middle of a control (moved there, pressed and released).</summary>
    public static void ClickWithMouse(Window window, Control control, MouseButton button = MouseButton.Left)
    {
        var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), window)
                    ?? throw new InvalidOperationException("The control is not in the window");
        window.MouseMove(point);
        window.MouseDown(point, button);
        window.MouseUp(point, button);
    }

    /// <summary>Types into a text box as a person does: the focus, everything selected, the text typed over it.</summary>
    public static void Type(Window window, TextBox box, string text)
    {
        box.Focus();
        box.SelectAll();
        if (text.Length == 0)
        {
            window.KeyPressQwerty(PhysicalKey.Delete, RawInputModifiers.None);
            return;
        }

        window.KeyTextInput(text);
    }

    /// <summary>The hub one tick further: the pinned clock <paramref name="seconds"/> later, one poll.</summary>
    public static void Tick(double seconds = 1, int count = 1)
    {
        for (var tick = 0; tick < count; tick++)
        {
            AppClock.Pin(AppClock.UtcNow.AddSeconds(seconds));
            SensorHub.PollOnceForTests();
        }
    }

    /// <summary>The error a form shows at the field of that name (null: none).</summary>
    public static string? ErrorAt(Control form, string field) =>
        form.GetVisualDescendants().OfType<MatFormField>().FirstOrDefault(candidate => FormErrors.GetField(candidate) == field)?.Error;

    /// <summary>A menu item by its header (the first that starts with it).</summary>
    public static MenuItem Item(ItemsControl menu, string header) =>
        menu.Items.OfType<MenuItem>().First(item => (item.Header as string ?? "").StartsWith(header, StringComparison.Ordinal));
}
