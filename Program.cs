namespace ColorProfileKeeper;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        // The ColorProfile* display APIs are missing before Windows 11; without them every call would throw.
        if (!HasDisplayProfileApis())
        {
            MessageBox.Show("Color Profile Keeper needs Windows 11. This version of Windows doesn't have the color profile functions it uses.",
                "Color Profile Keeper", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return 1;
        }

        // --diagnose <file>: write a read-only report of monitors, identities and current profiles, then exit.
        if (args.Length >= 2 && args[0] == "--diagnose")
        {
            Log.FilePath = args[1] + ".log"; // never the report itself, whatever its extension
            File.WriteAllText(args[1], ProfileApplier.Diagnose(AppSettings.Load()));
            return 0;
        }

        // --install-profile <file>: run elevated by the settings window to install a profile from outside the color folder.
        if (args.Length >= 2 && args[0] == "--install-profile")
            return Native.InstallColorProfile(null, args[1]) ? 0 : Math.Max(1, System.Runtime.InteropServices.Marshal.GetLastWin32Error());

        using var mutex = new Mutex(initiallyOwned: true, @"Local\ColorProfileKeeper", out bool first);
        if (!first) return 0; // already running in this session

        ApplicationConfiguration.Initialize();
        Application.Run(new TrayApp());
        return 0;
    }

    private static bool HasDisplayProfileApis() =>
        System.Runtime.InteropServices.NativeLibrary.TryLoad("mscms.dll", out IntPtr lib)
        && System.Runtime.InteropServices.NativeLibrary.TryGetExport(lib, "ColorProfileGetDisplayDefault", out _);
}
