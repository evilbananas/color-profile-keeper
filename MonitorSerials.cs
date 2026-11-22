using System.Management;

namespace ColorProfileKeeper;

/// <summary>
/// Full monitor serial numbers from WmiMonitorID (the monitor driver's data). Many monitors leave the
/// serial out of the EDID that Windows caches, so this is the only reliable source.
/// WMI is slow (tens to hundreds of ms, out of process), so results are cached: a query runs only at
/// startup, when a monitor not in the cache appears, or after a plug/unplug clears the cache.
/// </summary>
internal static class MonitorSerials
{
    private static Dictionary<string, string?>? _cache; // key: DISPLAY\AUS27F4\5&...&UID4353

    public static void Invalidate() => _cache = null;

    public static string? For(string devicePath)
    {
        string? key = KeyFromDevicePath(devicePath);
        if (key is null) return null;

        if (_cache is null || !_cache.ContainsKey(key))
        {
            // Merge rather than replace, so a miss remembered for another monitor survives this query.
            _cache ??= new(StringComparer.OrdinalIgnoreCase);
            foreach (var (k, serial) in Query()) _cache[k] = serial;
            _cache.TryAdd(key, null); // remember misses until the next plug/unplug
        }
        return _cache[key];
    }

    // \\?\DISPLAY#AUS27F4#5&2fe2f74e&3&UID4353#{guid}  ->  DISPLAY\AUS27F4\5&2fe2f74e&3&UID4353
    private static string? KeyFromDevicePath(string devicePath)
    {
        var parts = devicePath.TrimStart('\\', '?').Split('#');
        return parts.Length >= 3 ? $@"{parts[0]}\{parts[1]}\{parts[2]}".ToUpperInvariant() : null;
    }

    private static Dictionary<string, string?> Query()
    {
        var result = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\wmi", "SELECT InstanceName, SerialNumberID FROM WmiMonitorID");
            foreach (ManagementObject mo in searcher.Get())
            {
                using (mo)
                {
                    // InstanceName is the device instance id plus "_0".
                    if (mo["InstanceName"] is not string inst) continue;
                    int us = inst.LastIndexOf('_');
                    string key = (us > 0 ? inst[..us] : inst).ToUpperInvariant();
                    result[key] = Clean(Decode(mo["SerialNumberID"]));
                }
            }
            Log.Write($"Read serials for {result.Count} monitor(s) from WMI.");
        }
        catch (Exception ex)
        {
            Log.Write($"WMI serial lookup failed, using EDID only: {ex.Message}");
        }
        return result;
    }

    private static string Decode(object? o) =>
        o is ushort[] a ? new string(a.TakeWhile(c => c != 0).Select(c => (char)c).ToArray()).Trim() : "";

    /// <summary>Drops the placeholders TVs and cheap monitors report instead of a real serial.</summary>
    public static string? Clean(string? s) =>
        string.IsNullOrWhiteSpace(s) || s is "0" or "16843009" or "4294967295" ? null : s.Trim();
}
