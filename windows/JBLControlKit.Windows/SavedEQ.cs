using System.Globalization;

namespace JBLControlKit.Windows;

/// <summary>A custom EQ curve the user saved under a name. Ported from Sources/JBLControlKit/SavedEQ.swift.</summary>
public sealed class SavedEq
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    /// <summary>One gain per band of the layout it was saved for, in dB.</summary>
    public float[] Gains { get; set; } = Array.Empty<float>();
}

/// <summary>Rules for the saved-curve list; the app stores it in settings.json.</summary>
public static class SavedEqs
{
    public const int MaxNameLength = 30;

    /// <summary>Saved curves belong to a band layout, not a model, so every model with the same custom bands
    /// shares them: <c>"125,250,500,1000,2000,4000,8000"</c>.</summary>
    public static string LayoutKey(IEnumerable<EQBandSpec> specs) =>
        string.Join(",", specs.Select(s => ((int)s.Frequency).ToString(CultureInfo.InvariantCulture)));

    /// <summary>The name as it will be stored: trimmed and shortened, or null when nothing is left.</summary>
    public static string? CleanName(string? name)
    {
        string trimmed = (name ?? "").Trim();
        return trimmed.Length == 0 ? null : trimmed.Length > MaxNameLength ? trimmed[..MaxNameLength] : trimmed;
    }

    /// <summary>The list with <paramref name="gains"/> saved as <paramref name="name"/>. A curve with the same name
    /// (ignoring case) is replaced in place; otherwise the new one goes at the end. A blank name changes nothing.</summary>
    public static List<SavedEq> Saving(string name, IReadOnlyList<float> gains, IReadOnlyList<SavedEq> list)
    {
        var result = list.ToList();
        if (CleanName(name) is not { } clean) return result;
        int i = result.FindIndex(s => string.Equals(s.Name, clean, StringComparison.OrdinalIgnoreCase));
        if (i >= 0)
        {
            result[i] = new SavedEq { Id = result[i].Id, Name = clean, Gains = gains.ToArray() };
        }
        else
        {
            result.Add(new SavedEq { Name = clean, Gains = gains.ToArray() });
        }
        return result;
    }

    public static List<SavedEq> Removing(Guid id, IReadOnlyList<SavedEq> list) => list.Where(s => s.Id != id).ToList();

    /// <summary>The saved curve that equals <paramref name="gains"/> (to within 0.01 dB), if any.</summary>
    public static SavedEq? Matching(IReadOnlyList<float> gains, IReadOnlyList<SavedEq> list) =>
        list.FirstOrDefault(s => s.Gains.Length == gains.Count && s.Gains.Zip(gains).All(p => Math.Abs(p.First - p.Second) < 0.01f));

    /// <summary>The gains snapped to each band's range and step, or null when the band count doesn't match.</summary>
    public static float[]? Fitted(IReadOnlyList<float> gains, IReadOnlyList<EQBandSpec> specs)
    {
        if (gains.Count != specs.Count || specs.Count == 0) return null;
        return specs.Zip(gains, (spec, gain) => spec.Snap(gain)).ToArray();
    }
}

/// <summary>The battery colors: green from 50%, yellow from 30%, orange above the low-battery threshold,
/// red at or below it.</summary>
public enum BatteryTier { High, Medium, Low, Critical }

public static class BatteryTiers
{
    public const int LowThreshold = 20;

    public static BatteryTier For(int level) => level switch
    {
        >= 50 => BatteryTier.High,
        >= 30 => BatteryTier.Medium,
        > LowThreshold => BatteryTier.Low,
        _ => BatteryTier.Critical,
    };
}
