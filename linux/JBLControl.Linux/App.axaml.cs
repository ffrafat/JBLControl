using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using JBLControl.Linux.Views;

namespace JBLControl.Linux;

/// <summary>
/// Starts the speaker manager, the tray icon and the main window. Ported from the Windows app's App.xaml.cs:
/// closing the window leaves the app running in the tray (where the desktop has one), and launching it again
/// brings the window back.
/// </summary>
public sealed partial class App : Application
{
    public static bool StartHidden { get; set; }

    /// <summary>The clipboard, through the main window (Avalonia reaches it through a window).</summary>
    public static IClipboard? Clipboard => (Current as App)?.main?.Clipboard;

    private SpeakerManager? speaker;
    private KeepAwake? keepAwake;
    private MainWindow? main;
    private TrayIcon? tray;
    private NativeMenuItem? keepAwakeItem;
    private NativeMenuItem? lockItem;
    private WindowIcon? icon;
    private WindowIcon? dimIcon;
    private bool quitting;
    private bool hasTray = true;

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
        ApplyAccentColor();
        if (PlatformSettings is { } settings) settings.ColorValuesChanged += (_, _) => ApplyAccentColor();

        speaker = new SpeakerManager();
        keepAwake = new KeepAwake(speaker);
        main = new MainWindow(speaker, keepAwake);
        desktop.MainWindow = null; // the window comes and goes; the tray keeps the app running
        main.Closing += (_, e) =>
        {
            if (quitting) return;
            // With a tray icon the app keeps running; without one, closing the window quits.
            if (tray is not null && hasTray)
            {
                e.Cancel = true;
                main.HideToTray();
            }
            else
            {
                Quit();
            }
        };

        CreateTray();
        speaker.PropertyChanged += (_, _) => UpdateTray();
        keepAwake.PropertyChanged += (_, _) => UpdateTray();
        Preferences.Shared.PropertyChanged += (_, _) => UpdateTray();
        UpdateTray();

        Program.ListenForOtherLaunches(() => Dispatcher.UIThread.Post(() => main.ShowPage(MainWindow.Page.Speakers)));
        if (!StartHidden) main.ShowPage(MainWindow.Page.Speakers);

