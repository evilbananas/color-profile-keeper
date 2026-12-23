using System.Text.Json;
using System.Text.Json.Serialization;

namespace ColorProfileKeeper;

internal sealed class MonitorConfig
{
    public string FriendlyName { get; set; } = "";
    public string Identity { get; set; } = "";       // human-readable EDID info, for the settings window
    public string? Model { get; set; }               // EDID manufacturer-product, e.g. "AUS-27F4"
    public string? LastDevicePath { get; set; }      // fallback match only, together with Model
    public string? SdrProfile { get; set; }
    public string? HdrProfile { get; set; }

    /// <summary>False: the app leaves this monitor alone, but keeps its profiles saved.</summary>
    public bool Enabled { get; set; } = true;
}

internal sealed class AppSettings
{
    /// <summary>Keyed by MonitorInfo.Id: the monitor's EDID manufacturer/product/serial, not its display number or port.</summary>
    public Dictionary<string, MonitorConfig> Monitors { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>False: nothing is applied except by Apply now, and changes in the settings window are only saved.</summary>
    public bool ApplyProfiles { get; set; } = true;

    /// <summary>Show a Windows notification when an automatic check puts a monitor's profiles back, or ACM pauses them.</summary>
    public bool NotifyOnRestore { get; set; }

    /// <summary>Which saved config belongs to each connected monitor. See <see cref="MonitorMatcher"/>.</summary>
    public Dictionary<MonitorInfo, (string Id, MonitorConfig Config)> Match(IReadOnlyList<MonitorInfo> live) =>
        MonitorMatcher.Assign(Monitors.ToList(), live, e => e.Key, e => e.Value.Model, e => e.Value.LastDevicePath)
            .ToDictionary<KeyValuePair<KeyValuePair<string, MonitorConfig>, MonitorInfo>, MonitorInfo, (string, MonitorConfig)>(
                kv => kv.Value, kv => (kv.Key.Key, kv.Key.Value), ReferenceEqualityComparer.Instance);

    public static string Folder { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ColorProfileKeeper");

    private static string FilePath => Path.Combine(Folder, "settings.json");

    /// <summary>Set when settings.json existed but could not be read or backed up; Save then refuses to overwrite it.</summary>
    [JsonIgnore] public bool ProtectExistingFile { get; private set; }

    /// <summary>No settings.json yet: the app's first run.</summary>
    [JsonIgnore] public bool IsNew { get; private set; }

    public static AppSettings Load()
    {
        if (!File.Exists(FilePath)) return new AppSettings { IsNew = true };

        // Antivirus or sync software can hold the file for a moment at logon; wait that out.
        string? text = null;
        for (int attempt = 0; text is null; attempt++)
        {
            try { text = File.ReadAllText(FilePath); }
            catch (IOException) when (attempt < 10) { Thread.Sleep(300); }
            // Still gone after the retries (it existed a moment ago): nothing to protect, so it's a first run.
            catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                Log.Write("settings.json disappeared while loading; starting with new settings.");
                return new AppSettings { IsNew = true };
            }
            catch (Exception ex)
            {
                Log.Write($"Could not read settings: {ex.Message}. Not overwriting the file until the app restarts.");
                return new AppSettings { ProtectExistingFile = true };
            }
        }

        try
        {
            var s = JsonSerializer.Deserialize(text, SettingsJson.Default.AppSettings)
                ?? throw new JsonException("The file contains null.");
            s.Monitors = new(s.Monitors ?? [], StringComparer.OrdinalIgnoreCase);
            return s;
        }
        catch (Exception ex)
        {
            // Keep the damaged file, so starting fresh never destroys the only copy of the user's settings.
            string backup = $"{FilePath}.unreadable-{DateTime.Now:yyyyMMdd-HHmmss}";
            try
            {
                File.Copy(FilePath, backup);
                Log.Write($"Settings file is damaged ({ex.Message}); saved a copy as {Path.GetFileName(backup)} and starting fresh.");
                return new AppSettings();
            }
            catch (Exception copyEx)
            {
                Log.Write($"Settings file is damaged ({ex.Message}) and could not be backed up ({copyEx.Message}). Not overwriting it.");
                return new AppSettings { ProtectExistingFile = true };
            }
        }
    }

    public void Save()
    {
        if (ProtectExistingFile)
            throw new InvalidOperationException(
                "settings.json could not be read when the app started, so it won't be overwritten. Restart the app and try again.");
        Directory.CreateDirectory(Folder);
        string tmp = FilePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, SettingsJson.Default.AppSettings));
        File.Move(tmp, FilePath, overwrite: true);
    }
}

/// <summary>
/// Pairs saved monitors (settings entries or settings-window rows) with connected monitors, one to one:
///  1. Exact identity first, so a monitor that is configured itself is never claimed by another entry.
///  2. Then same make and model on the same device path, but only for a monitor whose serial did not come
///     from the monitor driver. That covers a one-off driver lookup failure, where the identity changes,
///     without letting a second unit of the same model inherit another unit's calibration.
///  3. Then model alone, for a monitor without a serial that moved to another port or graphics card. Only when it is
///     the one saved and the one connected monitor of that model. A replacement of the same model looks identical,
///     so it gets the old one's profiles.
/// </summary>
internal static class MonitorMatcher
{
    public static Dictionary<T, MonitorInfo> Assign<T>(IReadOnlyList<T> entries, IReadOnlyList<MonitorInfo> live,
        Func<T, string> id, Func<T, string?> model, Func<T, string?> lastDevicePath) where T : notnull
    {
        var result = new Dictionary<T, MonitorInfo>();
        var taken = new HashSet<MonitorInfo>(ReferenceEqualityComparer.Instance);

        foreach (var e in entries)
        {
            var m = live.FirstOrDefault(x => !taken.Contains(x) && Same(x.Id, id(e)));
            if (m is not null) { result[e] = m; taken.Add(m); }
        }

        foreach (var e in entries)
        {
            if (result.ContainsKey(e) || model(e) is not { } mdl) continue;
            var m = live.FirstOrDefault(x => !taken.Contains(x) && !x.SerialFromDriver
                && Same(x.Model, mdl) && Same(x.DevicePath, lastDevicePath(e)));
            if (m is not null) { result[e] = m; taken.Add(m); }
        }

        foreach (var e in entries)
        {
            // An id without a serial is the model, then "@" and the port; see Displays.AssignIds.
            if (result.ContainsKey(e) || model(e) is not { } mdl
                || !id(e).StartsWith(mdl + "@", StringComparison.OrdinalIgnoreCase)
                || entries.Count(x => Same(model(x), mdl)) != 1) continue;
            var sameModel = live.Where(x => Same(x.Model, mdl)).ToList();
            if (sameModel is [{ Edid.HasSerial: false } m] && !taken.Contains(m)) { result[e] = m; taken.Add(m); }
        }
        return result;
    }

    private static bool Same(string? a, string? b) => a is not null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase);
}

[JsonSourceGenerationOptions(WriteIndented = true, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(AppSettings))]
internal partial class SettingsJson : JsonSerializerContext;
