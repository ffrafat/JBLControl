using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Controls.Shapes;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;
using JBLControlKit.Windows;

namespace JBLControl.Linux.Views;

/// <summary>
/// Building blocks in the shape of libadwaita's widgets: preference groups (a heading over a boxed list of rows),
/// action rows with a title, a subtitle and a control at the end, switch rows, and buttons with an icon.
/// </summary>
public static class Ui
{
    public static TextBlock Text(string text, params string[] classes)
    {
        var t = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap };
        foreach (var c in classes) t.Classes.Add(c);
        return t;
    }

    /// <summary>A preference group's heading (bold, above its rows).</summary>
    public static TextBlock GroupTitle(string text) => new()
    {
        Text = text,
        FontWeight = FontWeight.Bold,
        Margin = new Thickness(2, 18, 0, 8),
    };

    public static Border Card(Control child, Thickness? padding = null) => new()
    {
        Classes = { "card" },
        Padding = padding ?? new Thickness(16),
        Child = child,
    };

    /// <summary>A boxed list: rows in a card, with separators between them.</summary>
    public static Border BoxedList(params Control[] rows)
    {
        var stack = new StackPanel();
        for (int i = 0; i < rows.Length; i++)
        {
            if (i > 0) stack.Children.Add(new Border { Classes = { "row-separator" } });
            stack.Children.Add(rows[i]);
        }
        return new Border { Classes = { "card" }, Child = stack, ClipToBounds = true };
    }

    /// <summary>An action row: title and subtitle, with an optional control at the end.</summary>
    public static Grid Row(string title, string? subtitle, Control? end = null, string? icon = null)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), MinHeight = 56, Margin = new Thickness(14, 8, 12, 8) };
        if (icon is not null)
        {
            var i = new SymbolIcon(icon) { Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center };
            grid.Children.Add(i);
        }
        var text = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
        text.Children.Add(new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap });
        if (!string.IsNullOrEmpty(subtitle)) text.Children.Add(Text(subtitle, "caption", "dim"));
        Grid.SetColumn(text, 1);
        grid.Children.Add(text);
        if (end is not null)
        {
            end.VerticalAlignment = VerticalAlignment.Center;
            end.Margin = new Thickness(12, 0, 0, 0);
            Grid.SetColumn(end, 2);
            grid.Children.Add(end);
        }
        return grid;
    }

    /// <summary>A switch row (AdwSwitchRow). The whole row toggles the switch.</summary>
    public static Control SwitchRow(string title, string? subtitle, bool isOn, Action<bool> changed)
    {
        var toggle = new ToggleSwitch { IsChecked = isOn, OnContent = null, OffContent = null, MinWidth = 0 };
        Avalonia.Automation.AutomationProperties.SetName(toggle, title);
        toggle.IsCheckedChanged += (_, _) =>
        {
            if ((toggle.IsChecked ?? false) != isOn) changed(toggle.IsChecked ?? false);
        };
        var row = Row(title, subtitle, toggle);
        row.Background = Brushes.Transparent;
        row.Cursor = new Cursor(StandardCursorType.Hand);
        row.PointerReleased += (_, e) =>
        {
            if (e.Source is Visual v && (v == toggle || v.FindAncestorOfType<ToggleSwitch>() == toggle)) return;
            toggle.IsChecked = !(toggle.IsChecked ?? false);
        };
        return row;
    }

    /// <summary>A button with a symbolic icon and a label.</summary>
    public static Button IconButton(string symbol, string text, Action click, params string[] classes)
    {
        var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        content.Children.Add(new SymbolIcon(symbol));
        content.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
        var button = new Button { Content = content };
        foreach (var c in classes) button.Classes.Add(c);
        button.Click += (_, _) => click();
        return button;
    }

    public static Button IconOnlyButton(string symbol, string tip, Action click, params string[] classes)
    {
        var button = new Button { Content = new SymbolIcon(symbol), HorizontalContentAlignment = HorizontalAlignment.Center };
        button.Classes.Add("circular");
        foreach (var c in classes) button.Classes.Add(c);
        ToolTip.SetTip(button, tip);
        Avalonia.Automation.AutomationProperties.SetName(button, tip);
        button.Click += (_, _) => click();
        return button;
    }

    public static IBrush Brush(Control anchor, string key) =>
        anchor.TryFindResource(key, anchor.ActualThemeVariant, out var v) && v is IBrush b ? b : Brushes.Gray;

    /// <summary>Colors an icon with a theme brush and keeps following it (the system accent arrives after the first render,
    /// and the theme can switch between light and dark).</summary>
    public static void Tint(SymbolIcon icon, string key) =>
        icon.Bind(SymbolIcon.ForegroundProperty, icon.GetResourceObservable(key, v => v as IBrush));

    public static Color Rgb(uint rgb) => Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
}

