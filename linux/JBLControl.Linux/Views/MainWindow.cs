using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using JBLControlKit.Windows;

namespace JBLControl.Linux.Views;

/// <summary>
/// The main window, laid out like a GNOME app with a sidebar (AdwNavigationSplitView): every nearby speaker, then
/// Settings and About; the page beside it shows the connected speaker in full, with its details. Closing it leaves
/// the app running in the tray. The Linux counterpart of the Windows app's MainWindow and SettingsPages.
/// </summary>
public sealed class MainWindow : Window
{
    public enum Page { Speakers, Settings, About }

    private readonly SpeakerManager speaker;
    private readonly KeepAwake keepAwake;
    private readonly Preferences prefs = Preferences.Shared;
    private readonly SpeakerPanel panel;
    private readonly StackPanel speakerList = new() { Spacing = 2 };
    private readonly Button settingsRow;
    private readonly Button aboutRow;
    private readonly ScrollViewer speakersPage;
    private readonly StackPanel details = new() { Spacing = 0 };
    private readonly ScrollViewer otherPage = new() { IsVisible = false };
    private readonly StackPanel otherHost = new() { Margin = new Thickness(32, 24, 32, 32), MaxWidth = 640, HorizontalAlignment = HorizontalAlignment.Stretch };
    private Page page = Page.Speakers;
    private bool shown;
    private string listBuiltFor = "";
    private string detailsBuiltFor = "";
    private string? loginError;
    private bool copied;

    // What the Settings page shows; other speaker changes (battery, EQ…) don't rebuild it.
    private static readonly HashSet<string> SettingsInputs = new()
    {
        nameof(SpeakerManager.Status), nameof(SpeakerManager.Name), nameof(SpeakerManager.ProductId),
        nameof(SpeakerManager.CanWrite), nameof(SpeakerManager.AllowExperimentalWrites), nameof(SpeakerManager.EqLocked),
    };

    public MainWindow(SpeakerManager speaker, KeepAwake keepAwake)
    {
        this.speaker = speaker;
        this.keepAwake = keepAwake;
        Title = AppInfo.Name;
        Width = 1000;
        Height = 720;
        MinWidth = 760;
        MinHeight = 520;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;

        panel = new SpeakerPanel(speaker, keepAwake);

        // Sidebar
        settingsRow = SidebarRow("settings", "Settings", null, () => ShowPage(Page.Settings));
        aboutRow = SidebarRow("info", "About", null, () => ShowPage(Page.About));
        var sidebarHeader = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10, Margin = new Thickness(16, 18, 16, 14),
            Children = { AppIconImage(22), new TextBlock { Text = AppInfo.Name, FontWeight = FontWeight.Bold, FontSize = 15, VerticalAlignment = VerticalAlignment.Center } },
        };
        var speakersLabel = new TextBlock { Text = "Speakers", Classes = { "dim", "caption" }, FontWeight = FontWeight.Bold, Margin = new Thickness(18, 6, 0, 6) };
        var sidebar = new DockPanel { LastChildFill = true };
        var footer = new StackPanel { Spacing = 2, Margin = new Thickness(8, 8, 8, 12), Children = { settingsRow, aboutRow } };
        DockPanel.SetDock(sidebarHeader, Dock.Top);
        DockPanel.SetDock(speakersLabel, Dock.Top);
        DockPanel.SetDock(footer, Dock.Bottom);
        sidebar.Children.Add(sidebarHeader);
        sidebar.Children.Add(speakersLabel);
        sidebar.Children.Add(footer);
        sidebar.Children.Add(new ScrollViewer { Content = new Border { Padding = new Thickness(8, 0), Child = speakerList } });
        var sidebarPane = new Border { Width = 270, Child = sidebar };
        sidebarPane.Bind(Border.BackgroundProperty, sidebarPane.GetResourceObservable("SidebarBg"));

