using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Threading;
using JBLControlKit.Windows;

namespace JBLControl.Linux.Views;

/// <summary>
/// The speaker's controls: searching state, header (photo, name, model, battery), volume, presets and the custom
/// equalizer. A port of the Windows app's SpeakerPanel and Sources/JBLControl/Views/PanelView.swift, built in code
/// and re-rendered from the speaker's state whenever it changes.
/// </summary>
public sealed class SpeakerPanel : UserControl
{
    private readonly SpeakerManager speaker;
    private readonly KeepAwake keepAwake;
    private readonly SpeakerVolume volume = new();
    private readonly DispatcherTimer volumeTimer = new() { Interval = TimeSpan.FromSeconds(1) };
    private bool settingVolumeSlider;
    private DateTimeOffset lastVolumeDrag;
    private bool refreshingVolume;

    // Searching
    private readonly Border searchingCard;
    private readonly SymbolIcon searchingIcon = new("search", 40);
    private readonly TextBlock searchingTitle = new() { Classes = { "title-4" }, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock searchingDetail = new() { Classes = { "dim" }, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, MaxWidth = 420 };
    private readonly Button bluetoothButton = new() { HorizontalAlignment = HorizontalAlignment.Center, Classes = { "pill" } };
    private readonly StackPanel nearbyPanel = new() { Spacing = 8, IsVisible = false };
    private readonly WrapPanel nearbyChips = new() { HorizontalAlignment = HorizontalAlignment.Center };
    private string chipsBuiltFor = "";

    // Header
    private readonly Grid header = new() { ColumnDefinitions = new ColumnDefinitions("Auto,*"), IsVisible = false };
    private readonly Panel artwork = new() { Width = 150, Height = 150 };
    private (SpeakerModel? Model, byte? Color)? artworkBuiltFor;
    private readonly TextBlock title = new() { Classes = { "title-1" }, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock subtitle = new() { Classes = { "dim" }, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly ContentControl badgeHost = new();
    private readonly Border batteryPill = new() { Classes = { "pill" }, Padding = new Thickness(9, 3) };
    private readonly Border batteryOutline = new() { Width = 40, Height = 19, CornerRadius = new CornerRadius(4), BorderThickness = new Thickness(1.2) };
    private readonly Border batteryFill = new() { CornerRadius = new CornerRadius(2.5), Margin = new Thickness(1.5), HorizontalAlignment = HorizontalAlignment.Left };
    private readonly SymbolIcon batteryBolt = new("battery-bolt", 10);
    private readonly TextBlock batteryText = new() { FontWeight = FontWeight.Bold, VerticalAlignment = VerticalAlignment.Center };
    private readonly StackPanel batteryGlyph = new() { Orientation = Orientation.Horizontal, Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button keepAwakeCup = new() { Classes = { "flat" }, Padding = new Thickness(2), MinHeight = 0 };
    private readonly SymbolIcon cupIcon = new("cup", 15);

    // Volume
    private readonly Border volumeRow = new() { Classes = { "card" }, CornerRadius = new CornerRadius(999), Padding = new Thickness(6, 2, 16, 2), IsVisible = false };
    private readonly Button muteButton = new() { Classes = { "flat", "circular" } };
    private readonly SymbolIcon muteIcon = new("volume-2");
    private readonly Slider volumeSlider = new() { Minimum = 0, Maximum = 100, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock volumeText = new() { Classes = { "dim", "caption" }, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };

    // Equalizer
    private readonly Border lockedNotice;
    private readonly UniformGrid presetGrid = new() { Rows = 1, IsVisible = false };
    private SpeakerModel? presetsBuiltFor;
    private readonly List<(ToggleButton Button, EQPreset Preset)> presetButtons = new();
    private readonly Border bassBoostCard;
    private readonly StackPanel bassBoostButtons = new() { Orientation = Orientation.Horizontal, Spacing = 4, HorizontalAlignment = HorizontalAlignment.Right };
    private readonly List<(ToggleButton Button, BassBoostMode Mode)> bassBoostModeButtons = new();
    private readonly SymbolIcon bassBoostLightIcon = new("lightbulb");
    private readonly ToggleSwitch bassBoostLightSwitch = new() { OnContent = null, OffContent = null, MinWidth = 0 };
    private bool settingLightSwitch;
    private readonly Border equalizerCard;
    private readonly TextBlock savedName = new() { Classes = { "dim", "caption" }, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 140, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StackPanel lockedLabel = new() { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
    private readonly Button savedButton;
    private readonly Button resetButton;
    private readonly EqualizerControl equalizer = new();
    private readonly Button experimentalButton = new() { HorizontalAlignment = HorizontalAlignment.Center, Classes = { "pill", "small" }, IsVisible = false };
    private readonly Border noEqCard;
    private readonly TextBlock noEqText = new() { Classes = { "heading" }, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap };

    public event Action? Rendered;

    public SpeakerPanel(SpeakerManager speaker, KeepAwake keepAwake)
    {
        this.speaker = speaker;
        this.keepAwake = keepAwake;

        // Searching (SearchingView.swift)
        bluetoothButton.Click += (_, _) =>
        {
            if (speaker.UnavailableReason is null) speaker.TurnBluetoothOn();
            else AppInfo.OpenBluetoothSettings();
        };
        nearbyPanel.Children.Add(new TextBlock { Text = "NEARBY", FontSize = 11, FontWeight = FontWeight.Bold, LetterSpacing = 0.6, HorizontalAlignment = HorizontalAlignment.Center, Classes = { "dim" } });
        nearbyPanel.Children.Add(nearbyChips);
        searchingIcon.HorizontalAlignment = HorizontalAlignment.Center;
        searchingCard = Ui.Card(new StackPanel
        {
            Spacing = 12,
            Children = { searchingIcon, searchingTitle, searchingDetail, bluetoothButton, nearbyPanel },
        }, new Thickness(24, 32));

        // Header (HeaderView.swift)
        artwork.Margin = new Thickness(0, 0, 20, 0);
        header.Children.Add(artwork);
        var subtitleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { subtitle, badgeHost } };
        var connectedPill = new Border
        {
            Classes = { "pill" },
            Child = new StackPanel
            {
                Orientation = Orientation.Horizontal, Spacing = 6,
                Children =
                {
                    new Ellipse { Width = 8, Height = 8, Fill = new SolidColorBrush(Color.FromRgb(0x33, 0xD1, 0x7A)), VerticalAlignment = VerticalAlignment.Center },
                    new TextBlock { Text = "Connected", FontSize = 13, FontWeight = FontWeight.SemiBold },
                },
            },
        };
        var batteryGrid = new Grid { Width = 40, Height = 19 };
        batteryGrid.Children.Add(batteryOutline);
        batteryGrid.Children.Add(batteryFill);
        batteryGrid.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 1, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Children = { batteryBolt, batteryText },
        });
        batteryBolt.VerticalAlignment = VerticalAlignment.Center;
        batteryGlyph.Children.Add(batteryGrid);
        batteryGlyph.Children.Add(new Border { Width = 2.5, Height = 7, CornerRadius = new CornerRadius(1), VerticalAlignment = VerticalAlignment.Center, Name = "Nub" });
        keepAwakeCup.Content = cupIcon;
        keepAwakeCup.Click += (_, _) => keepAwake.IsEnabled = false;
        batteryPill.Child = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { batteryGlyph, keepAwakeCup } };
        var pills = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Margin = new Thickness(0, 4, 0, 0), Children = { connectedPill, batteryPill } };
        var info = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center, Children = { title, subtitleRow, pills } };
        Grid.SetColumn(info, 1);
        header.Children.Add(info);

        // Volume (VolumeRow.swift)
        muteButton.Content = muteIcon;
        muteButton.Click += (_, _) =>
        {
            volume.SetMuted(!volume.IsMuted);
            RenderVolume();
        };
        volumeSlider.ValueChanged += (_, e) =>
        {
            if (settingVolumeSlider) return;
            lastVolumeDrag = DateTimeOffset.Now;
            volume.SetLevel((float)(e.NewValue / 100));
            RenderVolume();
        };
        Avalonia.Automation.AutomationProperties.SetName(volumeSlider, "Volume");
        var volumeGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,44"), ColumnSpacing = 10 };
        volumeGrid.Children.Add(muteButton);
        Grid.SetColumn(volumeSlider, 1);
        volumeGrid.Children.Add(volumeSlider);
        Grid.SetColumn(volumeText, 2);
        volumeGrid.Children.Add(volumeText);
        volumeRow.Child = volumeGrid;
        volumeTimer.Tick += async (_, _) => await RefreshVolumeAsync();

        // Locked notice (EQLockedNotice)
        var unlock = new Button { Content = "Unlock", Classes = { "small" } };
        unlock.Click += (_, _) => speaker.EqLocked = false;
        var lockedGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), ColumnSpacing = 10 };
        lockedGrid.Children.Add(new SymbolIcon("lock", 14) { VerticalAlignment = VerticalAlignment.Center });
        var lockedText = new TextBlock { Text = "Equalizer locked", VerticalAlignment = VerticalAlignment.Center, Classes = { "dim" } };
        Grid.SetColumn(lockedText, 1);
        lockedGrid.Children.Add(lockedText);
        Grid.SetColumn(unlock, 2);
        lockedGrid.Children.Add(unlock);
        lockedNotice = new Border { Classes = { "card" }, CornerRadius = new CornerRadius(999), Padding = new Thickness(16, 5, 6, 5), Child = lockedGrid, IsVisible = false };

