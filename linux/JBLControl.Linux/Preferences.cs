using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using JBLControlKit.Windows;

namespace JBLControl.Linux;

/// <summary>Where the app keeps its files, following the XDG base directory spec.</summary>
public static class Paths
{
    private static string Xdg(string variable, string fallback)
    {
        string? value = Environment.GetEnvironmentVariable(variable);
        return string.IsNullOrEmpty(value) || !Path.IsPathRooted(value)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), fallback)
            : value;
    }

    public static string Config => Path.Combine(Xdg("XDG_CONFIG_HOME", ".config"), "JBLControl");
    public static string State => Path.Combine(Xdg("XDG_STATE_HOME", ".local/state"), "JBLControl");
    public static string Cache => Path.Combine(Xdg("XDG_CACHE_HOME", ".cache"), "JBLControl");
    public static string Autostart => Path.Combine(Xdg("XDG_CONFIG_HOME", ".config"), "autostart");

    /// <summary>The per-user runtime folder (for the single-instance socket), or the cache folder without one.</summary>
    public static string Runtime
    {
        get
        {
            string? dir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
            return string.IsNullOrEmpty(dir) ? Cache : dir;
        }
    }
}

/// <summary>
/// Settings, saved as JSON in ~/.config/JBLControl/settings.json. The Linux counterpart of Pref + UserDefaults in
/// Sources/JBLControl/Preferences.swift and the Windows app's Preferences.cs, with the same keys and defaults.
/// </summary>
public sealed class Preferences : ObservableObject
{
    private static readonly string FilePath = Path.Combine(Paths.Config, "settings.json");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private static bool loading;

    public static Preferences Shared { get; } = Load();

    private bool autoConnect = true;
    public bool AutoConnect { get => autoConnect; set => Set(ref autoConnect, value); }

    private bool lowBatteryAlert = true;
    public bool LowBatteryAlert { get => lowBatteryAlert; set => Set(ref lowBatteryAlert, value); }

    private bool autoCheckUpdates = true;
    public bool AutoCheckUpdates { get => autoCheckUpdates; set => Set(ref autoCheckUpdates, value); }

    private bool allowExperimentalWrites;
    public bool AllowExperimentalWrites { get => allowExperimentalWrites; set => Set(ref allowExperimentalWrites, value); }

    private bool keepAwake;
    public bool KeepAwake { get => keepAwake; set => Set(ref keepAwake, value); }

    private bool eqLocked;
    public bool EqLocked { get => eqLocked; set => Set(ref eqLocked, value); }

    private bool detailsExpanded = true;
    public bool DetailsExpanded { get => detailsExpanded; set => Set(ref detailsExpanded, value); }

    // Saved custom curves by band layout (SavedEqs.LayoutKey). Assign a new dictionary to save.
    private Dictionary<string, List<SavedEq>> savedEqs = new();
    public Dictionary<string, List<SavedEq>> SavedEqs { get => savedEqs; set => Set(ref savedEqs, value ?? new()); }

    // The remembered speaker. Addresses rotate, so name + model is what identifies it later.
    private string? savedSpeakerName;
    public string? SavedSpeakerName { get => savedSpeakerName; set => Set(ref savedSpeakerName, value); }

    private ushort? savedSpeakerProductId;
    public ushort? SavedSpeakerProductId { get => savedSpeakerProductId; set => Set(ref savedSpeakerProductId, value); }

    private ulong? savedSpeakerAddress;
    public ulong? SavedSpeakerAddress { get => savedSpeakerAddress; set => Set(ref savedSpeakerAddress, value); }

    private DateTimeOffset? lastUpdateCheck;
    public DateTimeOffset? LastUpdateCheck { get => lastUpdateCheck; set => Set(ref lastUpdateCheck, value); }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (SetProperty(ref field, value, name)) Save();
    }

    private static Preferences Load()
    {
        loading = true;
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize<Preferences>(File.ReadAllText(FilePath), Json) ?? new Preferences()
                : new Preferences();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[prefs] couldn't read settings: {ex.Message}");
            return new Preferences();
        }
        finally
        {
            loading = false;
        }
    }

    private void Save()
    {
        if (loading) return;
        try
        {
            Directory.CreateDirectory(Paths.Config);
            // Written to a temporary file first, so a crash mid-write can't leave half a settings file.
            string temp = FilePath + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Json));
            File.Move(temp, FilePath, overwrite: true);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[prefs] couldn't save settings: {ex.Message}");
        }
    }
}