        // Pages
        speakersPage = new ScrollViewer
        {
            Content = new StackPanel
            {
                Margin = new Thickness(32, 28, 32, 32), MaxWidth = 680, HorizontalAlignment = HorizontalAlignment.Stretch, Spacing = 8,
                Children = { panel, details },
            },
        };
        otherPage.Content = otherHost;
        var pages = new Grid { Children = { speakersPage, otherPage } };

        var root = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,1,*") };
        root.Children.Add(sidebarPane);
        var divider = new Border();
        divider.Bind(Border.BackgroundProperty, divider.GetResourceObservable("SeparatorBrush"));
        Grid.SetColumn(divider, 1);
        root.Children.Add(divider);
        Grid.SetColumn(pages, 2);
        root.Children.Add(pages);
        Content = root;

        speaker.PropertyChanged += OnSpeakerChanged;
        keepAwake.PropertyChanged += (_, _) => Refresh(settings: true);
        prefs.PropertyChanged += (_, _) => Refresh(settings: true);
        UpdateChecker.Shared.PropertyChanged += (_, _) => Refresh(settings: true);
        Activated += (_, _) =>
        {
            // The autostart entry can change behind our back.
            if (page == Page.Settings) RebuildPage();
        };
        ShowPage(Page.Speakers);
    }

    // MARK: Showing

    /// <summary>Opens (or brings forward) the window on the given page.</summary>
    public void ShowPage(Page target)
    {
        page = target;
        speakersPage.IsVisible = target == Page.Speakers;
        otherPage.IsVisible = target != Page.Speakers;
        RebuildPage();
        RenderList();
        RenderDetails();
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (!shown)
        {
            shown = true;
            speaker.PanelOpened(); // keep scanning so the list stays current
        }
    }

    public void HideToTray()
    {
        Hide();
        if (!shown) return;
        shown = false;
        speaker.PanelClosed();
    }

    private void OnSpeakerChanged(object? sender, PropertyChangedEventArgs e) =>
        Refresh(settings: e.PropertyName is { } name && SettingsInputs.Contains(name));

    private void Refresh(bool settings)
    {
        RenderList();
        RenderDetails();
        if (settings && page == Page.Settings) RebuildPage();
    }

    private void RebuildPage()
    {
        settingsRow.Classes.Set("selected", page == Page.Settings);
        aboutRow.Classes.Set("selected", page == Page.About);
        if (page == Page.Speakers) return;
        // Keep the scroll position across rebuilds (a toggle rebuilds the page).
        var offset = otherPage.Offset;
        otherHost.Children.Clear();
        if (page == Page.Settings) BuildSettings(otherHost);
        else BuildAbout(otherHost);
        otherPage.Offset = offset;
    }

    private static Image AppIconImage(double size)
    {
        try
        {
            using var stream = AssetLoader.Open(new Uri("avares://jblcontrol/Assets/AppIcon.png"));
            return new Image { Source = new Bitmap(stream), Width = size, Height = size };
        }
        catch (Exception)
        {
            return new Image { Width = size, Height = size };
        }
    }

    // MARK: Sidebar

    private static Button SidebarRow(string symbol, string text, string? detail, Action click)
    {
        var content = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), ColumnSpacing = 12 };
        var icon = new SymbolIcon(symbol) { VerticalAlignment = VerticalAlignment.Center };
        content.Children.Add(icon);
        var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        labels.Children.Add(new TextBlock { Text = text, TextTrimming = TextTrimming.CharacterEllipsis });
        if (detail is not null) labels.Children.Add(new TextBlock { Text = detail, Classes = { "dim", "caption" }, TextTrimming = TextTrimming.CharacterEllipsis });
        Grid.SetColumn(labels, 1);
        content.Children.Add(labels);
        var button = new Button { Content = content, Classes = { "sidebar-row" } };
        button.Click += (_, _) => click();
        Avalonia.Automation.AutomationProperties.SetName(button, detail is null ? text : $"{text}, {detail}");
        return button;
    }

    /// <summary>Every supported speaker nearby (SpeakerSwitcher on the Mac), the active one first. Picking another
    /// speaker switches to it.</summary>
    private void RenderList()
    {
        var speakers = speaker.Switchable;
        if (speaker.ActiveAddress is { } active && speakers.All(s => s.Address != active) && speaker.Status == SpeakerStatus.Connected)
            speakers.Insert(0, new DiscoveredSpeaker { Address = active, Name = speaker.Name ?? "", ProductId = speaker.ProductId });
        speakers = speakers.OrderByDescending(s => s.Address == speaker.ActiveAddress).ToList();

        var rows = speakers.Select(s =>
        {
            bool isActive = s.Address == speaker.ActiveAddress;
            string name = isActive && speaker.Name is { } full ? full : SpeakerNames.Label(s);
            string state = !isActive ? "Nearby · click to connect"
                : speaker.Status == SpeakerStatus.Connected
                    ? "Connected" + (speaker.Battery is { } b ? $" · {b}%{(speaker.Charging ? ", charging" : "")}" : "")
                    : "Connecting…";
            return (s, name, detail: $"{s.Model?.ShortName ?? "Unknown model"} · {state}", isActive);
        }).ToList();
        string key = $"{page}|{speaker.Status}|{speaker.UnavailableReason}|" + string.Join(";", rows.Select(r => $"{r.s.Address}:{r.name}:{r.detail}:{r.isActive}"));
        if (key == listBuiltFor) return;
        listBuiltFor = key;
        speakerList.Children.Clear();

        if (rows.Count == 0)
        {
            bool off = speaker.Status == SpeakerStatus.BluetoothOff;
            var placeholder = SidebarRow(off ? "bluetooth-off" : "search",
                off ? speaker.UnavailableReason ?? "Bluetooth is off" : "Looking for speakers…", null, () => ShowPage(Page.Speakers));
            placeholder.Opacity = 0.6;
            placeholder.Classes.Set("selected", page == Page.Speakers);
            speakerList.Children.Add(placeholder);
            return;
        }
        foreach (var (s, name, detail, isActive) in rows)
        {
            var row = SidebarRow(SpeakerNames.Symbol(s.Model?.FormFactor), name, detail, () =>
            {
                if (s.Address != speaker.ActiveAddress) speaker.Choose(s);
                ShowPage(Page.Speakers);
            });
            if (isActive && row.Content is Grid g && g.Children[0] is SymbolIcon icon) Ui.Tint(icon, "AccentBg");
            if (isActive && row.Content is Grid g2 && g2.Children[1] is StackPanel labels && labels.Children[0] is TextBlock t) t.FontWeight = FontWeight.Bold;
            row.Classes.Set("selected", isActive && page == Page.Speakers);
            ToolTip.SetTip(row, isActive ? $"{name} — {detail}" : $"Connect to {name}");
            speakerList.Children.Add(row);
        }
    }

    // MARK: Details

    /// <summary>Everything the speaker reports, plus the actions the Mac keeps in its ••• menu.</summary>
    private void RenderDetails()
    {
        bool connected = speaker.Status == SpeakerStatus.Connected;
        var model = speaker.Model;
        string key = connected
            ? $"{speaker.Name}|{speaker.ProductId}|{speaker.ColorCode}|{speaker.Battery}|{speaker.Charging}|{speaker.Firmware}|{keepAwake.IsEnabled}|{keepAwake.State}|{prefs.DetailsExpanded}|{speaker.EqLocked}|{copied}"
            : $"off|{copied}";
        if (key == detailsBuiltFor) return;
        detailsBuiltFor = key;
        details.Children.Clear();

        if (connected)
        {
            // The heading folds the facts away; the choice is remembered.
            bool expanded = prefs.DetailsExpanded;
            var toggle = new Button
            {
                Classes = { "flat" }, Padding = new Thickness(4, 2), Margin = new Thickness(-2, 14, 0, 6), HorizontalAlignment = HorizontalAlignment.Left,
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    Children =
                    {
                        new TextBlock { Text = "Details", FontWeight = FontWeight.Bold },
                        new SymbolIcon(expanded ? "chevron-down" : "chevron-right", 12) { VerticalAlignment = VerticalAlignment.Center, Classes = { "dim" } },
                    },
                },
            };
            ToolTip.SetTip(toggle, expanded ? "Hide details" : "Show details");
            Avalonia.Automation.AutomationProperties.SetName(toggle, expanded ? "Details, expanded" : "Details, collapsed");
            toggle.Click += (_, _) => prefs.DetailsExpanded = !prefs.DetailsExpanded;
            details.Children.Add(toggle);

            if (expanded)
            {
                var facts = new List<Control>();
                void Fact(string label, string? value)
                {
                    if (value is null) return;
                    var text = new SelectableTextBlock { Text = value, TextWrapping = TextWrapping.Wrap, Classes = { "dim" }, TextAlignment = TextAlignment.Right, MaxWidth = 340 };
                    facts.Add(Ui.Row(label, null, text));
                }
                Fact("Name", speaker.Name);
                Fact("Model", model?.Name ?? (speaker.ProductId is { } pid ? $"Unknown ({pid:X4})" : null));
                Fact("Color", model is not null && speaker.ColorCode is { } c ? model.Color(c).Name : null);
                Fact("Battery", speaker.Battery is { } b ? $"{b}%{(speaker.Charging ? ", charging" : "")}" : null);
                Fact("Firmware", speaker.Firmware);
                Fact("Product ID", speaker.ProductId is { } p ? p.ToString("X4") : null);
                Fact("Support", model?.Support switch
                {
                    SupportLevel.Beta => "Beta: reading works; EQ changes untested",
                    SupportLevel.Experimental => "Experimental: please send a diagnostics report",
                    SupportLevel.Unsupported => "Unsupported over Bluetooth LE",
                    _ => null,
                });
                details.Children.Add(Ui.BoxedList(facts.ToArray()));
            }

            details.Children.Add(Ui.GroupTitle("Options"));
            string awakeDetail = keepAwake.State switch
            {
                KeepAwakeState.Active => "Keeping the speaker awake.",
                KeepAwakeState.WaitingForOutput => "Waiting: choose this speaker as your computer's sound output.",
                _ => "Stops the speaker's auto power-off while it's this computer's sound output.",
            };
            var options = new List<Control> { Ui.SwitchRow("Keep speaker awake", awakeDetail, keepAwake.IsEnabled, on => keepAwake.IsEnabled = on) };
            if (model?.HasEq == true)
                options.Add(Ui.SwitchRow("Lock equalizer", "Stops presets and the custom EQ from being changed by accident.", speaker.EqLocked, on => speaker.EqLocked = on));
            details.Children.Add(Ui.BoxedList(options.ToArray()));
        }

        var actions = new WrapPanel { Margin = new Thickness(0, 16, 0, 0) };
        void Action(Button b)
        {
            b.Margin = new Thickness(0, 0, 8, 8);
            actions.Children.Add(b);
        }
        if (connected) Action(Ui.IconButton("refresh", "Refresh", speaker.Refresh));
        Action(Ui.IconButton(copied ? "check" : "copy", copied ? "Copied" : "Copy Diagnostics", CopyDiagnostics));
        Action(Ui.IconButton("report", "Report an Issue", () => AppInfo.Open(AppInfo.IssuesUrl)));
        details.Children.Add(actions);
    }

    private async void CopyDiagnostics()
    {
        await Diagnostics.CopyReportAsync(speaker);
        copied = true;
        RenderDetails();
        RebuildPage();
        await Task.Delay(TimeSpan.FromSeconds(2));
        copied = false;
        RenderDetails();
        RebuildPage();
    }

    // MARK: Settings (General, Speaker and Updates on the Mac)

    private void BuildSettings(Panel host)
    {
        host.Children.Add(new TextBlock { Text = "Settings", Classes = { "title-1" }, Margin = new Thickness(2, 0, 0, 6) });

        host.Children.Add(Ui.GroupTitle("General"));
        host.Children.Add(Ui.BoxedList(
            Ui.SwitchRow("Launch at login", "Start JBLControl in the background when you log in.", LoginItem.IsEnabled, on =>
            {
                loginError = LoginItem.Set(on);
                RebuildPage();
            }),
            Ui.SwitchRow("Low battery alert", $"Notify when the speaker drops to {Notifier.LowBatteryThreshold}%.",
                prefs.LowBatteryAlert, on => prefs.LowBatteryAlert = on)));
        if (loginError is { } error) host.Children.Add(Note(error, "ErrorFg"));

        host.Children.Add(Ui.GroupTitle("Connection"));
        var forget = new Button { Content = "Forget…", IsEnabled = speaker.ActiveAddress is not null };
        forget.Click += async (_, _) =>
        {
            if (await Dialogs.ConfirmAsync(this, $"Forget {speaker.Name ?? "this speaker"}?",
                    "JBLControl will disconnect and won't reconnect to it automatically.", "Forget"))
                speaker.ForgetSpeaker();
        };
        host.Children.Add(Ui.BoxedList(
            Ui.SwitchRow("Connect automatically",
                prefs.AutoConnect ? "Reconnects to your speaker whenever it's nearby." : "Pick a speaker in the list to connect.",
                prefs.AutoConnect, on => prefs.AutoConnect = on),
            Ui.Row("Forget this speaker", "Disconnect and stop reconnecting to it.", forget)));

        host.Children.Add(Ui.GroupTitle("Auto power-off"));
        host.Children.Add(Ui.BoxedList(Ui.SwitchRow("Keep speaker awake",
            $"Stops auto power-off by playing a brief, inaudible tone every {(int)KeepAwake.PingInterval.TotalMinutes} minutes while nothing is playing.",
            keepAwake.IsEnabled, on => keepAwake.IsEnabled = on)));
        if (keepAwake.State == KeepAwakeState.WaitingForOutput)
        {
            host.Children.Add(Note("Choose this speaker as your computer's sound output for this to work.", "WarningFg"));
            var sound = new Button { Content = "Open Sound Settings", Classes = { "flat", "small" }, Margin = new Thickness(0, 4, 0, 0) };
            sound.Click += (_, _) => AppInfo.OpenSoundSettings();
            host.Children.Add(sound);
        }
        host.Children.Add(Note("Works with any JBL speaker while your computer is playing to it, not when a phone is the source. "
            + "The speaker stays on and keeps using battery until you turn this off."));

        host.Children.Add(Ui.GroupTitle("Equalizer"));
        host.Children.Add(Ui.BoxedList(
            Ui.SwitchRow("Lock equalizer", "Stops presets and the custom EQ from being changed by accident.",
                speaker.EqLocked, on => speaker.EqLocked = on),
            Ui.SwitchRow("Allow experimental EQ", "Lets EQ changes through on models not yet confirmed on real hardware.",
                speaker.AllowExperimentalWrites, on => speaker.AllowExperimentalWrites = on)));
        if (speaker.Model is { Support: not SupportLevel.Verified } model)
            host.Children.Add(Note($"{model.Name} is {model.Support.Label().ToLowerInvariant()}. A device report helps get it verified."));

        host.Children.Add(Ui.GroupTitle("Updates"));
        var updates = UpdateChecker.Shared;
        string status = updates.State switch
        {
            UpdateState.Checking => "Checking…",
            UpdateState.UpToDate => "You're on the latest version.",
            UpdateState.Available => $"Version {updates.AvailableVersion} is available.",
            UpdateState.Failed => "Couldn't reach GitHub.",
            _ => "Updates are published on GitHub.",
        };
        var check = new Button { Content = "Check Now", IsEnabled = updates.State != UpdateState.Checking };
        check.Click += async (_, _) => await updates.CheckAsync(userInitiated: true);
        var updateRows = new List<Control> { Ui.Row($"{AppInfo.Name} {AppInfo.Version}", status, check) };
        if (updates.State == UpdateState.Available && updates.AvailableUrl is { } url)
        {
            var download = new Button { Content = "Download", Classes = { "suggested" } };
            download.Click += (_, _) => AppInfo.Open(url);
            updateRows.Add(Ui.Row("A new version is ready", "Download it from GitHub Releases.", download));
        }
        updateRows.Add(Ui.SwitchRow("Check for updates automatically", "Once a day, from GitHub Releases.", prefs.AutoCheckUpdates,
            on => prefs.AutoCheckUpdates = on));
        host.Children.Add(Ui.BoxedList(updateRows.ToArray()));
    }

    private TextBlock Note(string text, string? colorKey = null)
    {
        var note = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Classes = { "caption" }, Margin = new Thickness(4, 8, 4, 0) };
        if (colorKey is null) note.Classes.Add("dim");
        else note.Foreground = Ui.Brush(this, colorKey);
        return note;
    }

    // MARK: About (AdwAboutDialog's layout)

    private void BuildAbout(Panel host)
    {
        var about = new StackPanel { Spacing = 18, Margin = new Thickness(8, 32, 8, 8) };
        var head = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
        var icon = AppIconImage(128);
        icon.HorizontalAlignment = HorizontalAlignment.Center;
        head.Children.Add(icon);
        head.Children.Add(new TextBlock { Text = AppInfo.Name, Classes = { "title-1" }, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 8, 0, 0) });
        head.Children.Add(new TextBlock { Text = AppInfo.Tagline, Classes = { "dim" }, HorizontalAlignment = HorizontalAlignment.Center });
        var version = new Border
        {
            Classes = { "pill" }, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 6, 0, 0),
            Child = new TextBlock { Text = $"{AppInfo.Version} ({AppInfo.Build})", FontWeight = FontWeight.Bold, FontSize = 13 },
        };
        version.Bind(TextBlock.ForegroundProperty, version.GetResourceObservable("AccentFg"));
        head.Children.Add(version);
        about.Children.Add(head);

        about.Children.Add(Ui.BoxedList(
            LinkRow("code", "Source Code", AppInfo.RepositoryUrl),
            LinkRow("report", "Report an Issue", AppInfo.IssuesUrl),
            ActionRow(copied ? "check" : "copy", copied ? "Diagnostics Copied" : "Copy Diagnostics", CopyDiagnostics)));

        var credits = new TextBlock { TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Classes = { "dim", "caption" }, Margin = new Thickness(0, 6, 0, 0) };
        credits.Inlines = new InlineCollection
        {
            new Run("Built on protocol research by openjbl (NiceDayZc) and jbl-charge5 (hudsonbrendon)."),
            new LineBreak(),
            new Run("Unofficial. Not affiliated with or endorsed by JBL or Harman International."),
        };
        about.Children.Add(credits);
        host.Children.Add(about);
    }

    private static Control LinkRow(string symbol, string text, string url) => ActionRow(symbol, text, () => AppInfo.Open(url));

    private static Control ActionRow(string symbol, string text, Action click)
    {
        var row = Ui.Row(text, null, new SymbolIcon("chevron-right", 12) { Classes = { "dim" } }, symbol);
        var button = new Button
        {
            Content = row, Classes = { "flat" }, Padding = new Thickness(0), CornerRadius = new CornerRadius(0),
            HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, FontWeight = FontWeight.Normal,
        };
        button.Click += (_, _) => click();
        return button;
    }
}