/// <summary>Small modal dialogs in libadwaita's alert-dialog shape: heading, body, optional entry, buttons.</summary>
public static class Dialogs
{
    private static Window Build(string heading, string body, Control? extra, out StackPanel buttons)
    {
        var window = new Window
        {
            Width = 360,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Title = heading,
            SystemDecorations = SystemDecorations.BorderOnly,
        };
        var stack = new StackPanel { Spacing = 10, Margin = new Thickness(24, 28, 24, 24) };
        stack.Children.Add(new TextBlock { Text = heading, Classes = { "title-4" }, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap });
        stack.Children.Add(new TextBlock { Text = body, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, Classes = { "dim" } });
        if (extra is not null)
        {
            extra.Margin = new Thickness(0, 8, 0, 0);
            stack.Children.Add(extra);
        }
        buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 14, 0, 0) };
        stack.Children.Add(buttons);
        window.Content = new Border { Child = stack, Background = window.FindResource("PopoverBg") as IBrush };
        window.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) window.Close(null);
        };
        return window;
    }

    private static Button Choice(Window window, string text, object? result, string? style, StackPanel buttons, int count)
    {
        var button = new Button
        {
            Content = text,
            Width = (360 - 48 - 12 * (count - 1)) / (double)count,
            HorizontalContentAlignment = HorizontalAlignment.Center,
            MinHeight = 40,
            CornerRadius = new CornerRadius(999),
        };
        if (style is not null) button.Classes.Add(style);
        button.Click += (_, _) => window.Close(result);
        buttons.Children.Add(button);
        return button;
    }

    /// <summary>Asks for a name. Null when cancelled.</summary>
    public static async Task<string?> AskTextAsync(Window owner, string heading, string body, string suggested, string action, int maxLength)
    {
        var box = new TextBox { Text = suggested, MaxLength = maxLength, Watermark = "Name" };
        var window = Build(heading, body, box, out var buttons);
        Choice(window, "Cancel", null, null, buttons, 2);
        var ok = Choice(window, action, "ok", "suggested", buttons, 2);
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter) window.Close("ok");
        };
        window.Opened += (_, _) =>
        {
            box.Focus();
            box.SelectAll();
        };
        var result = await window.ShowDialog<object?>(owner);
        return result is "ok" ? box.Text : null;
    }

    /// <summary>Asks to confirm a destructive action.</summary>
    public static async Task<bool> ConfirmAsync(Window owner, string heading, string body, string action)
    {
        var window = Build(heading, body, null, out var buttons);
        Choice(window, "Cancel", null, null, buttons, 2);
        Choice(window, action, "ok", "destructive", buttons, 2);
        return await window.ShowDialog<object?>(owner) is "ok";
    }
}

internal static class SpeakerNames
{
    /// <summary>Advertised names are truncated ("FFR JBL Fli"); fall back to the model name when that reads better.</summary>
    public static string Label(DiscoveredSpeaker s)
    {
        if (s.Model is not { } model) return s.Name;
        string n = s.Name.Trim();
        return n.Length == 0 || model.Name.StartsWith(n, StringComparison.Ordinal) ? model.ShortName : n;
    }

    public static string Symbol(FormFactor? form) => form is FormFactor.Compact ? "speaker" : "speaker-wide";
}

/// <summary>SupportBadge in HeaderView.swift.</summary>
internal static class SupportBadges
{
    public static Border Make(SupportLevel level)
    {
        var tint = level switch
        {
            SupportLevel.Verified => Color.FromRgb(0x2E, 0xA0, 0x4F),
            SupportLevel.Beta => Color.FromRgb(0xF0, 0x8C, 0x00),
            SupportLevel.Experimental => Color.FromRgb(0xA2, 0x5B, 0xE0),
            _ => Color.FromRgb(0x80, 0x80, 0x80),
        };
        var badge = new Border
        {
            CornerRadius = new CornerRadius(999),
            Padding = new Thickness(8, 1, 8, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.FromArgb(0x26, tint.R, tint.G, tint.B)),
            Child = new TextBlock { Text = level.Label(), FontSize = 11.5, FontWeight = FontWeight.Bold, Foreground = new SolidColorBrush(tint) },
        };
        ToolTip.SetTip(badge, level switch
        {
            SupportLevel.Verified => "Confirmed on real hardware.",
            SupportLevel.Beta => "Protocol taken from JBL's app. Reading works; EQ changes are untested on this model.",
            SupportLevel.Experimental => "Newer protocol nobody has tested yet. Please send a diagnostics report.",
            _ => "This model can't be controlled over Bluetooth LE.",
        });
        return badge;
    }
}

