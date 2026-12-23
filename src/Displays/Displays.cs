using System.Runtime.InteropServices;
using static ColorProfileKeeper.Native;

namespace ColorProfileKeeper;

/// <summary>One physical monitor as seen by the DisplayConfig API.</summary>
internal sealed record MonitorInfo(
    string Id,             // what settings are keyed by; see Displays.AssignIds
    EdidIdentity? Edid,    // manufacturer / product / serial reported by the monitor
    string DevicePath,     // \\?\DISPLAY#<hw id>#<instance>#{guid}; the instance part depends on the port
    string FriendlyName,   // from EDID, e.g. "XG27ACDNG"
    bool Active,           // part of the desktop right now
    LUID AdapterId,
    uint SourceId,         // only meaningful when Active
    string GdiName,        // \\.\DISPLAYn, empty when inactive
    bool HdrSupported,
    bool HdrOn,
    bool AcmSupported,     // Auto Color Management (wide color gamut mode); Windows 11 24H2+ reports it
    bool AcmOn,            // ACM is what's active right now (HDR off, ACM on)
    bool SerialFromDriver, // the serial came from the monitor driver (WMI), not just the EDID
    int DisplayNumber = 0) // the number Windows Settings shows ("Display 1"); 0 when inactive
{
    /// <summary>"Display 1" as in Windows Settings, or empty when the monitor isn't part of the desktop.</summary>
    public string DisplayName => DisplayNumber > 0 ? $"Display {DisplayNumber}" : "";

    /// <summary>
    /// The current color mode: "HDR", "ACM" or "SDR". On a monitor the app manages, the settings window shows
    /// ACM as "Paused while ACM is on" instead.
    /// </summary>
    public string ColorModeText => HdrOn ? "HDR" : AcmOn ? "ACM" : "SDR";

    public string Label => string.IsNullOrEmpty(FriendlyName) ? (Edid?.Name ?? DevicePath) : FriendlyName;

    /// <summary>EDID manufacturer-product, e.g. "AUS-27F4"; the fallback match key together with DevicePath.</summary>
    public string? Model => Edid is { } e ? $"{e.Manufacturer}-{e.ProductCode:X4}" : null;

    public string IdentityText => Edid is null ? "no EDID"
        : Edid.Serial is null ? $"{Edid.Manufacturer} {Edid.ProductCode:X4}" : $"{Edid.Manufacturer} {Edid.ProductCode:X4}, {Edid.Serial}";
}

internal enum ProfileKind { Sdr, Hdr }

internal static class Displays
{
    /// <summary>Every connected monitor, active ones first. Inactive-but-connected ones are included (Active = false).</summary>
    public static List<MonitorInfo> Enumerate()
    {
        var paths = Query(QDC_ALL_PATHS);
        var byTarget = new Dictionary<(LUID, uint), PATH_INFO>();

        foreach (var p in paths)
        {
            if (p.targetInfo.targetAvailable == 0) continue;
            var key = (p.targetInfo.adapterId, p.targetInfo.id);
            bool active = (p.flags & DISPLAYCONFIG_PATH_ACTIVE) != 0;
            if (!byTarget.TryGetValue(key, out var existing) || (active && (existing.flags & DISPLAYCONFIG_PATH_ACTIVE) == 0))
                byTarget[key] = p;
        }

        var result = new List<MonitorInfo>();
        var seenPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in byTarget.Values)
        {
            var info = Describe(p);
            if (info is not null && seenPaths.Add(info.DevicePath)) result.Add(info);
        }

