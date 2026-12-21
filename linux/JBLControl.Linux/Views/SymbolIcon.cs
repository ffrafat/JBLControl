using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;

namespace JBLControl.Linux.Views;

/// <summary>
/// A symbolic icon in the style of GNOME's Adwaita icons: one-color line art on a 16-unit grid, drawn in the
/// surrounding text color (so it follows buttons, selection and dark mode). The Linux stand-in for SF Symbols on
/// the Mac and Segoe Fluent Icons on Windows.
/// </summary>
public sealed class SymbolIcon : Control
{
    public static readonly StyledProperty<string> SymbolProperty = AvaloniaProperty.Register<SymbolIcon, string>(nameof(Symbol), "");
    public static readonly StyledProperty<IBrush?> ForegroundProperty = TextElement.ForegroundProperty.AddOwner<SymbolIcon>();
    public static readonly StyledProperty<double> SizeProperty = AvaloniaProperty.Register<SymbolIcon, double>(nameof(Size), 16);

    static SymbolIcon()
    {
        AffectsRender<SymbolIcon>(SymbolProperty, ForegroundProperty);
        AffectsMeasure<SymbolIcon>(SizeProperty);
    }

    public SymbolIcon() { }

    public SymbolIcon(string symbol, double size = 16)
    {
        Symbol = symbol;
        Size = size;
    }