        _ = StartAsync();
        base.OnFrameworkInitializationCompleted();
    }

    private async Task StartAsync()
    {
        try
        {
            await Notifier.StartAsync();
            hasTray = await Notifier.HasTrayAsync();
            if (Environment.GetEnvironmentVariable("JBLCONTROL_DEMO") == "1") speaker!.LoadDemo();
            else await speaker!.StartAsync();
            if (Environment.GetEnvironmentVariable("JBLCONTROL_SNAPSHOT") is { Length: > 0 } folder) await SnapshotAsync(folder);
            LoginItem.RefreshPath();
            UpdateChecker.Shared.CheckAutomaticallyIfDue();
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
        }
    }

    /// <summary>The desktop's accent color (from the XDG settings portal), else GNOME's default blue.</summary>
    private void ApplyAccentColor()
    {
        var accent = Color.Parse("#3584E4");
        if (PlatformSettings?.GetColorValues() is { } values && values.AccentColor1 != default
            && values.AccentColor1 != Color.FromRgb(0x00, 0x78, 0xD7)) // Avalonia's stand-in when the desktop gives none
            accent = values.AccentColor1;
        Resources["AccentColor"] = accent;
        Resources["AccentBg"] = new SolidColorBrush(accent);
        // Fluent's switches, sliders and focus rings.
        Resources["SystemAccentColor"] = accent;
        Resources["SystemAccentColorLight1"] = Shade(accent, 0.15);
        Resources["SystemAccentColorLight2"] = Shade(accent, 0.3);
        Resources["SystemAccentColorLight3"] = Shade(accent, 0.45);
        Resources["SystemAccentColorDark1"] = Shade(accent, -0.15);
        Resources["SystemAccentColorDark2"] = Shade(accent, -0.3);
        Resources["SystemAccentColorDark3"] = Shade(accent, -0.45);
    }

    private static Color Shade(Color c, double amount)
    {
        byte Mix(byte v) => (byte)Math.Clamp(amount >= 0 ? v + (255 - v) * amount : v * (1 + amount), 0, 255);
        return Color.FromRgb(Mix(c.R), Mix(c.G), Mix(c.B));
    }

    /// <summary>Renders each page to a PNG in the folder, then quits (JBLCONTROL_SNAPSHOT=folder), for checking the
    /// interface on machines where a screenshot isn't easy to take.</summary>
    private async Task SnapshotAsync(string folder)
    {
        Directory.CreateDirectory(folder);
        foreach (var (page, file) in new[] { (MainWindow.Page.Speakers, "speakers.png"), (MainWindow.Page.Settings, "settings.png"), (MainWindow.Page.About, "about.png") })
        {
            main!.ShowPage(page);
            await Task.Delay(TimeSpan.FromSeconds(2.5));
            var size = new PixelSize((int)main.Bounds.Width, (int)main.Bounds.Height);
            using var bitmap = new RenderTargetBitmap(size);
            bitmap.Render(main);
            bitmap.Save(Path.Combine(folder, file));
        }
        if (Environment.GetEnvironmentVariable("JBLCONTROL_SNAPSHOT_QUIT") == "1") Quit();
    }

    // MARK: Tray

    private void CreateTray()
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://jblcontrol/Assets/AppIcon.png"));
            var bitmap = new Bitmap(stream);
            icon = new WindowIcon(bitmap);
            dimIcon = new WindowIcon(Dimmed(bitmap));
            main!.Icon = icon;

            var menu = new NativeMenu();
            NativeMenuItem Item(string header, Action action)
            {
                var item = new NativeMenuItem(header);
                item.Click += (_, _) => Guard(action);
                menu.Add(item);
                return item;
            }
            Item($"Open {AppInfo.Name}", () => main.ShowPage(MainWindow.Page.Speakers));
            menu.Add(new NativeMenuItemSeparator());
            keepAwakeItem = Item("Keep Speaker Awake", () => keepAwake!.IsEnabled = !keepAwake.IsEnabled);
            keepAwakeItem.ToggleType = NativeMenuItemToggleType.CheckBox;
            lockItem = Item("Lock Equalizer", () => speaker!.EqLocked = !speaker.EqLocked);
            lockItem.ToggleType = NativeMenuItemToggleType.CheckBox;
            menu.Add(new NativeMenuItemSeparator());
            Item("Settings…", () => main.ShowPage(MainWindow.Page.Settings));
            menu.Add(new NativeMenuItemSeparator());
            Item("Copy Diagnostics", async () =>
            {
                await Diagnostics.CopyReportAsync(speaker!);
                Notifier.DiagnosticsCopied();
            });
            Item("Report an Issue…", () => AppInfo.Open(AppInfo.IssuesUrl));
            menu.Add(new NativeMenuItemSeparator());
            Item($"About {AppInfo.Name}", () => main.ShowPage(MainWindow.Page.About));
            Item($"Quit {AppInfo.Name}", Quit);

            tray = new TrayIcon { Icon = dimIcon, ToolTipText = AppInfo.Name, Menu = menu, IsVisible = true };
            tray.Clicked += (_, _) => main.ShowPage(MainWindow.Page.Speakers);
            TrayIcon.SetIcons(this, new TrayIcons { tray });
        }
        catch (Exception ex)
        {
            CrashLog.Write(new InvalidOperationException("No tray icon", ex));
            tray = null;
        }
    }

    /// <summary>StatusBarController.render(): icon, hover text and menu checks follow the speaker and Keep Awake.</summary>
    private void UpdateTray()
    {
        if (tray is null || speaker is null || keepAwake is null) return;
        bool connected = speaker.Status == SpeakerStatus.Connected;
        string name = speaker.Name ?? AppInfo.Name;
        string tip = keepAwake.State != KeepAwakeState.Off ? $"{name}: keeping awake" : name;
        if (connected && speaker.Battery is { } level) tip += $" · {level}%{(speaker.Charging ? ", charging" : "")}";
        tray.ToolTipText = tip;
        // Faded while no speaker is connected, like the outline menu bar icon on the Mac.
        var wanted = connected ? icon : dimIcon;
        if (!ReferenceEquals(tray.Icon, wanted)) tray.Icon = wanted;
        if (keepAwakeItem is not null) keepAwakeItem.IsChecked = keepAwake.IsEnabled;
        if (lockItem is not null)
        {
            lockItem.IsChecked = speaker.EqLocked;
            lockItem.IsVisible = speaker.Model?.HasEq == true;
        }
    }

    /// <summary>The icon at half opacity.</summary>
    private static Bitmap Dimmed(Bitmap source)
    {
        var size = source.PixelSize;
        var target = new RenderTargetBitmap(size);
        using (var context = target.CreateDrawingContext())
        using (context.PushOpacity(0.45))
        {
            context.DrawImage(source, new Rect(0, 0, size.Width, size.Height));
        }
        return target;
    }

    private static void Guard(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex);
        }
    }

    public void Quit()
    {
        if (quitting) return;
        quitting = true;
        Program.RemoveSocket();
        tray?.Dispose();
        if (speaker is not null) _ = speaker.DisposeAsync();
        main?.Close();
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop) desktop.Shutdown();
    }
}