/// <summary>
/// Port of Views/SpeakerArtwork.swift: the speaker's photo when one is known for its model and color, otherwise a
/// simplified silhouette per form factor in the speaker's own colors.
/// </summary>
internal static class SpeakerArtwork
{
    /// <summary>Shows the silhouette right away, then swaps in the photo once it's loaded.</summary>
    public static async void Fill(Panel host, double size, SpeakerModel? model, byte? colorCode, Func<bool> stillWanted)
    {
        try
        {
            host.Children.Clear();
            host.Children.Add(Build(model, colorCode, null, size));
            if (model is null) return;
            var bytes = await PhotoStore.PhotoAsync(model.ProductId, colorCode ?? 0);
            if (bytes is null || !stillWanted()) return;
            using var stream = new MemoryStream(bytes);
            var photo = new Bitmap(stream);
            if (!stillWanted()) return;
            host.Children.Clear();
            host.Children.Add(Build(model, colorCode, photo, size));
        }
        catch (Exception ex)
        {
            CrashLog.Write(ex); // keep the silhouette
        }
    }

    public static Control Build(SpeakerModel? model, byte? colorCode, Bitmap? photo, double size)
    {
        var color = model?.Color(colorCode) ?? SpeakerColor.Fallback;
        var form = model?.FormFactor ?? FormFactor.Cylinder;
        double k = size / 104;
        var grid = new Grid { Width = size, Height = size };

        // Soft glow in the speaker's color behind it.
        var glow = Ui.Rgb(color.GradientStart);
        grid.Children.Add(new Ellipse
        {
            Fill = new RadialGradientBrush
            {
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(0x8C, glow.R, glow.G, glow.B), 0),
                    new GradientStop(Color.FromArgb(0x00, glow.R, glow.G, glow.B), 1),
                },
            },
        });

        if (photo is not null)
        {
            double scale = form == FormFactor.Cylinder ? 1.15 : 0.9;
            grid.Children.Add(new Image { Source = photo, Stretch = Stretch.Uniform, RenderTransform = new ScaleTransform(scale, scale) });
            return grid;
        }

        var body = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
            GradientStops = { new GradientStop(Ui.Rgb(color.GradientStart), 0), new GradientStop(Ui.Rgb(color.GradientEnd), 1) },
        };
        var (w, h, radius) = form switch
        {
            FormFactor.Compact => (72.0 * k, 84.0 * k, 22.0 * k),
            FormFactor.Boombox => (100.0 * k, 62.0 * k, 16.0 * k),
            _ => (100.0 * k, 50.0 * k, 25.0 * k),
        };
        if (form == FormFactor.Boombox)
        {
            // Carry handle.
            grid.Children.Add(new Border
            {
                Width = 60 * k, Height = 20 * k, CornerRadius = new CornerRadius(10 * k, 10 * k, 0, 0),
                BorderThickness = new Thickness(5 * k, 5 * k, 5 * k, 0),
                BorderBrush = new SolidColorBrush(Ui.Rgb(color.GradientEnd)), VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 0, h + 16 * k),
            });
        }
        grid.Children.Add(new Border
        {
            Width = w, Height = h, CornerRadius = new CornerRadius(radius), Background = body,
            BorderBrush = new SolidColorBrush(Color.FromArgb(0x30, 0, 0, 0)), BorderThickness = new Thickness(1),
        });
        // Highlight along the top.
        grid.Children.Add(new Border
        {
            Width = w - radius, Height = h * 0.28, CornerRadius = new CornerRadius(h * 0.14),
            Background = new SolidColorBrush(Color.FromArgb(0x30, 0xFF, 0xFF, 0xFF)),
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, h * 0.5),
        });
        // The orange JBL badge.
        grid.Children.Add(new Border
        {
            Width = 28 * k, Height = 13 * k, CornerRadius = new CornerRadius(3 * k),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Background = new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0.5, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(0.5, 1, RelativeUnit.Relative),
                GradientStops = { new GradientStop(Color.FromRgb(0xFF, 0x94, 0x29), 0), new GradientStop(Color.FromRgb(0xE6, 0x2E, 0x33), 1) },
            },
            Child = new TextBlock
            {
                Text = "JBL", FontSize = Math.Max(1, 8 * k), FontWeight = FontWeight.Black, Foreground = Brushes.White,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            },
        });
        return grid;
    }
}