    public string Symbol { get => GetValue(SymbolProperty); set => SetValue(SymbolProperty, value); }
    public IBrush? Foreground { get => GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public double Size { get => GetValue(SizeProperty); set => SetValue(SizeProperty, value); }

    protected override Size MeasureOverride(Size availableSize) => new(Size, Size);

    public override void Render(DrawingContext context)
    {
        if (!Symbols.TryGetValue(Symbol, out var symbol) || Foreground is not { } brush) return;
        double scale = Math.Min(Bounds.Width, Bounds.Height) / 16;
        using (context.PushTransform(Matrix.CreateScale(scale, scale)))
        {
            var pen = new Pen(brush, 1.5, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            if (symbol.Stroke is { } stroke) context.DrawGeometry(null, pen, stroke);
            if (symbol.Fill is { } fill) context.DrawGeometry(brush, null, fill);
        }
    }

    private sealed record Shape(Geometry? Stroke, Geometry? Fill);

    private static Shape S(string? stroke, string? fill = null) =>
        new(stroke is null ? null : StreamGeometry.Parse(stroke), fill is null ? null : StreamGeometry.Parse(fill));

    /// <summary>The app's symbols, named like their SF Symbols counterparts where there is one.</summary>
    private static readonly Dictionary<string, Shape> Symbols = new()
    {
        ["bluetooth"] = S("M4.5 5 L11.5 11 L8 14 L8 2 L11.5 5 L4.5 11"),
        ["bluetooth-off"] = S("M4.5 5 L11.5 11 L8 14 L8 2 L11.5 5 L4.5 11 M2 2 L14 14"),
        ["search"] = S("M2.5 7 A4.5 4.5 0 1 0 11.5 7 A4.5 4.5 0 1 0 2.5 7 Z M10.3 10.3 L14 14"),
        ["speaker"] = S("M4.5 1.5 H11.5 A1.5 1.5 0 0 1 13 3 V13 A1.5 1.5 0 0 1 11.5 14.5 H4.5 A1.5 1.5 0 0 1 3 13 V3 A1.5 1.5 0 0 1 4.5 1.5 Z M5.5 9.5 A2.5 2.5 0 1 0 10.5 9.5 A2.5 2.5 0 1 0 5.5 9.5 Z",
            "M7.2 4.8 A0.8 0.8 0 1 0 8.8 4.8 A0.8 0.8 0 1 0 7.2 4.8 Z"),
        ["speaker-wide"] = S("M4 4 H12 A4 4 0 0 1 12 12 H4 A4 4 0 0 1 4 4 Z M4.5 8 A1.5 1.5 0 1 0 7.5 8 A1.5 1.5 0 1 0 4.5 8 Z M8.5 8 A1.5 1.5 0 1 0 11.5 8 A1.5 1.5 0 1 0 8.5 8 Z"),
        ["volume-0"] = S("M2 6 H4.5 L8 3 V13 L4.5 10 H2 Z"),
        ["volume-1"] = S("M2 6 H4.5 L8 3 V13 L4.5 10 H2 Z M10.5 6.2 A2.5 2.5 0 0 1 10.5 9.8"),
        ["volume-2"] = S("M2 6 H4.5 L8 3 V13 L4.5 10 H2 Z M10.5 6.2 A2.5 2.5 0 0 1 10.5 9.8 M12 4.5 A5 5 0 0 1 12 11.5"),
        ["volume-3"] = S("M2 6 H4.5 L8 3 V13 L4.5 10 H2 Z M10.5 6.2 A2.5 2.5 0 0 1 10.5 9.8 M12 4.5 A5 5 0 0 1 12 11.5 M13.5 2.8 A7.5 7.5 0 0 1 13.5 13.2"),
        ["volume-muted"] = S("M2 6 H4.5 L8 3 V13 L4.5 10 H2 Z M10.5 6 L14.5 10 M14.5 6 L10.5 10"),
        ["waveform"] = S("M2 7 V9 M4.5 5 V11 M7 2.5 V13.5 M9.5 5.5 V10.5 M12 4 V12 M14.5 7 V9"),
        ["bolt"] = S(null, "M9.5 1 L3 9 H7.5 L6.5 15 L13 7 H8.5 Z"),
        ["leaf"] = S("M3 13 C3 6.5 7 3 13.5 2.5 C13 9 9.5 13 3 13 Z M3 13 L9.5 6.5"),
        ["mic"] = S("M6 3 A2 2 0 0 1 10 3 V8 A2 2 0 0 1 6 8 Z M3.5 7.5 A4.5 4.5 0 0 0 12.5 7.5 M8 12 V14.5"),
        ["flame"] = S("M8 14.5 C5 14.5 3.5 12.5 3.5 10 C3.5 7 6 5.5 7 1.5 C9.5 4 12.5 6.5 12.5 10 C12.5 12.5 11 14.5 8 14.5 Z M8 14.5 C6.8 14.5 6 13.5 6 12.3 C6 11 7 10 7.5 8.5 C8.8 9.8 10 10.8 10 12.3 C10 13.5 9.2 14.5 8 14.5 Z"),
        ["equalizer"] = S("M4 2 V14 M8 2 V14 M12 2 V14 M2.5 10 H5.5 M6.5 5 H9.5 M10.5 8 H13.5"),
        ["reset"] = S("M3.5 8 A4.5 4.5 0 1 0 5 4.6 M2.8 2.3 L3.4 5.3 L6.3 4.6"),
        ["bookmark"] = S("M4 2 H12 V14 L8 11 L4 14 Z"),
        ["lock"] = S("M3.5 7 H12.5 V14 H3.5 Z M5.5 7 V5 A2.5 2.5 0 0 1 10.5 5 V7"),
        ["lock-open"] = S("M3.5 7 H12.5 V14 H3.5 Z M5.5 7 V5 A2.5 2.5 0 0 1 10.3 4"),
        ["chevron-right"] = S("M6 3.5 L10.5 8 L6 12.5"),
        ["chevron-down"] = S("M3.5 6 L8 10.5 L12.5 6"),
        ["settings"] = S("M2 4.5 H4 M7.6 4.5 H14 M2 11.5 H8.4 M12 11.5 H14 M4 4.5 A1.8 1.8 0 1 0 7.6 4.5 A1.8 1.8 0 1 0 4 4.5 Z M8.4 11.5 A1.8 1.8 0 1 0 12 11.5 A1.8 1.8 0 1 0 8.4 11.5 Z"),
        ["info"] = S("M1.5 8 A6.5 6.5 0 1 0 14.5 8 A6.5 6.5 0 1 0 1.5 8 Z M8 7.2 V11.5", "M7.1 4.7 A0.9 0.9 0 1 0 8.9 4.7 A0.9 0.9 0 1 0 7.1 4.7 Z"),
        ["cup"] = S("M3 6 H11 V10 A3 3 0 0 1 8 13 H6 A3 3 0 0 1 3 10 Z M11 7 H12.3 A1.5 1.5 0 0 1 12.3 10 H11 M5.5 1.8 V3.8 M8.5 1.8 V3.8"),
        ["refresh"] = S("M13 8 A5 5 0 1 1 11.5 4.4 M12.3 1.4 L11.8 4.7 L8.6 4.3"),
        ["copy"] = S("M5.5 5.5 H13.5 V13.5 H5.5 Z M3 10.5 H2.5 V2.5 H10.5 V3"),
        ["report"] = S("M2.5 2.5 H13.5 V11 H7 L4 13.5 V11 H2.5 Z M8 5 V7.2", "M7.25 8.9 A0.75 0.75 0 1 0 8.75 8.9 A0.75 0.75 0 1 0 7.25 8.9 Z"),
        ["code"] = S("M5.5 4.5 L2 8 L5.5 11.5 M10.5 4.5 L14 8 L10.5 11.5"),
        ["check"] = S("M3 8.5 L6.5 12 L13 4.5"),
        ["window"] = S("M2 3 H14 V13 H2 Z M2 6 H14"),
        ["warning"] = S("M8 2 L14.5 13.5 H1.5 Z M8 6.5 V9.5", "M7.25 11.3 A0.75 0.75 0 1 0 8.75 11.3 A0.75 0.75 0 1 0 7.25 11.3 Z"),
        ["battery-bolt"] = S(null, "M9 1 L3.5 8.5 H7.2 L6.5 15 L12.5 7 H8.6 Z"),
        ["lightbulb"] = S("M5.5 10.2 C4.2 9.2 3.5 7.7 3.5 6 A4.5 4.5 0 1 1 12.5 6 C12.5 7.7 11.8 9.2 10.5 10.2 V11.5 H5.5 Z M6 13.8 H10"),
        ["dot"] = S(null, "M4 8 A4 4 0 1 0 12 8 A4 4 0 1 0 4 8 Z"),
    };

    /// <summary>The symbol for a preset, from its SF Symbol name in the catalog.</summary>
    public static string ForPreset(string sfSymbol) => sfSymbol switch
    {
        "waveform" => "waveform",
        "bolt.fill" => "bolt",
        "leaf.fill" => "leaf",
        "music.mic" => "mic",
        "flame.fill" => "flame",
        "speaker.wave.3.fill" => "volume-3",
        _ => "equalizer",
    };
}
