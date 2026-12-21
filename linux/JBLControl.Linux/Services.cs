using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using JBLControlKit.Windows;

namespace JBLControl.Linux;

/// <summary>Runs a command-line tool and returns its output, or null when it's missing or fails.</summary>
public static class Shell
{
    public static async Task<string?> RunAsync(string program, params string[] args)
    {
        try
        {
            var info = new ProcessStartInfo(program)
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in args) info.ArgumentList.Add(a);
            // English output, so it reads the same on every system.
            info.Environment["LC_ALL"] = "C";
            using var process = Process.Start(info);
            if (process is null) return null;
            var output = process.StandardOutput.ReadToEndAsync();
            _ = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            await process.WaitForExitAsync(timeout.Token);
            return process.ExitCode == 0 ? await output : null;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[shell] {program}: {ex.Message}");
            return null;
        }
    }
}

/// <summary>An audio output. Id is PipeWire's node id where known (for wpctl), Name the node or sink name.</summary>
public sealed record AudioSink(string Name, string Description, float Level, bool Muted, int? Id = null);

/// <summary>
/// The desktop's audio outputs. Through PipeWire's own tools (pw-dump and wpctl, installed with every PipeWire
/// desktop: Ubuntu, Fedora, and most others today), or through pactl where PulseAudio's tools are installed.
/// Bluetooth speakers show up as outputs named after the speaker.
/// </summary>
public static class Audio
{
    private static bool? pipeWire;

    private static async Task<bool> UsePipeWireAsync()
    {
        pipeWire ??= await Shell.RunAsync("wpctl", "--version") is not null || await Shell.RunAsync("pw-dump", "--version") is not null;
        return pipeWire.Value;
    }

    public static async Task<List<AudioSink>> SinksAsync() =>
        await UsePipeWireAsync() ? await PipeWireSinksAsync() : await PulseSinksAsync();