        // Equalizer card (EqualizerView.swift)
        equalizer.GainChanged += (band, gain) => speaker.SetCustomGain(gain, band);
        lockedLabel.Children.Add(new SymbolIcon("lock", 12) { Classes = { "dim" } });
        lockedLabel.Children.Add(new TextBlock { Text = "Locked", Classes = { "dim", "caption" } });
        ToolTip.SetTip(lockedLabel, "The equalizer is locked. Unlock it in Settings or the tray menu.");
        savedButton = Ui.IconButton("bookmark", "Saved", () => { }, "small");
        savedButton.Flyout = new MenuFlyout { Placement = PlacementMode.BottomEdgeAlignedRight };
        ((MenuFlyout)savedButton.Flyout).Opening += (_, _) => BuildSavedMenu();
        ToolTip.SetTip(savedButton, "Save this curve, or switch to one you saved");
        resetButton = Ui.IconButton("reset", "Reset", () => speaker.ResetCustom(), "small");
        experimentalButton.Click += (_, _) => speaker.AllowExperimentalWrites = true;
        ToolTip.SetTip(experimentalButton, "EQ changes on this model use JBL's protocol but haven't been tested on hardware yet.");
        var eqHeader = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        eqHeader.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center,
            Children = { new SymbolIcon("equalizer"), new TextBlock { Text = "Equalizer", Classes = { "heading" }, VerticalAlignment = VerticalAlignment.Center }, savedName },
        });
        var eqActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { lockedLabel, savedButton, resetButton } };
        Grid.SetColumn(eqActions, 1);
        eqHeader.Children.Add(eqActions);
        equalizerCard = Ui.Card(new StackPanel { Spacing = 14, Children = { eqHeader, equalizer, experimentalButton } }, new Thickness(18, 14, 18, 14));
        equalizerCard.IsVisible = false;

        var bassModeRow = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*"), Margin = new Thickness(0, 0, 0, 8) };
        bassModeRow.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center,
            Children = { new SymbolIcon("speaker-wide"), new TextBlock { Text = "Bass Boost", Classes = { "dim", "caption" }, VerticalAlignment = VerticalAlignment.Center } },
        });
        foreach (var mode in new[] { BassBoostMode.Off, BassBoostMode.Deep, BassBoostMode.Punchy })
        {
            var button = new ToggleButton
            {
                Content = mode.Label(),
                CornerRadius = new CornerRadius(999),
                Padding = new Thickness(10, 4),
                FontSize = 12,
            };
            button.Click += (_, _) =>
            {
                speaker.SetBassBoost(mode);
                Render();
            };
            bassBoostButtons.Children.Add(button);
            bassBoostModeButtons.Add((button, mode));
        }
        Grid.SetColumn(bassBoostButtons, 1);
        bassModeRow.Children.Add(bassBoostButtons);

        bassBoostLightSwitch.IsCheckedChanged += (_, _) =>
        {
            if (settingLightSwitch) return;
            speaker.SetBassBoostLight(bassBoostLightSwitch.IsChecked ?? false);
        };
        var bassLightRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), Margin = new Thickness(0, 8, 0, 0) };
        bassLightRow.Children.Add(new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center,
            Children = { bassBoostLightIcon, new TextBlock { Text = "Bass Boost Light", Classes = { "dim", "caption" }, VerticalAlignment = VerticalAlignment.Center } },
        });
        Grid.SetColumn(bassBoostLightSwitch, 1);
        bassLightRow.Children.Add(bassBoostLightSwitch);

        bassBoostCard = Ui.Card(new StackPanel
        {
            Children = { bassModeRow, new Border { Classes = { "row-separator" } }, bassLightRow },
        }, new Thickness(14, 10));
        bassBoostCard.IsVisible = false;

        noEqCard = Ui.Card(new StackPanel
        {
            Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center,
            Children =
            {
                new SymbolIcon("equalizer", 24) { HorizontalAlignment = HorizontalAlignment.Center, Classes = { "dim" } },
                noEqText,
                new TextBlock
                {
                    Text = "Copy Diagnostics from the tray menu or below and open an issue to help add support.",
                    Classes = { "dim", "caption" }, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap,
                },
            },
        });
        noEqCard.IsVisible = false;

        Content = new StackPanel
        {
            Spacing = 16,
            Children = { searchingCard, header, volumeRow, lockedNotice, presetGrid, bassBoostCard, equalizerCard, noEqCard },
        };

        speaker.PropertyChanged += (_, _) => Render();
        keepAwake.PropertyChanged += (_, _) => Render();
        AttachedToVisualTree += (_, _) =>
        {
            volumeTimer.Start();
            _ = RefreshVolumeAsync();
        };
        DetachedFromVisualTree += (_, _) => volumeTimer.Stop();
        ActualThemeVariantChanged += (_, _) => Render();
        Render();
    }

    public void Render()
    {
        bool connected = speaker.Status == SpeakerStatus.Connected;
        var model = speaker.Model;
        bool ready = connected && speaker.Eq is not null;

        RenderSearching(connected);
        header.IsVisible = connected;
        if (connected) RenderHeader(model);
        RenderVolume();

        bool hasEq = model?.HasEq ?? false;
        var presets = model?.PickerPresets ?? new List<EQPreset>();
        presetGrid.IsVisible = connected && hasEq && presets.Count > 1;
        if (connected && hasEq) RenderPresets(model!, presets, enabled: ready && speaker.CanEditEq);
        RenderBassBoost(connected, model);
        lockedNotice.IsVisible = connected && hasEq && speaker.CanWrite && speaker.EqLocked;

        // Presets are fixed tunings; the equalizer only appears for Custom (or models without presets).
        bool showEq = connected && hasEq && (speaker.IsCustomActive || presets.Count <= 1);
        equalizerCard.IsVisible = showEq;
        if (showEq)
        {
            EQBand[]? curve = model!.Family is ProtocolFamily.LegacyParametric or ProtocolFamily.Protocol4Parametric
                or ProtocolFamily.Protocol4Quantized
                ? EQLayouts.ParametricShape.Zip(speaker.CustomGains, (b, g) => new EQBand(b.Type, b.Frequency, g, b.Q)).ToArray()
                : null;
            equalizer.Update(model.CustomBands, speaker.CustomGains, curve, speaker.CanEditEq, ready);
            resetButton.IsVisible = speaker.CanEditEq;
            resetButton.IsEnabled = ready;
            savedButton.IsVisible = speaker.CanEditEq;
            savedButton.IsEnabled = ready;
            lockedLabel.IsVisible = speaker.CanWrite && speaker.EqLocked;
            savedName.Text = speaker.ActiveSavedCurve?.Name ?? "";
            // Models not yet confirmed on hardware need an explicit opt-in before EQ writes.
            experimentalButton.IsVisible = speaker.Eq is not null && !speaker.CanWrite;
            experimentalButton.Content = $"Enable experimental EQ for {model.ShortName}";
        }

        noEqCard.IsVisible = connected && !hasEq;
        noEqText.Text = model is null ? "This speaker isn't in the catalog yet." : "JBL's app has no EQ for this model.";
        Rendered?.Invoke();
    }

    private void RenderSearching(bool connected)
    {
        searchingCard.IsVisible = !connected;
        if (connected) return;
        bool off = speaker.Status == SpeakerStatus.BluetoothOff;
        bool looking = speaker.Status is SpeakerStatus.Searching or SpeakerStatus.Connecting;
        string? unavailable = speaker.UnavailableReason;
        searchingIcon.Symbol = off ? "bluetooth-off" : "search";
        searchingIcon.Opacity = off ? 0.55 : 1;
        Ui.Tint(searchingIcon, off ? "DimFg" : "AccentBg");
        searchingTitle.Text = speaker.Status switch
        {
            SpeakerStatus.BluetoothOff when unavailable is not null => unavailable,
            SpeakerStatus.BluetoothOff => "Bluetooth is off",
            SpeakerStatus.Connecting when speaker.ConnectingName is { Length: > 0 } n => $"Connecting to {n}…",
            _ => "Looking for JBL speakers…",
        };
        searchingDetail.Text = unavailable switch
        {
            "BlueZ isn't running" => "JBLControl uses BlueZ, Linux's Bluetooth service. Install it (the bluez package) and start it with: systemctl enable --now bluetooth",
            "No Bluetooth adapter" => "Plug in a Bluetooth adapter (Bluetooth 4.0 or later), or turn Bluetooth on in your computer's firmware settings.",
            _ when off => "Turn Bluetooth on to connect to your speaker.",
            _ => "Turn your speaker on nearby. If JBL Portable is open on your phone, close it — the speaker takes one control connection at a time.",
        };
        bluetoothButton.IsVisible = off && unavailable != "BlueZ isn't running";
        bluetoothButton.Content = unavailable is null ? "Turn Bluetooth On" : "Open Bluetooth Settings";
        if (unavailable is null) bluetoothButton.Classes.Add("suggested");
        else bluetoothButton.Classes.Remove("suggested");

        var switchable = speaker.Switchable;
        bool nearby = looking && switchable.Count > 0;
        nearbyPanel.IsVisible = nearby;
        if (nearby) RenderChips(switchable);
    }

    /// <summary>SpeakerSwitcher.swift: one chip per nearby speaker, the active one highlighted.</summary>
    private void RenderChips(List<DiscoveredSpeaker> speakers)
    {
        string key = $"{speaker.ActiveAddress}|{speaker.Status}|" + string.Join(",", speakers.Select(s => $"{s.Address}:{s.Name}"));
        if (key == chipsBuiltFor) return;
        chipsBuiltFor = key;
        nearbyChips.Children.Clear();
        foreach (var s in speakers)
        {
            bool active = s.Address == speaker.ActiveAddress;
            var chip = new ToggleButton
            {
                IsChecked = active,
                CornerRadius = new CornerRadius(999),
                Margin = new Thickness(3),
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 6,
                    Children = { new SymbolIcon(SpeakerNames.Symbol(s.Model?.FormFactor), 14), new TextBlock { Text = SpeakerNames.Label(s), VerticalAlignment = VerticalAlignment.Center } },
                },
            };
            ToolTip.SetTip(chip, s.Model is { } m ? $"{s.Name} — {m.Name}" : s.Name);
            chip.Click += (_, _) =>
            {
                chip.IsChecked = active;
                speaker.Choose(s);
            };
            nearbyChips.Children.Add(chip);
        }
    }

    private void RenderHeader(SpeakerModel? model)
    {
        title.Text = speaker.Name ?? model?.Name ?? "JBL Speaker";
        subtitle.Text = model is null
            ? (speaker.ProductId is { } pid ? $"Unknown model {pid:X4}" : "Looking for speakers…")
            : speaker.ColorCode is { } code ? $"{model.ShortName} · {model.Color(code).Name}" : model.ShortName;
        badgeHost.Content = model is { Support: not SupportLevel.Verified } m ? SupportBadges.Make(m.Support) : null;

        int? level = speaker.Battery;
        bool awake = keepAwake.State != KeepAwakeState.Off;
        batteryPill.IsVisible = level is not null || awake;
        batteryGlyph.IsVisible = level is not null;
        var outline = Ui.Brush(this, "DimFg");
        batteryOutline.BorderBrush = outline;
        if (batteryGlyph.Children[1] is Border nub) nub.Background = outline;
        if (level is { } l)
        {
            batteryFill.Width = Math.Max(2, (40 - 3) * Math.Clamp(l, 0, 100) / 100.0);
            // Green from 50%, yellow from 30%, orange, then red at the low-battery threshold; green while charging.
            // Softened so the digits, which sit over the filled and the empty part alike, stay readable.
            batteryFill.Background = new SolidColorBrush((speaker.Charging ? BatteryTier.High : BatteryTiers.For(l)) switch
            {
                BatteryTier.High => Color.FromArgb(0x99, 0x33, 0xD1, 0x7A),
                BatteryTier.Medium => Color.FromArgb(0xA6, 0xF6, 0xD3, 0x2D),
                BatteryTier.Low => Color.FromArgb(0xA6, 0xFF, 0xA3, 0x48),
                _ => Color.FromArgb(0xBF, 0xED, 0x33, 0x3B),
            });
            batteryBolt.IsVisible = speaker.Charging;
            batteryText.Text = l.ToString();
            batteryText.FontSize = l >= 100 ? 11 : 12.5;
            ToolTip.SetTip(batteryGlyph, speaker.Charging ? $"Battery {l}%, charging" : $"Battery {l}%");
        }
        keepAwakeCup.IsVisible = awake;
        if (awake)
        {
            bool active = keepAwake.State == KeepAwakeState.Active;
            Ui.Tint(cupIcon, active ? "AccentBg" : "DimFg");
            ToolTip.SetTip(keepAwakeCup, active
                ? "Keeping the speaker awake. Click to turn off."
                : "Keep Awake is on, but this speaker isn't your computer's sound output, so it can't be kept awake. "
                  + "Choose it in your sound settings. Click to turn off.");
        }

        if (artworkBuiltFor is not { } built || built.Model != model || built.Color != speaker.ColorCode)
        {
            artworkBuiltFor = (model, speaker.ColorCode);
            SpeakerArtwork.Fill(artwork, artwork.Width, model, speaker.ColorCode, () =>
                artworkBuiltFor is { } still && still.Model == model && still.Color == speaker.ColorCode);
        }
    }

    private void RenderPresets(SpeakerModel model, List<EQPreset> presets, bool enabled)
    {
        if (presetsBuiltFor != model)
        {
            presetsBuiltFor = model;
            presetButtons.Clear();
            presetGrid.Children.Clear();
            presetGrid.Columns = presets.Count;
            foreach (var preset in presets)
            {
                var button = new ToggleButton
                {
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    MinHeight = 62,
                    Margin = new Thickness(3, 0),
                    Padding = new Thickness(2, 8),
                    CornerRadius = new CornerRadius(12),
                    Content = new StackPanel
                    {
                        Spacing = 6,
                        Children =
                        {
                            new SymbolIcon(SymbolIcon.ForPreset(preset.Symbol), 18) { HorizontalAlignment = HorizontalAlignment.Center },
                            new TextBlock { Text = preset.Name, FontSize = 12, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis },
                        },
                    },
                };
                button.Click += (_, _) =>
                {
                    speaker.Select(preset);
                    Render(); // puts the checks back where the speaker's state says, also when the click was refused
                };
                presetGrid.Children.Add(button);
                presetButtons.Add((button, preset));
            }
        }
        var active = speaker.Eq?.ActiveCategory;
        foreach (var (button, preset) in presetButtons)
        {
            button.IsChecked = preset.Category == active;
            button.IsEnabled = enabled;
        }
    }

    private void RenderBassBoost(bool connected, SpeakerModel? model)
    {
        bool show = connected && model?.HasBassBoost == true;
        bassBoostCard.IsVisible = show;
        if (!show) return;
        foreach (var (button, mode) in bassBoostModeButtons)
        {
            button.IsChecked = speaker.BassBoost == mode;
            button.IsEnabled = speaker.CanWrite;
        }
        bool lightOn = speaker.BassBoostLight ?? true;
        bassBoostLightIcon.Opacity = lightOn ? 1.0 : 0.5;
        settingLightSwitch = true;
        try
        {
            bassBoostLightSwitch.IsChecked = lightOn;
            bassBoostLightSwitch.IsEnabled = speaker.CanWrite && speaker.BassBoostLight is not null;
        }
        finally
        {
            settingLightSwitch = false;
        }
    }

    // MARK: Volume

    private async Task RefreshVolumeAsync()
    {
        if (refreshingVolume || speaker.Status != SpeakerStatus.Connected) return;
        refreshingVolume = true;
        try
        {
            await volume.RefreshAsync(speaker.Name);
            bool was = volumeRow.IsVisible;
            RenderVolume();
            if (was != volumeRow.IsVisible) Rendered?.Invoke();
        }
        finally
        {
            refreshingVolume = false;
        }
    }

    private void RenderVolume()
    {
        bool visible = speaker.Status == SpeakerStatus.Connected && volume.IsAvailable;
        volumeRow.IsVisible = visible;
        if (!visible) return;
        float level = volume.IsMuted ? 0 : volume.Level;
        muteIcon.Symbol = volume.IsMuted ? "volume-muted" : level == 0 ? "volume-0" : level < 0.34 ? "volume-1" : level < 0.67 ? "volume-2" : "volume-3";
        ToolTip.SetTip(muteButton, volume.IsMuted ? "Unmute" : "Mute");
        volumeText.Text = $"{Math.Round(level * 100)}%";
        // Don't fight the slider while it's being dragged.
        if (DateTimeOffset.Now - lastVolumeDrag < TimeSpan.FromSeconds(1.5)) return;
        settingVolumeSlider = true;
        volumeSlider.Value = Math.Round(level * 100);
        settingVolumeSlider = false;
    }

    // MARK: Saved curves

    /// <summary>The Saved menu, rebuilt each time it opens: saved curves, Save Current Curve…, Delete.</summary>
    private void BuildSavedMenu()
    {
        if (savedButton.Flyout is not MenuFlyout menu) return;
        var items = new List<object>();
        var saved = speaker.SavedCurves.ToList();
        var active = speaker.ActiveSavedCurve;
        foreach (var curve in saved)
        {
            var item = new MenuItem
            {
                Header = curve.Name,
                Icon = curve.Id == active?.Id ? new SymbolIcon("check") : null,
            };
            item.Click += (_, _) => speaker.Apply(curve);
            items.Add(item);
        }
        if (saved.Count > 0) items.Add(new Separator());
        var save = new MenuItem { Header = "Save Current Curve…", Icon = new SymbolIcon("bookmark") };
        save.Click += async (_, _) =>
        {
            if (TopLevel.GetTopLevel(this) is not Window owner) return;
            string? text = await Dialogs.AskTextAsync(owner, "Save Curve", "Saving under a name you already use replaces that curve.",
                active?.Name ?? $"My EQ {saved.Count + 1}", "Save", SavedEqs.MaxNameLength);
            if (SavedEqs.CleanName(text) is { } curveName) speaker.SaveCurrentCurve(curveName);
        };
        items.Add(save);
        if (saved.Count > 0)
        {
            var delete = new MenuItem { Header = "Delete" };
            foreach (var curve in saved)
            {
                var item = new MenuItem { Header = curve.Name };
                item.Click += (_, _) => speaker.DeleteSaved(curve);
                delete.Items.Add(item);
            }
            items.Add(delete);
        }
        menu.ItemsSource = items;
    }
}
