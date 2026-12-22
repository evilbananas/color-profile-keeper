// Captures the settings window with made-up monitors, in light and dark mode, for the README.
// Run from the repo root:  dotnet run --file tools/screenshot.cs
// Writes docs/screenshot-light.png and docs/screenshot-dark.png. The window opens on screen for a moment, since
// the capture includes the title bar and backdrop that only Windows draws. Nothing is saved or applied: the
// window gets settings that exist only in memory, and nothing in it is clicked.
// The README shows the pictures at their pixel size, so the window must open on a display at 100% scaling. At any
// other scaling the tool stops and writes nothing; a browser shrinking a 175% picture blurs the 16 px title icon.
#:project ../src/ColorProfileKeeper.csproj
#:property TargetFramework=net10.0-windows10.0.22000.0
#:property UseWPF=true
#:property UseWindowsForms=true
#:property PublishAot=false
#:property NoWarn=$(NoWarn);WPF0001

using System.Collections;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using WpfApp = System.Windows.Application;
using WpfCheckBox = System.Windows.Controls.CheckBox;

static class Program
{
    // The app's types are internal, so everything goes through reflection.
    static readonly Assembly App = Assembly.Load("ColorProfileKeeper");
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    [STAThread]
    static void Main()
    {
        SetProcessDpiAwarenessContext(-4); // per-monitor v2, so window bounds and the screen copy agree
        // The window's code logs (a WMI serial read, for one), so keep this run out of the real app's log.
        App.GetType("ColorProfileKeeper.Log")!.GetProperty("FilePath", Any)!
            .SetValue(null, Path.Combine(Path.GetTempPath(), "ColorProfileKeeper-screenshot.log"));
        Directory.CreateDirectory("docs");

        var app = new WpfApp { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var shots = new List<(string File, Bitmap Picture)>(); // saved only once every capture is at 100%
        // The window's 1px border is partly see-through. Behind it goes GitHub's page color for that theme, so the
        // border looks in the README the way it does on screen, instead of showing whatever is on the desktop.
        foreach (var (theme, page, file) in new[] {
            (ThemeMode.Light, "#FFFFFF", "docs/screenshot-light.png"),
            (ThemeMode.Dark, "#0D1117", "docs/screenshot-dark.png") })
        {
            app.ThemeMode = theme;
            var backdrop = new Window
            {
                WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Topmost = true,
                Background = (System.Windows.Media.Brush)new System.Windows.Media.BrushConverter().ConvertFrom(page)!,
                Left = SystemParameters.VirtualScreenLeft, Top = SystemParameters.VirtualScreenTop,
                Width = SystemParameters.VirtualScreenWidth, Height = SystemParameters.VirtualScreenHeight,
            };
            backdrop.Show();
            var window = MakeWindow();
            // The app's window gets its icon from ColorProfileKeeper.exe. This tool runs as its own exe, which has none.
            window.Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri(Path.GetFullPath("src/app.ico")));
            // The window centers itself on the display with the mouse pointer. Keep it on the main display instead, whose
            // top left corner is 0,0: on another one Windows can stretch the window, and Capture still sees 100% scaling.
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = window.Top = 100;
            window.Topmost = true; // nothing else may cover it during the screen copy
            window.Show();
            Wait(TimeSpan.FromMilliseconds(1500)); // the backdrop and theme settle after the first frame
            shots.Add((file, Capture(window)));
            window.Close();
            backdrop.Close();
        }
        app.Shutdown();

        foreach (var (file, picture) in shots)
        {
            picture.Save(file, ImageFormat.Png);
            Console.WriteLine($"Wrote {Path.GetFullPath(file)} ({picture.Width}x{picture.Height})");
        }
    }