    public static async Task<string?> DefaultSinkAsync()
    {
        if (!await UsePipeWireAsync()) return (await Shell.RunAsync("pactl", "get-default-sink"))?.Trim();
        // The default output is in the "default" metadata object: default.audio.sink → {"name": "..."}.
        if (await Shell.RunAsync("pw-dump", "-N") is not { } json) return null;
        try
        {
            using var doc = JsonDocument.Parse(json);
            foreach (var o in doc.RootElement.EnumerateArray())
            {
                if (!o.TryGetProperty("metadata", out var metadata) || metadata.ValueKind != JsonValueKind.Array) continue;
                foreach (var entry in metadata.EnumerateArray())
                {
                    if (entry.TryGetProperty("key", out var key) && key.GetString() == "default.audio.sink"
                        && entry.TryGetProperty("value", out var value) && value.ValueKind == JsonValueKind.Object
                        && value.TryGetProperty("name", out var name))
                        return name.GetString();
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[audio] couldn't read the default output: {ex.Message}");
        }
        return null;
    }

    public static Task SetLevelAsync(AudioSink sink, float level) => sink.Id is { } id
        ? Shell.RunAsync("wpctl", "set-volume", id.ToString(CultureInfo.InvariantCulture), level.ToString("0.00", CultureInfo.InvariantCulture))
        : Shell.RunAsync("pactl", "set-sink-volume", sink.Name, $"{Math.Round(level * 100)}%");

    public static Task SetMutedAsync(AudioSink sink, bool muted) => sink.Id is { } id
        ? Shell.RunAsync("wpctl", "set-mute", id.ToString(CultureInfo.InvariantCulture), muted ? "1" : "0")
        : Shell.RunAsync("pactl", "set-sink-mute", sink.Name, muted ? "1" : "0");

    /// <summary>Plays a sound file on one output only.</summary>
    public static async Task PlayAsync(AudioSink sink, string file)
    {
        // pw-play targets a node by name or id; paplay is PulseAudio's.
        if (await UsePipeWireAsync() && await Shell.RunAsync("pw-play", "--target", sink.Name, file) is not null) return;
        await Shell.RunAsync("paplay", $"--device={sink.Name}", file);
    }

    private static async Task<List<AudioSink>> PipeWireSinksAsync()
    {
        var sinks = new List<AudioSink>();
        if (await Shell.RunAsync("pw-dump", "-N") is not { } json) return sinks;
        try
        {
            using var doc = JsonDocument.Parse(json);
            foreach (var o in doc.RootElement.EnumerateArray())
            {
                if (!o.TryGetProperty("info", out var info) || info.ValueKind != JsonValueKind.Object
                    || !info.TryGetProperty("props", out var props) || props.ValueKind != JsonValueKind.Object) continue;
                if (!props.TryGetProperty("media.class", out var mediaClass) || mediaClass.GetString() != "Audio/Sink") continue;
                int id = o.GetProperty("id").GetInt32();
                string name = props.TryGetProperty("node.name", out var n) ? n.GetString() ?? "" : "";
                string description = props.TryGetProperty("node.description", out var d) ? d.GetString() ?? name
                    : props.TryGetProperty("node.nick", out var nick) ? nick.GetString() ?? name : name;
                sinks.Add(new AudioSink(name, description, 0, false, id));
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[audio] couldn't read outputs: {ex.Message}");
        }
        return sinks;
    }

    /// <summary>The output's volume as wpctl shows it ("Volume: 0.45 [MUTED]"), the same scale its set-volume takes.</summary>
    public static async Task<AudioSink> WithVolumeAsync(AudioSink sink)
    {
        if (sink.Id is not { } id || await Shell.RunAsync("wpctl", "get-volume", id.ToString(CultureInfo.InvariantCulture)) is not { } text) return sink;
        var parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        float level = parts.Length > 1 && float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : sink.Level;
        return sink with { Level = level, Muted = text.Contains("[MUTED]", StringComparison.Ordinal) };
    }

    private static async Task<List<AudioSink>> PulseSinksAsync()
    {
        var sinks = new List<AudioSink>();
        if (await Shell.RunAsync("pactl", "-f", "json", "list", "sinks") is not { } json) return sinks;
        try
        {
            using var doc = JsonDocument.Parse(json);
            foreach (var s in doc.RootElement.EnumerateArray())
            {
                string name = s.GetProperty("name").GetString() ?? "";
                string description = s.TryGetProperty("description", out var d) ? d.GetString() ?? name : name;
                bool muted = s.TryGetProperty("mute", out var m) && m.ValueKind == JsonValueKind.True;
                float level = 0;
                if (s.TryGetProperty("volume", out var volume) && volume.ValueKind == JsonValueKind.Object)
                {
                    // One entry per channel ("front-left": {"value_percent": "45%"}): use the loudest.
                    foreach (var channel in volume.EnumerateObject())
                    {
                        if (channel.Value.TryGetProperty("value_percent", out var p)
                            && float.TryParse(p.GetString()?.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var percent))
                            level = Math.Max(level, percent / 100f);
                    }
                }
                sinks.Add(new AudioSink(name, description, level, muted));
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[audio] couldn't read sinks: {ex.Message}");
        }
        return sinks;
    }

    /// <summary>Whether an audio output is the speaker with this Bluetooth name (any JBL when it isn't known).
    /// Bluetooth outputs are described by the speaker's name; their internal names start with bluez_output.</summary>
    public static bool IsSpeaker(AudioSink sink, string? speakerName)
    {
        if (speakerName is { } name && name.Length > 0)
            return sink.Description.Contains(name, StringComparison.OrdinalIgnoreCase) || name.Contains(sink.Description, StringComparison.OrdinalIgnoreCase);
        return sink.Name.StartsWith("bluez_", StringComparison.Ordinal) && sink.Description.Contains("JBL", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>
/// The speaker's volume and mute. JBL's control protocol has no volume command, so this is the speaker's audio
/// output on this computer (what the volume keys change), found by its Bluetooth name. Only available while the
/// speaker is one of the computer's sound outputs. Ported from Sources/JBLControl/SpeakerVolume.swift.
/// </summary>
public sealed class SpeakerVolume
{
    private AudioSink? sink;

    public bool IsAvailable => sink is not null;

    /// <summary>0...1 (the desktop allows more than 100%; this shows and sets up to 100%).</summary>
    public float Level { get; private set; }

    public bool IsMuted { get; private set; }

    /// <summary>Re-reads the outputs and the speaker's volume (they change from the keyboard, sound settings, or a reconnect).</summary>
    public async Task RefreshAsync(string? speakerName)
    {
        var match = (await Audio.SinksAsync()).FirstOrDefault(s => Audio.IsSpeaker(s, speakerName));
        if (match is not null) match = await Audio.WithVolumeAsync(match);
        sink = match;
        if (match is null) return;
        Level = Math.Clamp(match.Level, 0, 1);
        IsMuted = match.Muted;
    }

    public void SetLevel(float level)
    {
        if (sink is null) return;
        Level = Math.Clamp(level, 0, 1);
        _ = Audio.SetLevelAsync(sink, Level);
        if (IsMuted && Level > 0) SetMuted(false);
    }

    public void SetMuted(bool muted)
    {
        if (sink is null) return;
        IsMuted = muted;
        _ = Audio.SetMutedAsync(sink, muted);
    }
}

public enum KeepAwakeState
{
    Off,

    /// <summary>On, but the speaker isn't this computer's sound output, so pings can't reach it.</summary>
    WaitingForOutput,

    Active,
}

/// <summary>
/// Keeps a JBL speaker from auto-powering-off by playing a brief, very quiet low tone every few minutes. Ported
/// from Sources/JBLControl/KeepAwake.swift. It works through sound, not the control protocol, so it only works
/// while this computer is the speaker's audio output. It plays only on the speaker's own output and never changes
/// the default.
/// </summary>
public sealed class KeepAwake : ObservableObject
{
    public static readonly TimeSpan PingInterval = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan CheckInterval = TimeSpan.FromSeconds(30);

    private readonly SpeakerManager speaker;
    private readonly DispatcherTimer timer = new() { Interval = CheckInterval };
    private DateTimeOffset? lastPing;
    private bool playing;

    public KeepAwake(SpeakerManager speaker)
    {
        this.speaker = speaker;
        timer.Tick += async (_, _) =>
        {
            try
            {
                await TickAsync();
            }
            catch (Exception ex)
            {
                CrashLog.Write(ex);
            }
        };
        Restart();
    }

    private KeepAwakeState state = KeepAwakeState.Off;
    public KeepAwakeState State { get => state; private set => SetProperty(ref state, value); }

    public bool IsEnabled
    {
        get => Preferences.Shared.KeepAwake;
        set
        {
            if (Preferences.Shared.KeepAwake == value) return;
            Preferences.Shared.KeepAwake = value;
            OnPropertyChanged();
            Restart();
        }
    }

    private void Restart()
    {
        timer.Stop();
        lastPing = null;
        if (!IsEnabled)
        {
            State = KeepAwakeState.Off;
            return;
        }
        _ = TickAsync();
        timer.Start();
    }

    private async Task TickAsync()
    {
        string? defaultSink = await Audio.DefaultSinkAsync();
        var sinks = await Audio.SinksAsync();
        if (!IsEnabled) return;
        var output = sinks.FirstOrDefault(s => s.Name == defaultSink);
        if (output is null || !Audio.IsSpeaker(output, speaker.Name))
        {
            State = KeepAwakeState.WaitingForOutput;
            return;
        }
        State = KeepAwakeState.Active;
        if (lastPing is { } last && DateTimeOffset.Now - last < PingInterval) return;
        lastPing = DateTimeOffset.Now;
        Debug.WriteLine($"[awake] ping to {output.Description}");
        await PlayAsync(output);
    }

    private async Task PlayAsync(AudioSink sink)
    {
        if (playing) return;
        playing = true;
        try
        {
            string file = Path.Combine(Paths.Cache, "keep-awake.wav");
            if (!File.Exists(file))
            {
                Directory.CreateDirectory(Paths.Cache);
                await File.WriteAllBytesAsync(file, Tone.BuildWav());
            }
            await Audio.PlayAsync(sink, file);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[awake] tone failed: {ex.Message}");
        }
        finally
        {
            playing = false;
        }
    }
}

/// <summary>A 2-second 30 Hz sine at about −40 dBFS with smooth fades: enough signal for the speaker to count as
/// "playing" (pure digital silence is often ignored), too low and quiet to hear.</summary>
public static class Tone
{
    private const int SampleRate = 48000;
    private const double Duration = 2.0, Frequency = 30.0, Amplitude = 0.01, Fade = 0.25;

    public static byte[] BuildWav()
    {
        int frames = (int)(Duration * SampleRate);
        const short channels = 2, bits = 16;
        int dataBytes = frames * channels * bits / 8;
        using var ms = new MemoryStream(44 + dataBytes);
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8);
        w.Write(36 + dataBytes);
        w.Write("WAVEfmt "u8);
        w.Write(16);
        w.Write((short)1); // PCM
        w.Write(channels);
        w.Write(SampleRate);
        w.Write(SampleRate * channels * bits / 8);
        w.Write((short)(channels * bits / 8));
        w.Write(bits);
        w.Write("data"u8);
        w.Write(dataBytes);
        for (int i = 0; i < frames; i++)
        {
            double t = (double)i / SampleRate;
            double envelope = Math.Min(1, Math.Min(t / Fade, Math.Max(0, (Duration - t) / Fade)));
            short sample = (short)Math.Round(short.MaxValue * Amplitude * envelope * Math.Sin(2 * Math.PI * Frequency * t));
            w.Write(sample);
            w.Write(sample);
        }
        w.Flush();
        return ms.ToArray();
    }
}

/// <summary>"Launch at login" through an XDG autostart entry (~/.config/autostart), which GNOME, KDE, Xfce and
/// the other freedesktop desktops all read.</summary>
public static class LoginItem
{
    public const string BackgroundArgument = "--background";
    private static string EntryPath => Path.Combine(Paths.Autostart, $"{AppInfo.Id}.desktop");

    public static bool IsEnabled => File.Exists(EntryPath);

    /// <summary>The command that starts this copy: the AppImage when running from one, else the executable.</summary>
    private static string? Executable =>
        Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } appImage ? appImage : Environment.ProcessPath;

    /// <summary>When it's on but points at another copy (the app was moved or updated elsewhere), point it here.</summary>
    public static void RefreshPath()
    {
        if (IsEnabled) Set(true);
    }

    /// <returns>An error message, or null on success.</returns>
    public static string? Set(bool enabled)
    {
        try
        {
            if (!enabled)
            {
                if (File.Exists(EntryPath)) File.Delete(EntryPath);
                return null;
            }
            if (Executable is not { } exe) return "Couldn't find the app's location.";
            Directory.CreateDirectory(Paths.Autostart);
            File.WriteAllText(EntryPath, string.Join("\n",
                "[Desktop Entry]",
                "Type=Application",
                $"Name={AppInfo.Name}",
                $"Comment={AppInfo.Tagline}",
                $"Exec=\"{exe}\" {BackgroundArgument}",
                $"Icon={AppInfo.IconPngPath}",
                "Terminal=false",
                "X-GNOME-Autostart-enabled=true",
                ""));
            return null;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }
}

public enum UpdateState { Idle, Checking, UpToDate, Available, Failed }

/// <summary>Checks GitHub Releases for a newer version. Ported from Sources/JBLControl/UpdateChecker.swift.</summary>
public sealed class UpdateChecker : ObservableObject
{
    public static UpdateChecker Shared { get; } = new();

    private const string Api = "https://api.github.com/repos/ffrafat/JBLControl/releases/latest";
    private static readonly HttpClient Http = CreateClient();

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"{AppInfo.Name}-Linux/{AppInfo.Version}");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    private UpdateState state;
    public UpdateState State { get => state; private set => SetProperty(ref state, value); }

    public string? AvailableVersion { get; private set; }
    public string? AvailableUrl { get; private set; }

    /// <summary>Once a day at most, when enabled in Settings.</summary>
    public void CheckAutomaticallyIfDue()
    {
        var prefs = Preferences.Shared;
        if (!prefs.AutoCheckUpdates) return;
        if (prefs.LastUpdateCheck is { } last && DateTimeOffset.Now - last < TimeSpan.FromDays(1)) return;
        _ = CheckAsync(userInitiated: false);
    }

    public async Task CheckAsync(bool userInitiated)
    {
        State = UpdateState.Checking;
        Preferences.Shared.LastUpdateCheck = DateTimeOffset.Now;
        try
        {
            using var doc = JsonDocument.Parse(await Http.GetStringAsync(Api));
            string latest = doc.RootElement.GetProperty("tag_name").GetString()!.TrimStart('v', 'V');
            string url = doc.RootElement.GetProperty("html_url").GetString()!;
            if (IsNewer(latest, AppInfo.Version))
            {
                AvailableVersion = latest;
                AvailableUrl = url;
                State = UpdateState.Available;
                if (!userInitiated) Notifier.UpdateAvailable(latest, url);
            }
            else
            {
                State = UpdateState.UpToDate;
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[update] check failed: {ex.Message}");
            State = UpdateState.Failed;
        }
    }

    public static bool IsNewer(string a, string b)
    {
        int[] pa = a.Split('.').Select(p => int.TryParse(p, out var v) ? v : 0).ToArray();
        int[] pb = b.Split('.').Select(p => int.TryParse(p, out var v) ? v : 0).ToArray();
        for (int i = 0; i < Math.Max(pa.Length, pb.Length); i++)
        {
            int x = i < pa.Length ? pa[i] : 0, y = i < pb.Length ? pb[i] : 0;
            if (x != y) return x > y;
        }
        return false;
    }
}

/// <summary>Builds a Markdown report that's safe to paste into a public GitHub issue. Ported from
/// Sources/JBLControl/Diagnostics.swift, with the same structure and redaction.</summary>
public static class Diagnostics
{
    public static async Task CopyReportAsync(SpeakerManager speaker)
    {
        await speaker.RunDiagnosticProbeAsync();
        if (App.Clipboard is { } clipboard) await clipboard.SetTextAsync(Build(speaker));
    }

    public static string Build(SpeakerManager speaker)
    {
        var inv = CultureInfo.InvariantCulture;
        var lines = new List<string> { "## JBLControl diagnostics", "", $"- App: {AppInfo.Version} (Linux)", $"- Linux: {Distribution()}" };
        lines.Add($"- Desktop: {Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "unknown"} ({Environment.GetEnvironmentVariable("XDG_SESSION_TYPE") ?? "?"})");

        if (speaker.Model is { } model)
        {
            lines.Add($"- Model: {model.Name} (PID `{model.ProductId:X4}`), family `{Camel(model.Family.ToString())}`, support `{model.Support.Label()}`");
        }
        else if (speaker.ProductId is { } pid)
        {
            lines.Add($"- Model: unknown PID `{pid:X4}`");
        }
        lines.Add($"- Status: {Camel(speaker.Status.ToString())}");
        if (speaker.UnavailableReason is { } reason) lines.Add($"- Bluetooth: {reason}");
        if (speaker.Firmware is { } firmware) lines.Add($"- Firmware: {firmware}");
        if (speaker.Battery is { } battery) lines.Add($"- Battery: {battery}%{(speaker.Charging ? " (charging)" : "")}");
        if (speaker.Eq is { } eq)
            lines.Add($"- EQ: active `{eq.ActiveCategory:X2}`, custom [{string.Join(", ", speaker.CustomGains.Select(g => g.ToString("0.0###", inv)))}]");

        lines.AddRange(new[] { "", "### Nearby JBL advertisements", "```" });
        foreach (var s in speaker.Discovered)
        {
            lines.Add($"{s.Model?.Name ?? "unknown"} pid={(s.ProductId is { } p ? p.ToString("X4") : "?")} "
                + string.Join(" ", s.Advertisement.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}")));
        }
        lines.AddRange(new[] { "```", "", "### Connection log", "```" });
        var logStart = speaker.ConnectionLog.Count > 0 ? speaker.ConnectionLog[0].Date : DateTimeOffset.Now;
        foreach (var (date, text) in speaker.ConnectionLog)
        {
            lines.Add($"{(date - logStart).TotalSeconds.ToString("0.00", inv).PadLeft(7)} {text}");
        }
        lines.AddRange(new[] { "```", "", "### GATT", "```" });
        lines.AddRange(speaker.GattSummary);
        lines.AddRange(new[] { "```", "", "### Traffic (most recent last)", "```" });

        var start = speaker.Traffic.Count > 0 ? speaker.Traffic[0].Date : DateTimeOffset.Now;
        foreach (var entry in speaker.Traffic.TakeLast(80))
        {
            string t = (entry.Date - start).TotalSeconds.ToString("0.00", inv).PadLeft(7);
            string arrow = entry.Direction == SpeakerManager.Direction.Sent ? "→" : "←";
            lines.Add($"{t} {arrow} {SpeakerManager.Hex(Redacted(entry.Data))}");
        }
        lines.Add("```");
        return string.Join("\n", lines);
    }

    /// <summary>The distribution's name from /etc/os-release ("Ubuntu 24.04.1 LTS"), else the kernel.</summary>
    private static string Distribution()
    {
        try
        {
            foreach (var line in File.ReadLines("/etc/os-release"))
            {
                if (line.StartsWith("PRETTY_NAME=", StringComparison.Ordinal)) return line[12..].Trim('"');
            }
        }
        catch (Exception)
        {
        }
        return RuntimeInformation.OSDescription;
    }

    /// <summary>Masks the MAC address (info token 0x48) and serial number (0xC2).</summary>
    public static byte[] Redacted(byte[] data)
    {
        if (data.Length <= 5 || data[0] != 0xAA || data[1] != 0x12) return data;
        var b = data.ToArray();
        if (b[4] == 0x48 || b[4] == 0xC2)
        {
            for (int i = 5; i < b.Length; i++) b[i] = 0x00;
        }
        return b;
    }

    /// <summary>Swift prints enum cases in lowerCamel (e.g. `legacyParametric`); match it.</summary>
    private static string Camel(string s) => s.Length == 0 ? s : char.ToLowerInvariant(s[0]) + s[1..];
}