        return NumberDisplays(AssignIds(result).ToList())
            .OrderByDescending(m => m.Active).ThenBy(m => m.DisplayNumber).ThenBy(m => m.Label).ToList();
    }

    /// <summary>
    /// The numbers Windows Settings shows. The \\.\DISPLAYn names don't match them: n goes up each time the driver
    /// recreates a display (driver updates, some sleeps and replugs), so it drifts to 6, 7 and beyond. Each graphics
    /// card numbers its video sources from 0, and with one card Settings shows that number plus one. With several
    /// cards, number the sources in order across them.
    /// </summary>
    private static IEnumerable<MonitorInfo> NumberDisplays(List<MonitorInfo> monitors)
    {
        var active = monitors.Where(m => m.Active).ToList();
        bool oneCard = active.Select(m => m.AdapterId).Distinct().Count() <= 1;
        var order = active.OrderBy(m => m.AdapterId.HighPart).ThenBy(m => m.AdapterId.LowPart).ThenBy(m => m.SourceId).ToList();
        foreach (var m in monitors)
        {
            if (!m.Active) yield return m;
            else yield return m with { DisplayNumber = oneCard ? (int)m.SourceId + 1 : order.IndexOf(m) + 1 };
        }
    }

    /// <summary>
    /// Settings key per monitor, so profiles follow the monitor rather than a display number or port:
    ///  1. EDID manufacturer + product + serial, when the monitor reports a serial and no other connected monitor shares it.
    ///  2. Otherwise that EDID key plus the device instance (port-specific), so identical serial-less monitors stay apart.
    ///     MonitorMatcher still finds one that moved to another port if it's the only one of its model.
    ///  3. With no readable EDID at all, the device path.
    /// </summary>
    private static IEnumerable<MonitorInfo> AssignIds(List<MonitorInfo> monitors)
    {
        var counts = monitors.Where(m => m.Edid is not null)
            .GroupBy(m => m.Edid!.Key, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        foreach (var m in monitors)
        {
            string id = m.Edid switch
            {
                null => m.DevicePath,
                { HasSerial: true } e when counts[e.Key] == 1 => e.Key,
                var e => $"{e.Key}@{InstancePart(m.DevicePath)}",
            };
            yield return m with { Id = id };
        }
    }

    private static string InstancePart(string devicePath)
    {
        var parts = devicePath.Split('#');
        return parts.Length >= 3 ? parts[2] : devicePath;
    }

    private static PATH_INFO[] Query(uint flags)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            if (GetDisplayConfigBufferSizes(flags, out uint np, out uint nm) != 0) return [];
            var paths = new PATH_INFO[np];
            IntPtr modes = Marshal.AllocHGlobal((int)Math.Max(1, nm) * MODE_INFO_SIZE);
            try
            {
                int rc = QueryDisplayConfig(flags, ref np, paths, ref nm, modes, IntPtr.Zero);
                if (rc == 0) return paths.AsSpan(0, (int)np).ToArray();
                if (rc != ERROR_INSUFFICIENT_BUFFER) return []; // anything else: give up quietly
                // Topology changed between the two calls; retry.
            }
            finally { Marshal.FreeHGlobal(modes); }
        }
        return [];
    }

    private static MonitorInfo? Describe(PATH_INFO p)
    {
        var tn = new TARGET_DEVICE_NAME
        {
            header = Header<TARGET_DEVICE_NAME>(DEVICE_INFO_GET_TARGET_NAME, p.targetInfo.adapterId, p.targetInfo.id)
        };
        if (DisplayConfigGetDeviceInfo(ref tn) != 0 || string.IsNullOrEmpty(tn.monitorDevicePath)) return null;

        bool active = (p.flags & DISPLAYCONFIG_PATH_ACTIVE) != 0;
        string gdi = "";
        if (active)
        {
            var sn = new SOURCE_DEVICE_NAME
            {
                header = Header<SOURCE_DEVICE_NAME>(DEVICE_INFO_GET_SOURCE_NAME, p.sourceInfo.adapterId, p.sourceInfo.id)
            };
            if (DisplayConfigGetDeviceInfo(ref sn) == 0) gdi = sn.viewGdiDeviceName;
        }

        var (hdrSupported, hdrOn, acmSupported, acmOn) = GetColorState(p.targetInfo.adapterId, p.targetInfo.id);

        // Manufacturer/product from the cached EDID; serial from the monitor driver (WMI, cached) when it has one,
        // because many monitors leave the serial out of the EDID or only put a short number there.
        var edid = Edid.ForDevicePath(tn.monitorDevicePath);
        bool fromDriver = false;
        if (edid is not null && MonitorSerials.For(tn.monitorDevicePath) is { } fullSerial)
        {
            edid = edid with { Serial = fullSerial };
            fromDriver = true;
        }

        return new MonitorInfo("", edid, tn.monitorDevicePath, tn.monitorFriendlyDeviceName, active,
            p.sourceInfo.adapterId, p.sourceInfo.id, gdi, hdrSupported, hdrOn, acmSupported, acmOn, fromDriver);
    }

    /// <summary>
    /// HDR and ACM state. Windows 11 24H2+ reports the active mode (SDR, WCG = ACM, HDR) separately.
    /// The older call only says "advanced color on", which is also true with ACM on, so tools that use it
    /// report HDR whenever ACM is on. It is only used where the new call isn't available, and reports no ACM.
    /// </summary>
    private static (bool hdrSupported, bool hdrOn, bool acmSupported, bool acmOn) GetColorState(LUID adapter, uint targetId)
    {
        var v2 = new ADVANCED_COLOR_INFO_2 { header = Header<ADVANCED_COLOR_INFO_2>(DEVICE_INFO_GET_ADVANCED_COLOR_INFO_2, adapter, targetId) };
        if (DisplayConfigGetDeviceInfo(ref v2) == 0)
            return ((v2.value & 0x10) != 0, v2.activeColorMode == 2, (v2.value & 0x40) != 0, v2.activeColorMode == 1);

        var v1 = new ADVANCED_COLOR_INFO { header = Header<ADVANCED_COLOR_INFO>(DEVICE_INFO_GET_ADVANCED_COLOR_INFO, adapter, targetId) };
        if (DisplayConfigGetDeviceInfo(ref v1) == 0)
            return ((v1.value & 0x1) != 0, (v1.value & 0x2) != 0, false, false);

        return (false, false, false, false);
    }

    private static DEVICE_INFO_HEADER Header<T>(int type, LUID adapter, uint id) =>
        new() { type = type, size = Marshal.SizeOf<T>(), adapterId = adapter, id = id };

    // ---------- Color profiles ----------

    private static int SubType(ProfileKind k) =>
        k == ProfileKind.Hdr ? CPST_EXTENDED_DISPLAY_COLOR_MODE : CPST_STANDARD_DISPLAY_COLOR_MODE;

    /// <summary>True if the monitor uses per-user profiles ("Use my settings for this device").</summary>
    public static bool UsesUserScope(MonitorInfo m) =>
        ColorProfileGetDisplayUserScope(m.AdapterId, m.SourceId, out int scope) == 0 && scope == SCOPE_CURRENT_USER;

    /// <summary>The default profile Windows currently uses for this monitor, in its active scope.</summary>
    public static string? GetDefaultProfile(MonitorInfo m, ProfileKind kind)
    {
        if (!m.Active) return null;
        int scope = UsesUserScope(m) ? SCOPE_CURRENT_USER : SCOPE_SYSTEM_WIDE;
        int hr = ColorProfileGetDisplayDefault(scope, m.AdapterId, m.SourceId, CPT_ICC, SubType(kind), out IntPtr p);
        if (hr != 0 || p == IntPtr.Zero) return null; // on failure p may be stale: never read it
        try { return Marshal.PtrToStringUni(p); }
        finally { LocalFree(p); }
    }

    /// <summary>Makes <paramref name="profile"/> the per-user default for this monitor, attaching it first if needed.</summary>
    /// <returns>Null on success, otherwise both failing HRESULTs for the log.</returns>
    public static string? SetDefaultProfile(MonitorInfo m, ProfileKind kind, string profile)
    {
        int set = ColorProfileSetDisplayDefaultAssociation(SCOPE_CURRENT_USER, profile, CPT_ICC, SubType(kind), m.AdapterId, m.SourceId);
        if (set == 0) return null;

        // Probably not attached to this monitor yet: attach it and make it the default in one call. Windows
        // doesn't document which error means "not attached", so try this on any failure, and report both codes
        // so the first one isn't hidden when the cause was something else.
        int add = ColorProfileAddDisplayAssociation(SCOPE_CURRENT_USER, profile, m.AdapterId, m.SourceId,
            setAsDefault: true, associateAsAdvancedColor: kind == ProfileKind.Hdr);
        return add == 0 ? null : $"set HRESULT 0x{set:X8}, attach HRESULT 0x{add:X8}";
    }

    /// <summary>
    /// Leaves the monitor with no default profile of this kind in the per-user scope, by detaching
    /// whatever Windows reports as the default until it reports none. Windows then loads a linear calibration.
    /// </summary>
    /// <returns>0 on success, otherwise the failing HRESULT (or -1 if a default keeps coming back).</returns>
    public static int ClearDefaultProfile(MonitorInfo m, ProfileKind kind)
    {
        // Each removal can promote another attached profile to default, so repeat; cap it in case one won't go.
        for (int i = 0; i < 16; i++)
        {
            string? current = GetDefaultProfile(m, kind);
            if (current is null) return 0;
            int hr = ColorProfileRemoveDisplayAssociation(SCOPE_CURRENT_USER, current, m.AdapterId, m.SourceId,
                dissociateAdvancedColor: kind == ProfileKind.Hdr);
            if (hr != 0) return hr;
        }
        return GetDefaultProfile(m, kind) is null ? 0 : -1;
    }

    /// <summary>
    /// Loads straight-line calibration curves into the video card for this monitor. Windows loads a profile's
    /// curves when the profile becomes the default, but removing the profile leaves the old curves in place.
    /// </summary>
    public static bool ResetCalibration(MonitorInfo m)
    {
        if (!m.Active || string.IsNullOrEmpty(m.GdiName)) return false;
        var ramp = new ushort[3 * 256];
        for (int i = 0; i < 256; i++) ramp[i] = ramp[256 + i] = ramp[512 + i] = (ushort)(i * 257);
        IntPtr dc = CreateDC(null, m.GdiName, null, IntPtr.Zero);
        if (dc == IntPtr.Zero) return false;
        try { return SetDeviceGammaRamp(dc, ramp); }
        finally { DeleteDC(dc); }
    }

    public static string ColorDirectory => Path.Combine(Environment.SystemDirectory, "spool", "drivers", "color");

    /// <summary>File names of every installed ICC profile.</summary>
    public static List<string> InstalledProfiles()
    {
        try
        {
            return Directory.EnumerateFiles(ColorDirectory)
                .Where(f => f.EndsWith(".icm", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".icc", StringComparison.OrdinalIgnoreCase))
                .Select(Path.GetFileName)
                .OfType<string>()
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }
}