public static class AppInfo
{
    public const string Name = "JBLControl";
    public const string Id = "io.github.ffrafat.JBLControl";
    public const string Tagline = "JBL speaker control, right in your system tray.";
    public const string RepositoryUrl = "https://github.com/ffrafat/JBLControl";
    public const string IssuesUrl = "https://github.com/ffrafat/JBLControl/issues/new?template=device-report.yml";

    /// <summary>From Resources/Info.plist (CFBundleShortVersionString), shared with the Mac app at build time.</summary>
    public static string Version { get; } =
        (Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "dev")
        .Split('+')[0];

    /// <summary>CFBundleVersion from the same Info.plist.</summary>
    public static string Build { get; } =
        Assembly.GetExecutingAssembly().GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "BuildNumber")?.Value ?? "0";

    public static string IconPngPath => Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.png");

    /// <summary>Opens a URL or file with the desktop's default handler.</summary>
    public static void Open(string url) => Run("xdg-open", url);

    /// <summary>Starts a program without waiting for it. Returns false when it couldn't be started.</summary>
    public static bool Run(string program, params string[] args)
    {
        try
        {
            var info = new ProcessStartInfo(program) { UseShellExecute = false };
            foreach (var a in args) info.ArgumentList.Add(a);
            using var process = Process.Start(info);
            return process is not null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[app] couldn't run {program}: {ex.Message}");
            return false;
        }
    }

    /// <summary>Opens the desktop's Bluetooth settings: GNOME, KDE, or the generic Blueman manager.</summary>
    public static void OpenBluetoothSettings()
    {
        if (Run("gnome-control-center", "bluetooth")) return;
        if (Run("systemsettings", "kcm_bluetooth")) return;
        Run("blueman-manager");
    }

    /// <summary>Opens the desktop's sound settings.</summary>
    public static void OpenSoundSettings()
    {
        if (Run("gnome-control-center", "sound")) return;
        if (Run("systemsettings", "kcm_pulseaudio")) return;
        Run("pavucontrol");
    }
}

/// <summary>Unexpected errors, appended to ~/.local/state/JBLControl/errors.log.</summary>
public static class CrashLog
{
    public static void Write(Exception ex)
    {
        Debug.WriteLine($"[error] {ex}");
        try
        {
            Directory.CreateDirectory(Paths.State);
            string file = Path.Combine(Paths.State, "errors.log");
            // Keep it small: start over once it passes 512 KB rather than grow forever.
            if (File.Exists(file) && new FileInfo(file).Length > 512 * 1024) File.Delete(file);
            File.AppendAllText(file, $"{DateTimeOffset.Now:O} {AppInfo.Version}\n{ex}\n\n");
        }
        catch (Exception)
        {
        }
    }
}

/// <summary>
/// Official product photos, bundled in SpeakerPhotos/ next to the app (copied from Resources/SpeakerPhotos).
/// index.json maps product ID and color code to a file; colors without their own photo use code 00.
/// Ported from Sources/JBLControl/PhotoStore.swift.
/// </summary>
public static class PhotoStore
{
    private static readonly string folder = Path.Combine(AppContext.BaseDirectory, "SpeakerPhotos");
    private static readonly Lazy<Dictionary<string, Dictionary<string, string>>> index = new(LoadIndex);
    private static readonly Dictionary<string, byte[]> memory = new();

    private static Dictionary<string, Dictionary<string, string>> LoadIndex()
    {
        try
        {
            var json = File.ReadAllText(Path.Combine(folder, "index.json"));
            return JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(json) ?? new();
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[photo] index unreadable: {ex.Message}");
            return new();
        }
    }

    /// <summary>PNG bytes of the speaker's photo, or null when there's none for its model.</summary>
    public static async Task<byte[]?> PhotoAsync(ushort productId, byte color)
    {
        if (!index.Value.TryGetValue($"{productId:X4}", out var colors)) return null;
        if (!colors.TryGetValue($"{color:X2}", out var name) && !colors.TryGetValue("00", out name)) return null;
        if (memory.TryGetValue(name, out var cached)) return cached;
        try
        {
            var bytes = await File.ReadAllBytesAsync(Path.Combine(folder, name));
            memory[name] = bytes;
            return bytes;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[photo] {name} unreadable: {ex.Message}");
            return null;
        }
    }
}