    static Window MakeWindow()
    {
        var settings = Activator.CreateInstance(App.GetType("ColorProfileKeeper.AppSettings")!, nonPublic: true)!;
        var window = (Window)Activator.CreateInstance(App.GetType("ColorProfileKeeper.SettingsWindow")!, Any, null, [settings], null)!;
        var rows = (IList)Field(window, "_rows");

        string[] installed = ["IPS27U D65.icm", "OLED32Q calibrated.icm", "OLED32Q HDR 1000.icm", "TV65 SDR.icm"];
        rows.Add(Row("OLED32Q", "ABC 3201, 1A2B3C4D", "OLED32Q calibrated.icm", "OLED32Q HDR 1000.icm", installed,
            connected: true, hdr: true, "Display 1 · HDR", "Windows is using these profiles.", expanded: true));
        rows.Add(Row("IPS27U", "XYZ 2704, 9F8E7D6C", "IPS27U D65.icm", null, installed,
            connected: true, hdr: false, "Display 2 · SDR", "Windows is using this profile.", expanded: false));
        rows.Add(Row("Living room TV", "TVC 6501", "TV65 SDR.icm", null, installed,
            connected: false, hdr: true, "Not connected", "Profiles apply when this monitor is connected.", expanded: false));

        foreach (var (name, on) in new[] { ("StartupSwitch", true), ("ApplySwitch", true), ("NotifySwitch", false) })
            ((WpfCheckBox)window.FindName(name)).IsChecked = on;
        Call(window, "ShowLastApplied", DateTime.Today.AddHours(9).AddMinutes(41), "manual");
        return window;
    }

    static object Row(string name, string identity, string? sdr, string? hdrProfile, string[] installed,
        bool connected, bool hdr, string subtitle, string detail, bool expanded)
    {
        var row = Activator.CreateInstance(App.GetType("ColorProfileKeeper.MonitorRow")!, nonPublic: true)!;
        Set(row, "Id", name);
        Set(row, "Name", name);
        Set(row, "Identity", identity);
        // Profiles first, while there's no live monitor, so the row's own status check doesn't look at real displays.
        Call(row, "SetInstalled", (IReadOnlyList<string>)installed);
        Set(row, "SdrProfile", sdr);
        Set(row, "HdrProfile", hdrProfile);
        if (connected) Set(row, "Live", Monitor(name, hdr));
        Set(row, "Subtitle", subtitle);
        Set(row, "Detail", detail);
        Set(row, "DetailKind", connected ? "Ok" : "Info");
        Set(row, "Badge", null);
        foreach (var p in new[] { "IsDimmed", "CanIdentify", "ShowHdr" }) Call(row, "Changed", p);
        Set(row, "Expanded", expanded);
        return row;
    }

    static object Monitor(string name, bool hdr)
    {
        var type = App.GetType("ColorProfileKeeper.MonitorInfo")!;
        var ctor = type.GetConstructors(Any).Single(c => c.GetParameters().Length == 14);
        var luid = Activator.CreateInstance(ctor.GetParameters()[5].ParameterType)!;
        return ctor.Invoke([name, null, $@"\\?\DISPLAY#{name}", name, true, luid, 0u, @"\\.\DISPLAY1", hdr, hdr, false, false, true, 1]);
    }

    static Bitmap Capture(Window window)
    {
        double scale = System.Windows.Media.VisualTreeHelper.GetDpi(window).DpiScaleX;
        if (scale != 1)
        {
            Console.Error.WriteLine($"The settings window opened on a display at {scale:P0} scaling. Set the main display " +
                "to 100% (Settings > System > Display > Scale), or make a 100% display the main one, and run this again. " +
                "No pictures were written.");
            Environment.Exit(1);
        }

        var hwnd = new WindowInteropHelper(window).Handle;
        if (DwmGetWindowAttribute(hwnd, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out var r, Marshal.SizeOf<RECT>()) != 0)
            throw new InvalidOperationException("Couldn't read the window bounds");
        var bmp = new Bitmap(r.Right - r.Left, r.Bottom - r.Top, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bmp)) g.CopyFromScreen(r.Left, r.Top, 0, 0, bmp.Size);

        // The screen copy has whatever is behind the window's rounded corners; make those pixels transparent.
        const double radius = 8;
        for (int y = 0; y < radius; y++)
            for (int x = 0; x < radius; x++)
            {
                double dx = radius - x - 0.5, dy = radius - y - 0.5;
                if (dx * dx + dy * dy <= radius * radius) continue;
                foreach (var (px, py) in new[] { (x, y), (bmp.Width - 1 - x, y), (x, bmp.Height - 1 - y), (bmp.Width - 1 - x, bmp.Height - 1 - y) })
                    bmp.SetPixel(px, py, Color.Transparent);
            }
        return bmp;
    }

    static void Wait(TimeSpan time)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = time };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    static object Field(object o, string name) => o.GetType().GetField(name, Any)!.GetValue(o)!;
    static void Set(object o, string name, object? value) => o.GetType().GetProperty(name, Any)!.SetValue(o, value);
    static void Call(object o, string name, params object?[] args) => o.GetType().GetMethod(name, Any)!.Invoke(o, args);

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(nint value);
}
