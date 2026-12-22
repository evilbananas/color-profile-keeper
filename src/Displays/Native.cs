using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ColorProfileKeeper;

internal static class Native
{
    // ---------- DisplayConfig (user32) ----------

    public const uint QDC_ALL_PATHS = 0x1;
    public const uint QDC_ONLY_ACTIVE_PATHS = 0x2;
    public const uint DISPLAYCONFIG_PATH_ACTIVE = 0x1;
    public const int ERROR_INSUFFICIENT_BUFFER = 122;

    public const int DEVICE_INFO_GET_SOURCE_NAME = 1;
    public const int DEVICE_INFO_GET_TARGET_NAME = 2;
    public const int DEVICE_INFO_GET_ADVANCED_COLOR_INFO = 9;
    public const int DEVICE_INFO_GET_ADVANCED_COLOR_INFO_2 = 15;

    [StructLayout(LayoutKind.Sequential)]
    public struct LUID : IEquatable<LUID>
    {
        public uint LowPart;
        public int HighPart;
        public bool Equals(LUID o) => LowPart == o.LowPart && HighPart == o.HighPart;
        public override bool Equals(object? obj) => obj is LUID l && Equals(l);
        public override int GetHashCode() => HashCode.Combine(LowPart, HighPart);
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PATH_SOURCE_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PATH_TARGET_INFO
    {
        public LUID adapterId;
        public uint id;
        public uint modeInfoIdx;
        public uint outputTechnology;
        public uint rotation;
        public uint scaling;
        public uint refreshNumerator;
        public uint refreshDenominator;
        public uint scanLineOrdering;
        public int targetAvailable;
        public uint statusFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct PATH_INFO
    {
        public PATH_SOURCE_INFO sourceInfo;
        public PATH_TARGET_INFO targetInfo;
        public uint flags;
    }

    // DISPLAYCONFIG_MODE_INFO is 64 bytes; we never read it, so it is kept as an opaque blob.
    public const int MODE_INFO_SIZE = 64;

    [StructLayout(LayoutKind.Sequential)]
    public struct DEVICE_INFO_HEADER
    {
        public int type;
        public int size;
        public LUID adapterId;
        public uint id;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct TARGET_DEVICE_NAME
    {
        public DEVICE_INFO_HEADER header;
        public uint flags;
        public uint outputTechnology;
        public ushort edidManufactureId;
        public ushort edidProductCodeId;
        public uint connectorInstance;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string monitorFriendlyDeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string monitorDevicePath;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct SOURCE_DEVICE_NAME
    {
        public DEVICE_INFO_HEADER header;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string viewGdiDeviceName;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ADVANCED_COLOR_INFO
    {
        public DEVICE_INFO_HEADER header;
        public uint value; // bit0 supported, bit1 enabled
        public uint colorEncoding;
        public uint bitsPerColorChannel;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ADVANCED_COLOR_INFO_2
    {
        public DEVICE_INFO_HEADER header;
        public uint value; // bit4 HDR supported, bit5 HDR user-enabled, bit6 WCG (ACM) supported, bit7 WCG user-enabled
        public uint colorEncoding;
        public uint bitsPerColorChannel;
        public uint activeColorMode; // 0 SDR, 1 WCG, 2 HDR
    }

    [DllImport("user32.dll")]
    public static extern int GetDisplayConfigBufferSizes(uint flags, out uint numPathArrayElements, out uint numModeInfoArrayElements);

    [DllImport("user32.dll")]
    public static extern int QueryDisplayConfig(uint flags, ref uint numPathArrayElements, [Out] PATH_INFO[] pathArray,
        ref uint numModeInfoArrayElements, IntPtr modeInfoArray, IntPtr currentTopologyId);

    [DllImport("user32.dll")] public static extern int DisplayConfigGetDeviceInfo(ref TARGET_DEVICE_NAME info);
    [DllImport("user32.dll")] public static extern int DisplayConfigGetDeviceInfo(ref SOURCE_DEVICE_NAME info);
    [DllImport("user32.dll")] public static extern int DisplayConfigGetDeviceInfo(ref ADVANCED_COLOR_INFO info);
    [DllImport("user32.dll")] public static extern int DisplayConfigGetDeviceInfo(ref ADVANCED_COLOR_INFO_2 info);

    // ---------- Color profiles (mscms) ----------
    // All of these return an HRESULT (0 = S_OK), not a BOOL.

    public const int SCOPE_SYSTEM_WIDE = 0;
    public const int SCOPE_CURRENT_USER = 1;
    public const int CPT_ICC = 0;
    public const int CPST_STANDARD_DISPLAY_COLOR_MODE = 7; // SDR
    public const int CPST_EXTENDED_DISPLAY_COLOR_MODE = 8; // HDR / advanced color

    [DllImport("mscms.dll")]
    public static extern int ColorProfileGetDisplayDefault(int scope, LUID targetAdapterId, uint sourceId,
        int profileType, int profileSubType, out IntPtr profileName);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode)]
    public static extern int ColorProfileSetDisplayDefaultAssociation(int scope, string profileName,
        int profileType, int profileSubType, LUID targetAdapterId, uint sourceId);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode)]
    public static extern int ColorProfileAddDisplayAssociation(int scope, string profileName,
        LUID targetAdapterId, uint sourceId, bool setAsDefault, bool associateAsAdvancedColor);

    [DllImport("mscms.dll", CharSet = CharSet.Unicode)]
    public static extern int ColorProfileRemoveDisplayAssociation(int scope, string profileName,
        LUID targetAdapterId, uint sourceId, bool dissociateAdvancedColor);

    [DllImport("mscms.dll")]
    public static extern int ColorProfileGetDisplayUserScope(LUID targetAdapterId, uint sourceId, out int scope);

    /// <summary>Copies a profile into the system color folder and registers it. Needs admin. Returns a BOOL.</summary>
    [DllImport("mscms.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "InstallColorProfileW")]
    public static extern bool InstallColorProfile(string? machineName, string profileName);

    [DllImport("kernel32.dll")]
    public static extern IntPtr LocalFree(IntPtr mem);

    // ---------- Video card calibration curves (gdi32) ----------

    [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr CreateDC(string? driver, string device, string? output, IntPtr initData);

    [DllImport("gdi32.dll")]
    public static extern bool DeleteDC(IntPtr hdc);

    /// <param name="ramp">256 red, then 256 green, then 256 blue values.</param>
    [DllImport("gdi32.dll")]
    public static extern bool SetDeviceGammaRamp(IntPtr hdc, ushort[] ramp);

    // ---------- Window messages / device notifications ----------

    public const int WM_DISPLAYCHANGE = 0x007E;
    public const int WM_DEVICECHANGE = 0x0219;
    public const int WM_POWERBROADCAST = 0x0218;
    public const int DBT_DEVICEARRIVAL = 0x8000;
    public const int DBT_DEVICEREMOVECOMPLETE = 0x8004;
    public const int PBT_APMRESUMEAUTOMATIC = 0x0012;
    public const int DBT_DEVTYP_DEVICEINTERFACE = 5;
    public const int DEVICE_NOTIFY_WINDOW_HANDLE = 0;

    public static readonly Guid GUID_DEVINTERFACE_MONITOR = new("E6F07B5F-EE97-4A90-B076-33F57BF4EAA7");

    [StructLayout(LayoutKind.Sequential)]
    public struct DEV_BROADCAST_DEVICEINTERFACE
    {
        public int dbcc_size;
        public int dbcc_devicetype;
        public int dbcc_reserved;
        public Guid dbcc_classguid;
        public short dbcc_name;
    }

    [DllImport("user32.dll", SetLastError = true)]
    public static extern IntPtr RegisterDeviceNotification(IntPtr recipient, ref DEV_BROADCAST_DEVICEINTERFACE filter, int flags);

    [DllImport("user32.dll")]
    public static extern bool UnregisterDeviceNotification(IntPtr handle);

    // ---------- Window placement (settings window, Identify overlay) ----------

    public const uint SWP_NOSIZE = 0x0001, SWP_NOZORDER = 0x0004, SWP_NOACTIVATE = 0x0010;
    public const int DWMWA_EXTENDED_FRAME_BOUNDS = 9;

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [DllImport("user32.dll")]
    public static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    public static extern bool GetWindowRect(IntPtr hWnd, out RECT rect);

    /// <summary>With DWMWA_EXTENDED_FRAME_BOUNDS: the visible frame, without the invisible resize borders GetWindowRect includes.</summary>
    [DllImport("dwmapi.dll")]
    public static extern int DwmGetWindowAttribute(IntPtr hWnd, int attribute, out RECT value, int size);

    // ---------- Registry change notification ----------

    public const int REG_NOTIFY_CHANGE_NAME = 0x1;
    public const int REG_NOTIFY_CHANGE_LAST_SET = 0x4;
    public const int REG_NOTIFY_THREAD_AGNOSTIC = 0x10000000;

    [DllImport("advapi32.dll")]
    public static extern int RegNotifyChangeKeyValue(SafeRegistryHandle key, bool watchSubtree, int notifyFilter,
        SafeWaitHandle eventHandle, bool asynchronous);

    // ---------- Date and time formats (kernel32) ----------

    public const uint LOCALE_SSHORTTIME = 0x79;
    public const uint DATE_SHORTDATE = 0x1;

    // A null locale is the user's own, with the formats they set in Windows.
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetLocaleInfoEx(string? locale, uint type, [Out] char[] data, int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetTimeFormatEx(string? locale, uint flags, ref SYSTEMTIME time, string format, [Out] char[] text, int size);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    public static extern int GetDateFormatEx(string? locale, uint flags, ref SYSTEMTIME date, string? format, [Out] char[] text, int size, string? calendar);

    [StructLayout(LayoutKind.Sequential)]
    public struct SYSTEMTIME
    {
        public ushort Year, Month, DayOfWeek, Day, Hour, Minute, Second, Milliseconds;
    }
}
